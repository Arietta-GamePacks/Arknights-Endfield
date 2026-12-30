using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Endfield.Plugin;

public static partial class UpdateMethods
{
    private const string GameExe = "Endfield.exe";
    private const string GameConfigIni = "config.ini";
    private const string GameFileManifest = "game_files";
    private const string PatchDeleteList = "delete_files.txt";
    private const string UpdaterExe = "bin/update-provider.exe";

    private static readonly byte[] ConfigAesKey = Convert.FromHexString(
        "C0F30E1CE763BBC21CC355A34303AC50399444BFF68C4A22AF398C0A166EE143");
    private static readonly byte[] ConfigAesIv = Convert.FromHexString(
        "33467861192750649501937264608400");

    private sealed record DownloadChannel(string Url, string AppCode, string LauncherAppCode,
        string ChannelCode, string SubChannel, string Seq);

    private static readonly Dictionary<string, DownloadChannel> DownloadChannels =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["CN"] = new("https://launcher.hypergryph.com/api/proxy/batch_proxy",
                "6LL0KJuqHBVz33WK", "abYeZZ16BPluCFyT", "1", "1", "5"),
            ["BILI"] = new("https://launcher.hypergryph.com/api/proxy/batch_proxy",
                "6LL0KJuqHBVz33WK", "abYeZZ16BPluCFyT", "2", "2", "5"),
            ["GL"] = new("https://launcher.gryphline.com/api/proxy/batch_proxy",
                "YDUTE5gscDZ229CW", "TiaytKBUIEdoEwRT", "6", "6", "3"),
        };

    private static DownloadChannel ResolveDownloadChannel(string? server)
        => DownloadChannels.TryGetValue((server ?? "").Trim().ToUpperInvariant(), out var ch)
            ? ch : DownloadChannels["CN"];

    public static async Task<object> Update(JsonObject p, CancellationToken ct)
    {
        DownloadChannel ch = ResolveDownloadChannel(p["server"]?.GetValue<string>());
        string gameDir = (p["dir"]?.GetValue<string>() ?? "").Trim();

        JsonElement g = await FetchLatestGame(ch, "", ct).ConfigureAwait(false);
        JsonElement pkg = UpdProp(g, "pkg");
        string latest = UpdStr(g, "version");
        if (!pkg.TryGetProperty("packs", out JsonElement packs)
            || packs.ValueKind != JsonValueKind.Array || packs.GetArrayLength() == 0)
        {
            throw new InvalidOperationException(ProviderData.T("provider.error.updateEmpty"));
        }
        string baseUrl = UpdStr(pkg, "file_path").TrimEnd('/');
        if (baseUrl.Length == 0)
        {
            throw new InvalidOperationException(ProviderData.T("provider.error.updateEmpty"));
        }

        string? local = null;
        if (gameDir.Length > 0 && File.Exists(Path.Combine(gameDir, GameExe)))
        {
            local = ReadLocalVersion(gameDir);
        }

        string kind = local is null
            ? "install"
            : CompareVersions(local, latest) < 0 ? "update" : "up-to-date";

        JsonObject? patch = null;
        JsonObject? pre = null;
        JsonObject? delta = null;
        JsonObject? preDelta = null;
        if (local is not null)
        {
            JsonElement g2 = await FetchLatestGame(ch, local, ct).ConfigureAwait(false);
            patch = await TranslatePatch(UpdProp(g2, "patch"), baseUrl, ct).ConfigureAwait(false);
            pre = await TranslatePatch(UpdProp(g2, "pre_patch"), baseUrl, ct).ConfigureAwait(false);
            delta = TranslateDelta(UpdProp(g2, "patch"));
            preDelta = TranslateDelta(UpdProp(g2, "pre_patch"));
        }

        if (kind == "update" && patch?["files"] is not JsonArray { Count: > 0 })
        {
            kind = "install";
        }
        if (kind == "up-to-date" && pre is not null)
        {
            kind = "predownload";
        }

        var result = new JsonObject
        {
            ["kind"] = kind,
            ["version"] = local,
            ["latest"] = latest,
            ["total_bytes"] = UpdInt(pkg, "total_size"),
            ["manifest"] = new JsonObject
            {
                ["url"] = $"{baseUrl}/{GameFileManifest}",
                ["cipher"] = "aes-256-cbc",
                ["key_b64"] = Convert.ToBase64String(ConfigAesKey),
                ["iv_b64"] = Convert.ToBase64String(ConfigAesIv),
                ["format"] = "ndjson-lines",
                ["base_url"] = baseUrl,
            },
            ["packages"] = new JsonArray(),
            ["patch"] = patch,
            ["pre_patch"] = pre,
            ["delta"] = delta,
            ["pre_delta"] = preDelta,
        };
        if (packs.ValueKind == JsonValueKind.Array)
        {
            var list = (JsonArray)result["packages"]!;
            foreach (JsonElement item in packs.EnumerateArray())
            {
                list.Add(new JsonObject
                {
                    ["url"] = UpdStr(item, "url"),
                    ["md5"] = UpdStr(item, "md5"),
                    ["size"] = UpdInt(item, "package_size"),
                });
            }
        }
        return result;
    }

    private static async Task<JsonElement> FetchLatestGame(DownloadChannel ch, string version, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["seq"] = ch.Seq,
            ["proxy_reqs"] = new JsonArray
            {
                new JsonObject
                {
                    ["kind"] = "get_latest_game",
                    ["get_latest_game_req"] = new JsonObject
                    {
                        ["appcode"] = ch.AppCode,
                        ["launcher_appcode"] = ch.LauncherAppCode,
                        ["channel"] = ch.ChannelCode,
                        ["sub_channel"] = ch.SubChannel,
                        ["version"] = version,
                    },
                },
            },
        };
        JsonElement rsp = await HttpJsonClient.Json(ch.Url, body, ct).ConfigureAwait(false);
        if (rsp.ValueKind != JsonValueKind.Object
            || !rsp.TryGetProperty("proxy_rsps", out JsonElement reqs)
            || reqs.ValueKind != JsonValueKind.Array)
        {
            return default;
        }
        foreach (JsonElement r in reqs.EnumerateArray())
        {
            if (UpdStr(r, "kind") == "get_latest_game" && r.TryGetProperty("get_latest_game_rsp", out JsonElement g))
            {
                return g;
            }
        }
        return default;
    }

    private static int CompareVersions(string a, string b)
    {
        int[] pa = VersionParts(a);
        int[] pb = VersionParts(b);
        for (int i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            int x = i < pa.Length ? pa[i] : 0;
            int y = i < pb.Length ? pb[i] : 0;
            if (x != y)
            {
                return x < y ? -1 : 1;
            }
        }
        return 0;
    }

    private static int[] VersionParts(string version)
    {
        var parts = new List<int>();
        foreach (string s in Regex.Split(version, @"[.\- ]"))
        {
            if (s.Length > 0 && int.TryParse(s, out int n))
            {
                parts.Add(n);
            }
        }
        return parts.ToArray();
    }

    private static string? ReadLocalVersion(string gameDir)
    {
        string cfg = Path.Combine(gameDir, GameConfigIni);
        if (!File.Exists(cfg))
        {
            return null;
        }
        try
        {
            byte[] cipher = File.ReadAllBytes(cfg);
            using var aes = Aes.Create();
            aes.Key = ConfigAesKey;
            aes.IV = ConfigAesIv;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            using var dec = aes.CreateDecryptor();
            byte[] plain = dec.TransformFinalBlock(cipher, 0, cipher.Length);
            string text = new UTF8Encoding(false, false).GetString(plain);

            string section = "";
            string? version = null;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim().TrimEnd('\r');
                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    section = line[1..^1].Trim().ToLowerInvariant();
                    continue;
                }
                if (section == "game")
                {
                    int eq = line.IndexOf('=');
                    if (eq < 0)
                    {
                        continue;
                    }
                    string key = line[..eq].Trim().ToLowerInvariant();
                    if (key == "version")
                    {
                        version = line[(eq + 1)..].Trim().Trim('"');
                        if (version.Length == 0)
                        {
                            version = null;
                        }
                    }
                }
            }
            return version;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(ProviderData.T("provider.error.configBad", ex.Message));
        }
    }

    private static async Task<JsonObject?> TranslatePatch(JsonElement rsp, string baseUrl, CancellationToken ct)
    {
        if (rsp.ValueKind != JsonValueKind.Object || UpdStr(rsp, "url").Length == 0)
        {
            return null;
        }
        var archive = new JsonObject
        {
            ["url"] = UpdStr(rsp, "url"),
            ["md5"] = UpdStr(rsp, "md5"),
            ["size"] = UpdInt(rsp, "package_size"),
            ["password"] = UpdNullIfEmpty(UpdStr(rsp, "cd_key")),
        };
        var files = new JsonArray();
        string? version = null;
        string manifestUrl = UpdStr(rsp, "v2_patch_info_url");
        if (manifestUrl.Length > 0)
        {
            JsonElement pj = await HttpJsonClient.Json(manifestUrl, null, ct).ConfigureAwait(false);
            if (pj.ValueKind == JsonValueKind.Object)
            {
                version = UpdNullIfEmpty(UpdStr(pj, "version"));
                string vfs = UpdStr(pj, "vfs_base_path").Trim('/', ' ');
                if (pj.TryGetProperty("files", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement f in list.EnumerateArray())
                    {
                        string name = UpdStr(f, "name").Trim('/');
                        if (name.Length == 0)
                        {
                            continue;
                        }
                        files.Add(new JsonObject
                        {
                            ["to"] = vfs.Length > 0 ? $"{vfs}/{name}" : name,
                            ["md5"] = UpdStr(f, "md5"),
                            ["size"] = UpdInt(f, "size"),
                        });
                    }
                }
            }
        }
        return new JsonObject
        {
            ["archive"] = archive,
            ["files"] = files,
            ["delete"] = new JsonObject { ["file"] = PatchDeleteList, ["format"] = "lines" },
            ["version"] = version,
        };
    }

    private static JsonObject? TranslateDelta(JsonElement rsp)
    {
        if (rsp.ValueKind != JsonValueKind.Object || UpdStr(rsp, "url").Length == 0)
        {
            return null;
        }
        JsonElement parts = UpdProp(rsp, "patches");
        if (parts.ValueKind != JsonValueKind.Array || parts.GetArrayLength() == 0)
        {

            parts = rsp;
        }
        var list = new JsonArray();
        if (parts.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement p in parts.EnumerateArray())
            {
                list.Add(new JsonObject
                {
                    ["url"] = UpdStr(p, "url"),
                    ["md5"] = UpdStr(p, "md5"),
                    ["size"] = UpdInt(p, "package_size"),
                });
            }
        }
        else
        {
            list.Add(new JsonObject
            {
                ["url"] = UpdStr(parts, "url"),
                ["md5"] = UpdStr(parts, "md5"),
                ["size"] = UpdInt(parts, "package_size"),
            });
        }
        return new JsonObject
        {
            ["password"] = UpdNullIfEmpty(UpdStr(rsp, "cd_key")),
            ["parts"] = list,
            ["download_bytes"] = UpdInt(rsp, "package_size"),
            ["staging_bytes"] = UpdInt(rsp, "total_size"),
            ["manifest_url"] = UpdNullIfEmpty(UpdStr(rsp, "v2_patch_info_url")),
        };
    }

    private static JsonElement UpdProp(JsonElement node, string name)
        => node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out JsonElement v)
            ? v : default;

    private static string UpdStr(JsonElement node, string name)
    {
        JsonElement v = UpdProp(node, name);
        return v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    }

    private static long UpdInt(JsonElement node, string name)
    {
        JsonElement v = UpdProp(node, name);
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out long parsed))
        {
            return parsed;
        }
        return v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : 0;
    }

    private static string? UpdNullIfEmpty(string value) => value.Length == 0 ? null : value;

    public static async Task InvokeUpdateStreamAsync(string method, string paramsJson,
        CancellationToken ct, Action<string> onLine)
    {
        JsonObject p;
        try
        {
            p = JsonNode.Parse(paramsJson) as JsonObject ?? new JsonObject();
        }
        catch
        {
            p = new JsonObject();
        }
            ProviderData.SetLanguage(p["ui_lang"]?.GetValue<string>());

            if (method == "repair-run")
            {
                await RepairStreamAsync(p, ct, onLine).ConfigureAwait(false);
                return;
            }

            string packDir = (p["pack_dir"]?.GetValue<string>() ?? "").Trim();
        if (packDir.Length == 0)
        {
            throw new InvalidOperationException(ProviderData.T("provider.error.updateNoPackDir"));
        }
        string exe = Path.Combine(packDir, UpdaterExe);
        if (!File.Exists(exe))
        {
            throw new InvalidOperationException(ProviderData.T("provider.error.updateNoExe", exe));
        }

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = "",
            WorkingDirectory = packDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        using Process process = Process.Start(psi)
            ?? throw new InvalidOperationException(ProviderData.T("provider.error.updateStartFail"));
        using CancellationTokenRegistration reg = ct.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); } catch { }
        });

        try
        {
            string request = new JsonObject
            {
                ["id"] = 1,
                ["method"] = method,
                ["params"] = p.DeepClone(),
            }.ToJsonString();
            try
            {

                await process.StandardInput.WriteLineAsync(request.AsMemory(), ct).ConfigureAwait(false);
                await process.StandardInput.FlushAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
            {

                LogBridge("stdin_write_fail", ex.Message);
            }

            Task stderr = Task.Run(async () =>
            {
                try
                {
                    while (await process.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
                    {
                        Debug.WriteLine($"[pack-updater] {line}");
                    }
                }
                catch { }
            }, CancellationToken.None);

            JsonArray parts = p["delta"]?["parts"] as JsonArray ?? new JsonArray();
            bool sawErrorLine = false;
            while (await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }
                ct.ThrowIfCancellationRequested();
                if (TryReadNeedUrl(line, out int needIndex, out bool indexValid))
                {

                    await HandleNeedUrlAsync(process, p, method, parts, needIndex, indexValid, ct)
                        .ConfigureAwait(false);
                    continue;
                }
                if (!sawErrorLine)
                {
                    try
                    {
                        using JsonDocument doc = JsonDocument.Parse(line);
                        sawErrorLine = doc.RootElement.TryGetProperty("ok", out JsonElement ok)
                            && ok.ValueKind == JsonValueKind.False;
                    }
                    catch { }
                }
                onLine(line);
            }

            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await stderr.ConfigureAwait(false);
            if (ct.IsCancellationRequested || process.ExitCode == 3)
            {
                throw new OperationCanceledException(ct);
            }
            if (!sawErrorLine && process.ExitCode != 0)
            {

                onLine(ProviderEnvelope.Error("internal_error", ProviderData.T("provider.error.updateExit", process.ExitCode)));
            }
        }
        finally
        {

            try { process.StandardInput.Dispose(); } catch { }
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch { }
        }
    }

    private static bool TryReadNeedUrl(string line, out int index, out bool indexValid)
    {
        index = -1;
        indexValid = false;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(line);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("ok", out JsonElement ok)
                || ok.ValueKind != JsonValueKind.True
                || !root.TryGetProperty("result", out JsonElement res)
                || res.ValueKind != JsonValueKind.Object
                || !res.TryGetProperty("type", out JsonElement type)
                || type.ValueKind != JsonValueKind.String
                || type.GetString() != "need_url")
            {
                return false;
            }
            if (res.TryGetProperty("index", out JsonElement idx)
                && idx.ValueKind == JsonValueKind.Number
                && idx.TryGetInt32(out int parsed)
                && parsed >= 0)
            {
                index = parsed;
                indexValid = true;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task HandleNeedUrlAsync(Process process, JsonObject requestParams, string method,
        JsonArray parts, int index, bool indexValid, CancellationToken ct)
    {
        if (!indexValid)
        {
            LogBridge("need_url_bad_index", "index missing or invalid");
            return;
        }
        if (index >= parts.Count)
        {
            LogBridge("need_url_bad_index", $"index={index} out of range (parts={parts.Count})");
            await ReplyUrlAsync(process, index, "", ct).ConfigureAwait(false);
            return;
        }
        string url = await FetchFreshPartUrlAsync(requestParams, method, index, ct).ConfigureAwait(false);
        await ReplyUrlAsync(process, index, url, ct).ConfigureAwait(false);
    }

    private static async Task<string> FetchFreshPartUrlAsync(JsonObject requestParams, string method,
        int index, CancellationToken ct)
    {
        try
        {

            string? server = InferServerFromPartUrl(requestParams, index);
            string gameDir = requestParams["game_dir"] is JsonValue gv && gv.TryGetValue<string>(out string? gd)
                ? gd : "";
            var query = new JsonObject { ["dir"] = gameDir };
            if (server is not null)
            {
                query["server"] = server;
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(25));
            object result = await Update(query, timeoutCts.Token).ConfigureAwait(false);
            string key = method == "predownload-run" ? "pre_delta" : "delta";
            JsonNode? parts = result is JsonObject obj ? obj[key]?["parts"] : null;
            if (parts is not JsonArray arr || index >= arr.Count)
            {
                LogBridge("need_url_bad_index", $"index={index} reason={key}.parts unavailable");
                return "";
            }
            string url = arr[index]?["url"]?.GetValue<string>() ?? "";
            if (url.Length == 0)
            {
                LogBridge("need_url_empty", $"index={index} reason=provider returned empty url");
            }
            return url;
        }
        catch (Exception ex)
        {
            LogBridge("need_url_provider_fail", $"index={index} {ex.GetType().Name}: {ex.Message}");
            return "";
        }
    }

    private static string? InferServerFromPartUrl(JsonObject requestParams, int index)
    {
        if (requestParams["server"] is JsonValue sv && sv.TryGetValue<string>(out string? s)
            && !string.IsNullOrWhiteSpace(s))
        {
            return s;
        }
        string url = requestParams["delta"]?["parts"]?[index]?["url"]?.GetValue<string>() ?? "";
        if (url.IndexOf("hg-cdn.com", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return "GL";
        }

        if (url.IndexOf("/2/2/", StringComparison.Ordinal) >= 0)
        {
            return "BILI";
        }
        return "CN";
    }

    private static async Task ReplyUrlAsync(Process process, int index, string url, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return;
        }
        string reply = new JsonObject
        {
            ["type"] = "url",
            ["index"] = index,
            ["url"] = url,
        }.ToJsonString();
        try
        {
            await process.StandardInput.WriteLineAsync(reply.AsMemory(), ct).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            LogBridge("need_url_reply_fail", $"index={index} {ex.Message}");
        }
    }

    private static void LogBridge(string tag, string message)
        => Debug.WriteLine($"[pack-updater] {tag} {message}");
}
