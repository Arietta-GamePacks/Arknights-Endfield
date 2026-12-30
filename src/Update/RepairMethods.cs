using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Endfield.Plugin;

public static partial class UpdateMethods
{

    private static readonly HttpClient RepairDirect = new(new SocketsHttpHandler
    {
        UseProxy = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        AutomaticDecompression = DecompressionMethods.None,
    }) { Timeout = Timeout.InfiniteTimeSpan };

    private static readonly HttpClient RepairViaProxy = new(new SocketsHttpHandler
    {
        UseProxy = true,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        AutomaticDecompression = DecompressionMethods.None,
    }) { Timeout = Timeout.InfiniteTimeSpan };

    private const int RepairBlockBytes = 2 << 20;
    private const int RepairMaxRefreshRounds = 3;
    private const int RepairReverifyConcurrency = 8;

    private sealed class RepairLimiter
    {
        private double _tokens;
        private long _rate;
        private DateTime _last = DateTime.UtcNow;
        private readonly object _gate = new();

        public void SetRate(long bytesPerSec)
        {
            lock (_gate)
            {
                _rate = bytesPerSec;
                _tokens = 0;
                _last = DateTime.UtcNow;
            }
        }

        public void Consume(int bytes)
        {
            if (bytes <= 0)
            {
                return;
            }
            while (true)
            {
                int waitMs;
                lock (_gate)
                {
                    if (_rate <= 0)
                    {
                        return;
                    }
                    DateTime now = DateTime.UtcNow;
                    _tokens = Math.Min(_rate, _tokens + (now - _last).TotalSeconds * _rate);
                    _last = now;
                    if (_tokens >= bytes)
                    {
                        _tokens -= bytes;
                        return;
                    }
                    waitMs = Math.Max(1, (int)Math.Ceiling((bytes - _tokens) * 1000.0 / _rate));
                }
                Thread.Sleep(waitMs);
            }
        }
    }

    private sealed class RepairFile
    {
        public string Path { get; set; } = "";
        public string Md5 { get; set; } = "";
        public long Size { get; set; }

        public string Resolved { get; set; } = "";
    }

    private sealed class RepairOptions
    {
        public string Server = "";
        public string GameDir = "";
        public int Threads = 8;
        public long RateBytesPerSec;
        public bool DryRun;
        public string? ManifestKeyB64;
        public string? ManifestIvB64;
    }

    private sealed class RepairSummary
    {
        public int CheckedFiles;
        public int Missing;
        public int Corrupt;
        public int Repaired;
        public int Failed;
        public long Bytes;
        public string[] FailedFiles = Array.Empty<string>();
        public bool DryRun;
    }

    public sealed class RepairProgress
    {
        public string Phase = "verifying";
        public long Done;
        public long Total;
        public long Bytes;
        public long TotalBytes;
        public double Overall;
        public long Speed;
    }

    private static RepairOptions ParseRepairOptions(JsonObject p)
    {
        string? server = p["server"]?.GetValue<string>();
        DownloadChannel ch = ResolveDownloadChannel(server);
        string gameDir = (p["dir"]?.GetValue<string>() ?? "").Trim();
        if (gameDir.Length == 0 || !Directory.Exists(gameDir))
        {
            throw new InvalidOperationException(ProviderData.T("provider.error.updateNoPackDir"));
        }
        bool dryRun = p["dry_run"] is JsonValue dv && dv.TryGetValue<bool>(out bool d) && d;
        int threads = ParseRepairInt(p["download_options"]?["threads"], 8, 1, 16);
        long speedLimitMbps = ParseRepairInt(p["download_options"]?["speed_limit_mbps"], 0, 0, int.MaxValue);
        return new RepairOptions
        {
            Server = ch.ChannelCode,
            GameDir = gameDir,
            Threads = threads,
            RateBytesPerSec = speedLimitMbps <= 0 ? 0 : speedLimitMbps * 1024L * 1024L,
            DryRun = dryRun,
            ManifestKeyB64 = p["manifest_key_b64"] is JsonValue kv && kv.TryGetValue<string>(out string? ks)
                && !string.IsNullOrWhiteSpace(ks) ? ks : null,
            ManifestIvB64 = p["manifest_iv_b64"] is JsonValue iv && iv.TryGetValue<string>(out string? istr)
                && !string.IsNullOrWhiteSpace(istr) ? istr : null,
        };
    }

    public static async Task<object> Repair(JsonObject p, CancellationToken ct)
    {
        var s = await RepairCoreAsync(ParseRepairOptions(p), null, ct).ConfigureAwait(false);
        return new
        {
            checked_files = s.CheckedFiles,
            missing = s.Missing,
            corrupt = s.Corrupt,
            repaired = s.Repaired,
            failed = s.Failed,
            bytes = s.Bytes,
            failed_files = s.FailedFiles,
            dry_run = s.DryRun,
        };
    }

    public static async Task RepairStreamAsync(JsonObject p, CancellationToken ct, Action<string> onLine)
    {
        var emitter = new RepairProgressEmitter(onLine);
        try
        {
            var options = ParseRepairOptions(p);
            var s = await RepairCoreAsync(options, emitter.Report, ct).ConfigureAwait(false);
            emitter.EmitFinal();
            onLine(ProviderEnvelope.Success(new
            {
                type = "done",
                repaired = s.Repaired,
                checked_files = s.CheckedFiles,
                missing = s.Missing,
                corrupt = s.Corrupt,
                failed = s.Failed,
                bytes = s.Bytes,
                failed_files = s.FailedFiles,
            }));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            onLine(ProviderEnvelope.Error("provider_error", ex.Message));
        }
    }

    private sealed class RepairProgressEmitter
    {
        private readonly Action<string> _onLine;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private DateTime _lastEmit = DateTime.MinValue;
        private long _lastBytes;
        private long _lastSpeedMs;
        private long _speed;
        private string _lastPhase = "";

        public RepairProgressEmitter(Action<string> onLine) => _onLine = onLine;

        public void Report(RepairProgress p)
        {
            long now = _clock.ElapsedMilliseconds;
            if (_lastSpeedMs > 0 && now - _lastSpeedMs >= 500)
            {
                long dt = now - _lastSpeedMs;
                if (dt > 0 && p.Bytes >= _lastBytes)
                {
                    _speed = (p.Bytes - _lastBytes) * 1000 / dt;
                }
                _lastBytes = p.Bytes;
                _lastSpeedMs = now;
            }
            else if (_lastSpeedMs == 0)
            {
                _lastSpeedMs = now;
                _lastBytes = p.Bytes;
            }

            bool phaseChanged = p.Phase != _lastPhase;
            DateTime utc = DateTime.UtcNow;
            if (!phaseChanged && (utc - _lastEmit).TotalMilliseconds < 250)
            {
                return;
            }
            _lastEmit = utc;
            _lastPhase = p.Phase;
            Emit(p);
        }

        private void Emit(RepairProgress p) => _onLine(ProviderEnvelope.Success(new
        {
            type = "progress",
            phase = p.Phase,
            done = p.Done,
            total = p.Total,
            bytes = p.Bytes,
            speed = p.Speed > 0 ? p.Speed : _speed,
            overall = p.Overall,
        }));

        public void EmitFinal() => Emit(new RepairProgress
        {
            Phase = "verifying",
            Done = 0,
            Total = 0,
            Bytes = 0,
            TotalBytes = 0,
            Overall = 1.0,
            Speed = 0,
        });
    }

    private static async Task<RepairSummary> RepairCoreAsync(RepairOptions opt,
        Action<RepairProgress>? onProgress, CancellationToken ct)
    {
        DownloadChannel ch = ResolveDownloadChannel(opt.Server);
        var limiter = new RepairLimiter { };
        limiter.SetRate(opt.RateBytesPerSec);
        var diskGate = new SemaphoreSlim(1, 1);
        var concurrency = new SemaphoreSlim(opt.Threads, opt.Threads);

        JsonElement g = await FetchLatestGame(ch, "", ct).ConfigureAwait(false);
        JsonElement pkg = UpdProp(g, "pkg");
        string baseUrl = UpdStr(pkg, "file_path").TrimEnd('/');
        string manifestUrl = baseUrl.Length > 0 ? $"{baseUrl}/{GameFileManifest}" : "";
        if (manifestUrl.Length == 0)
        {
            throw new InvalidOperationException(ProviderData.T("provider.error.updateEmpty"));
        }
        byte[] encrypted = await RepairFetchBytesAsync(manifestUrl, ct).ConfigureAwait(false);
        string keyB64 = opt.ManifestKeyB64 ?? Convert.ToBase64String(ConfigAesKey);
        string ivB64 = opt.ManifestIvB64 ?? Convert.ToBase64String(ConfigAesIv);
        List<RepairFile> manifest = ParseRepairManifest(
            DecryptRepairAesCbc(encrypted, Convert.FromBase64String(keyB64), Convert.FromBase64String(ivB64)),
            opt.GameDir);
        if (manifest.Count == 0)
        {
            throw new InvalidOperationException(ProviderData.T("provider.error.updateEmpty"));
        }

        long totalVerifyBytes = Math.Max(1, manifest.Sum(f => f.Size));
        long verifiedBytes = 0;
        int verifiedFiles = 0;
        int missing = 0;
        int corrupt = 0;
        var broken = new System.Collections.Concurrent.ConcurrentBag<RepairFile>();
        var verifyTasks = manifest.Select(file => Task.Run(async () =>
        {
            await concurrency.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!File.Exists(file.Resolved))
                {
                    Interlocked.Increment(ref missing);
                    broken.Add(file);
                }
                else
                {
                    var info = new FileInfo(file.Resolved);
                    if (info.Length != file.Size || !string.Equals(
                            await RepairFileMd5Async(file.Resolved, ct).ConfigureAwait(false),
                            file.Md5, StringComparison.OrdinalIgnoreCase))
                    {
                        Interlocked.Increment(ref corrupt);
                        broken.Add(file);
                    }
                }
                long bytes = Interlocked.Add(ref verifiedBytes, file.Size);
                int done = Interlocked.Increment(ref verifiedFiles);
                onProgress?.Invoke(new RepairProgress
                {
                    Phase = "verifying",
                    Done = done,
                    Total = manifest.Count,
                    Bytes = bytes,
                    TotalBytes = totalVerifyBytes,
                    Overall = Math.Clamp(bytes * 0.6 / totalVerifyBytes, 0, 0.6),
                });
            }
            finally
            {
                concurrency.Release();
            }
        }, ct));
        await Task.WhenAll(verifyTasks).ConfigureAwait(false);
        var toRepair = broken.OrderBy(f => f.Path).ToList();
        if (opt.DryRun || toRepair.Count == 0)
        {
            return new RepairSummary
            {
                CheckedFiles = manifest.Count,
                Missing = missing,
                Corrupt = corrupt,
                Repaired = 0,
                Failed = 0,
                Bytes = 0L,
                FailedFiles = Array.Empty<string>(),
                DryRun = opt.DryRun,
            };
        }

        long brokenBytes = Math.Max(1, toRepair.Sum(f => f.Size));
        long downloadedBytes = 0;
        int repairedFiles = 0;
        var repairedList = new System.Collections.Concurrent.ConcurrentBag<RepairFile>();
        var failedFiles = new System.Collections.Concurrent.ConcurrentBag<string>();
        var batches = ChunkRepairFiles(toRepair, 64, 1L << 30);
        string currentBase = baseUrl;
        foreach (var batch in batches)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                JsonElement fresh = await FetchLatestGame(ch, "", ct).ConfigureAwait(false);
                string freshBase = UpdStr(UpdProp(fresh, "pkg"), "file_path").TrimEnd('/');
                if (freshBase.Length > 0)
                {
                    currentBase = freshBase;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Debug.WriteLine($"[pack-repair] refresh base_url failed: {ex.Message}");
            }
            var downloadTasks = batch.Select(file => Task.Run(async () =>
            {
                await concurrency.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    await RepairOneFileAsync(file, currentBase, ch, limiter, diskGate, ct)
                        .ConfigureAwait(false);
                    int done = Interlocked.Increment(ref repairedFiles);
                    long bytes = Interlocked.Add(ref downloadedBytes, file.Size);
                    repairedList.Add(file);
                    onProgress?.Invoke(new RepairProgress
                    {
                        Phase = "downloading",
                        Done = done,
                        Total = toRepair.Count,
                        Bytes = bytes,
                        TotalBytes = brokenBytes,
                        Overall = Math.Clamp(0.6 + bytes * 0.35 / brokenBytes, 0.6, 0.95),
                    });
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Debug.WriteLine($"[pack-repair] failed {file.Path}: {ex.Message}");
                    failedFiles.Add(file.Path);
                }
                finally
                {
                    concurrency.Release();
                }
            }, ct));
            await Task.WhenAll(downloadTasks).ConfigureAwait(false);
        }

        var repairedSnapshot = repairedList.OrderBy(f => f.Path).ToList();
        long reverifyBytes = 0;
        int reverifiedFiles = 0;
        var reverifyGate = new SemaphoreSlim(RepairReverifyConcurrency, RepairReverifyConcurrency);
        var reverifyTasks = repairedSnapshot.Select(file => Task.Run(async () =>
        {
            ct.ThrowIfCancellationRequested();
            await reverifyGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!string.Equals(await RepairFileMd5Async(file.Resolved, ct).ConfigureAwait(false),
                        file.Md5, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"repair re-verify md5 mismatch: {file.Path}");
                }
                int done = Interlocked.Increment(ref reverifiedFiles);
                long bytes = Interlocked.Add(ref reverifyBytes, file.Size);
                onProgress?.Invoke(new RepairProgress
                {
                    Phase = "verifying",
                    Done = done,
                    Total = repairedSnapshot.Count,
                    Bytes = bytes,
                    TotalBytes = brokenBytes,
                    Overall = Math.Clamp(0.95 + bytes * 0.05 / brokenBytes, 0.95, 1.0),
                });
            }
            finally
            {
                reverifyGate.Release();
            }
        }, ct));
        await Task.WhenAll(reverifyTasks).ConfigureAwait(false);

        return new RepairSummary
        {
            CheckedFiles = manifest.Count,
            Missing = missing,
            Corrupt = corrupt,
            Repaired = repairedFiles,
            Failed = failedFiles.Count,
            Bytes = downloadedBytes,
            FailedFiles = failedFiles.OrderBy(x => x).ToArray(),
            DryRun = false,
        };
    }

    private static int ParseRepairInt(JsonNode? node, int fallback, int min, int max)
    {
        if (node is not JsonValue v)
        {
            return fallback;
        }
        if (v.TryGetValue<int>(out int value))
        {
            return Math.Clamp(value, min, max);
        }
        if (v.TryGetValue<string>(out string? s) && int.TryParse(s, out int parsed))
        {
            return Math.Clamp(parsed, min, max);
        }
        return fallback;
    }

    private static byte[] DecryptRepairAesCbc(byte[] data, byte[] key, byte[] iv)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        using var dec = aes.CreateDecryptor();
        return dec.TransformFinalBlock(data, 0, data.Length);
    }

    private static string ResolveRepairPath(string gameDir, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath) || relativePath.Contains(':'))
        {
            throw new InvalidDataException($"Invalid repair manifest path: {relativePath}");
        }
        string[] segments = relativePath.Replace('\\', '/').Split('/');
        if (segments.Any(s => string.IsNullOrWhiteSpace(s) || s is "." or ".." ||
                s != s.TrimEnd(' ', '.') || s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
        {
            throw new InvalidDataException($"Invalid repair manifest path: {relativePath}");
        }
        string root = Path.GetFullPath(gameDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string result = Path.GetFullPath(Path.Combine(root, Path.Combine(segments)));
        if (!result.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Repair path escapes the game directory: {relativePath}");
        }
        string current = root;
        foreach (string seg in segments)
        {
            current = Path.Combine(current, seg);
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidDataException($"Repair path contains a link: {relativePath}");
                }
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return result;
    }

    private static List<RepairFile> ParseRepairManifest(byte[] plain, string gameDir)
    {
        var list = new List<RepairFile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var reader = new StreamReader(new MemoryStream(plain));
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }
            try
            {
                using JsonDocument doc = JsonDocument.Parse(line);
                JsonElement root = doc.RootElement;
                string path = root.TryGetProperty("path", out JsonElement p) ? p.GetString() ?? "" : "";
                string md5 = root.TryGetProperty("md5", out JsonElement m) ? m.GetString() ?? "" : "";
                long size = root.TryGetProperty("size", out JsonElement s) && s.TryGetInt64(out long n) ? n : -1;
                if (path.Length == 0)
                {
                    throw new InvalidDataException("Verification manifest entry has no path.");
                }
                path = path.Replace('\\', '/').TrimStart('/');

                if (path.Equals(GameConfigIni, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                string resolved = ResolveRepairPath(gameDir, path);
                if (size < 0 || md5.Length != 32 || !md5.All(Uri.IsHexDigit) || !seen.Add(resolved))
                {
                    throw new InvalidDataException($"Invalid verification manifest entry: {path}");
                }
                list.Add(new RepairFile { Path = path, Md5 = md5, Size = size, Resolved = resolved });
            }
            catch (JsonException)
            {

            }
        }
        return list;
    }

    private static async Task<string> RepairFileMd5Async(string path, CancellationToken ct)
    {
        using var md5 = MD5.Create();
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
            RepairBlockBytes, useAsync: true);
        byte[] buf = new byte[RepairBlockBytes];
        int read;
        while ((read = await fs.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
        {
            md5.TransformBlock(buf, 0, read, null, 0);
        }
        md5.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(md5.Hash!).ToLowerInvariant();
    }

    private static List<List<RepairFile>> ChunkRepairFiles(List<RepairFile> files, int maxCount, long maxBytes)
    {
        var chunks = new List<List<RepairFile>>();
        var cur = new List<RepairFile>();
        long bytes = 0;
        foreach (var f in files)
        {
            if (cur.Count > 0 && (cur.Count >= maxCount || bytes + f.Size > maxBytes))
            {
                chunks.Add(cur);
                cur = new List<RepairFile>();
                bytes = 0;
            }
            cur.Add(f);
            bytes += f.Size;
        }
        if (cur.Count > 0)
        {
            chunks.Add(cur);
        }
        return chunks;
    }

    private static async Task<byte[]> RepairFetchBytesAsync(string url, CancellationToken ct)
    {
        try
        {
            return await RepairDirect.GetByteArrayAsync(url, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return await RepairViaProxy.GetByteArrayAsync(url, ct).ConfigureAwait(false);
        }
    }

    private static async Task RepairOneFileAsync(RepairFile file, string baseUrl,
        DownloadChannel ch, RepairLimiter limiter, SemaphoreSlim diskGate, CancellationToken ct)
    {
        string target = file.Resolved;
        string part = target + ".part";
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        if (File.Exists(target) && new FileInfo(target).Length == file.Size
            && string.Equals(await RepairFileMd5Async(target, ct).ConfigureAwait(false), file.Md5,
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        long have = File.Exists(part) ? Math.Min(new FileInfo(part).Length, file.Size) : 0;
        if (have == file.Size && File.Exists(part)
            && string.Equals(await RepairFileMd5Async(part, ct).ConfigureAwait(false), file.Md5,
                StringComparison.OrdinalIgnoreCase))
        {
            await RepairAtomicReplaceAsync(part, target, diskGate, ct).ConfigureAwait(false);
            return;
        }
        if (have == file.Size)
        {
            have = 0;
        }

        string currentBase = baseUrl;
        bool useProxy = false;
        for (int round = 0; round < RepairMaxRefreshRounds; round++)
        {
            ct.ThrowIfCancellationRequested();
            string url = $"{currentBase.TrimEnd('/')}/{file.Path.TrimStart('/')}";
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                if (have > 0)
                {
                    req.Headers.Range = new RangeHeaderValue(have, file.Size > 0 ? file.Size - 1 : null);
                }
                HttpClient client = useProxy ? RepairViaProxy : RepairDirect;
                using var rsp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);
                if ((int)rsp.StatusCode == 403 || (int)rsp.StatusCode == 401)
                {

                    string freshBase = await RepairRefreshBaseUrlAsync(ch, ct).ConfigureAwait(false);
                    if (freshBase.Length > 0)
                    {
                        currentBase = freshBase;
                    }
                    continue;
                }
                if (rsp.StatusCode == HttpStatusCode.OK && have > 0)
                {

                    have = 0;
                }
                else if (!rsp.IsSuccessStatusCode && rsp.StatusCode != HttpStatusCode.PartialContent)
                {
                    throw new HttpRequestException($"HTTP {(int)rsp.StatusCode}");
                }
                using Stream src = await rsp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var dst = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create,
                    FileAccess.Write, FileShare.Read, RepairBlockBytes, useAsync: true);
                byte[] buf = new byte[RepairBlockBytes];
                int read;
                while ((read = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                {
                    limiter.Consume(read);
                    await diskGate.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        await dst.WriteAsync(buf.AsMemory(0, read), ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        diskGate.Release();
                    }
                }
                await dst.FlushAsync(ct).ConfigureAwait(false);
                break;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Debug.WriteLine($"[pack-repair] {file.Path} channel={(useProxy ? "ViaProxy" : "Direct")} {ex.Message}");
                useProxy = !useProxy;
                if (round == RepairMaxRefreshRounds - 1)
                {
                    throw;
                }
            }
        }

        if (!File.Exists(part) || new FileInfo(part).Length != file.Size
            || !string.Equals(await RepairFileMd5Async(part, ct).ConfigureAwait(false), file.Md5,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"repair md5 mismatch: {file.Path}");
        }
        await RepairAtomicReplaceAsync(part, target, diskGate, ct).ConfigureAwait(false);
    }

    private static async Task RepairAtomicReplaceAsync(string part, string target, SemaphoreSlim diskGate,
        CancellationToken ct)
    {
        await diskGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (File.Exists(target))
            {
                File.SetAttributes(target, FileAttributes.Normal);
                File.Delete(target);
            }
            File.Move(part, target);
        }
        finally
        {
            diskGate.Release();
        }
    }

    private static async Task<string> RepairRefreshBaseUrlAsync(DownloadChannel ch, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            JsonElement g = await FetchLatestGame(ch, "", cts.Token).ConfigureAwait(false);
            return UpdStr(UpdProp(g, "pkg"), "file_path").TrimEnd('/');
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Debug.WriteLine($"[pack-repair] refresh url failed: {ex.Message}");
            return "";
        }
    }
}
