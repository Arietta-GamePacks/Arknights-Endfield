using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Arietta;
using Arietta.Features.GamePacks;
using Microsoft.Win32;

namespace Endfield.Plugin;

internal static class GameAccountStore
{
    private const string SnapshotDir = "account-snapshots";
    private const string MetaFile = "snapshot.json";
    private const string DataDir = "data";
    private const string RoleIdPrefix = "PLDK_cachedRoleId_";
    private const string UserIdPrefix = "PLDK_cachedUserId_";
    private const string AccountUidPrefix = "u8sdk_cached_uid_";

    private static readonly string[] LoginFiles = ["login_cache", "gf_login_cache"];
    private static readonly Regex SdkDirNameRegex = new(@"\Asdk_data_[0-9a-f]{32}\z", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private sealed class Snapshot
    {
        [JsonPropertyName("version")] public int Version { get; set; } = 1;
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("display")] public string Display { get; set; } = "";
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("uid")] public string Uid { get; set; } = "";
        [JsonPropertyName("sdkDir")] public string SdkDir { get; set; } = "";
        [JsonPropertyName("fingerprint")] public string Fingerprint { get; set; } = "";
        [JsonPropertyName("files")] public Dictionary<string, string> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        [JsonPropertyName("registry")] public Dictionary<string, RegValue> Registry { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class RegValue
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("kind")] public int Kind { get; set; }

        [JsonPropertyName("text")] public string? Text { get; set; }
        [JsonPropertyName("bytes")] public byte[] Bytes { get; set; } = [];
    }

    private sealed class Ids
    {
        public string RoleId { get; init; } = "";
        public string UserId { get; init; } = "";
        public string AccountUid { get; init; } = "";
    }

    public static string MapPath(string packId, string server)
        => Path.Combine(StoreRoot(packId), $"active-{Sanitize(server)}.json");

    public static JsonObject List(string packId, string server, string mapPath = "")
    {
        string root = StoreRoot(packId);
        string active = ResolveActiveSdkDir(server, mapPath);
        string activeFingerprint = active.Length > 0 ? Fingerprint(active, server) : "";
        var accounts = new JsonArray();
        if (Directory.Exists(root))
        {
            foreach (string dir in Directory.GetDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                if (TryLoadSnapshot(Path.Combine(dir, MetaFile), out Snapshot? snapshot) && snapshot is not null)
                {
                    accounts.Add(new JsonObject
                    {
                        ["id"] = snapshot.Id,
                        ["display"] = snapshot.Display.Length > 0 ? snapshot.Display : snapshot.Id,
                        ["name"] = snapshot.Name,
                        ["uid"] = snapshot.Uid,
                        ["current"] = activeFingerprint.Length > 0 && activeFingerprint == snapshot.Fingerprint,
                    });
                }
            }
        }

        if (accounts.Count == 0 && active.Length > 0)
        {
            Ids ids = ReadIds(server);
            string uid = ids.RoleId.Length > 0 ? ids.RoleId
                : ids.UserId.Length > 0 ? ids.UserId
                : ids.AccountUid.Length > 0 ? ids.AccountUid
                : "";
            string name = LookupName(packId, uid);
            if (uid.Length > 0)
            {
                accounts.Add(new JsonObject
                {
                    ["id"] = "current",
                    ["display"] = name.Length > 0 ? $"{name}  {uid}" : uid,
                    ["name"] = name,
                    ["uid"] = uid,
                    ["current"] = true,
                });
            }
        }
        return new JsonObject { ["accounts"] = accounts };
    }

    public static JsonObject Save(string packId, string server, string mapPath = "")
    {
        EnsureGameClosed();
        string root = StoreRoot(packId);
        string active = ResolveActiveSdkDir(server, mapPath);
        if (active.Length == 0)
        {
            throw new InvalidOperationException(ProviderData.T("p.err.noActiveAccount"));
        }
        string fingerprint = Fingerprint(active, server);
        Ids ids = ReadIds(server);
        string uid = ids.RoleId.Length > 0 ? ids.RoleId
            : ids.UserId.Length > 0 ? ids.UserId
            : ids.AccountUid.Length > 0 ? ids.AccountUid
            : "";
        string name = LookupName(packId, uid);
        string display = name.Length > 0 ? $"{name}  {uid}"
            : uid.Length > 0 ? uid
            : ProviderData.T("p.err.unnamedAccount");

        if (Directory.Exists(root))
        {
            foreach (string dir in Directory.GetDirectories(root))
            {
                if (TryLoadSnapshot(Path.Combine(dir, MetaFile), out Snapshot? existing)
                    && existing is not null && existing.Fingerprint == fingerprint)
                {
                    existing.Display = display;
                    existing.Name = name;
                    existing.Uid = uid;
                    existing.Registry = CaptureRegistry(server);
                    File.WriteAllText(Path.Combine(dir, MetaFile), JsonSerializer.Serialize(existing, JsonOptions));
                    WriteActiveMap(mapPath, Path.GetFileName(active));
                    return List(packId, server);
                }
            }
        }

        string id = Guid.NewGuid().ToString("N");
        string destination = Path.Combine(root, id);
        string staging = destination + ".staging-" + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(staging);
            string data = Path.Combine(staging, DataDir);
            Dictionary<string, string> before = CaptureFiles(active);
            CopyFiles(active, data, before.Keys);
            Dictionary<string, string> copied = CaptureFiles(data);
            if (!Same(before, copied) || !Same(before, CaptureFiles(active)))
            {
                throw new InvalidOperationException(ProviderData.T("p.err.cacheChanging"));
            }
            var snapshot = new Snapshot
            {
                Id = id,
                Display = display,
                Name = name,
                Uid = uid,
                SdkDir = Path.GetFileName(active),
                Fingerprint = fingerprint,
                Files = copied,
                Registry = CaptureRegistry(server),
            };
            File.WriteAllText(Path.Combine(staging, MetaFile), JsonSerializer.Serialize(snapshot, JsonOptions));
            ReplaceDirectory(staging, destination);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
        }
        WriteActiveMap(mapPath, Path.GetFileName(active));
        return List(packId, server);
    }

    public static JsonObject Switch(string packId, string server, string id, string mapPath = "")
    {
        EnsureGameClosed();
        if (string.IsNullOrWhiteSpace(id) || id is "." or ".."
            || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new InvalidOperationException(ProviderData.T("p.err.accountNotFound"));
        }
        string snapshotPath = Path.Combine(StoreRoot(packId), id, MetaFile);
        if (!TryLoadSnapshot(snapshotPath, out Snapshot? snapshot) || snapshot is null)
        {
            throw new InvalidOperationException(ProviderData.T("p.err.accountNotFound"));
        }
        string dataPath = Path.Combine(Path.GetDirectoryName(snapshotPath)!, DataDir);
        if (!Same(snapshot.Files, CaptureFiles(dataPath)))
        {
            throw new InvalidOperationException(ProviderData.T("p.err.badSnapshot"));
        }

        string sdkRoot = SdkRoot(server);
        string active = ResolveActiveSdkDir(server, mapPath);
        if (active.Length == 0)
        {
            active = Path.Combine(sdkRoot, snapshot.SdkDir);
            Directory.CreateDirectory(active);
        }
        string staging = active + ".staging-" + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(staging);
            CopyFiles(dataPath, staging, snapshot.Files.Keys);
            if (!Same(snapshot.Files, CaptureFiles(staging)))
            {
                throw new InvalidOperationException(ProviderData.T("p.err.badSnapshot"));
            }
            ReplaceDirectory(staging, active);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
        }
        RestoreRegistry(server, snapshot.Registry);
        WriteActiveMap(mapPath, Path.GetFileName(active));
        return List(packId, server);
    }

    private static string StoreRoot(string packId)
        => Path.Combine(AppConfig.LocalFolder, "gamepacks", Sanitize(packId), SnapshotDir);

    private static string ProviderName(string server)
        => string.Equals(server, "GL", StringComparison.OrdinalIgnoreCase) ? "Gryphline" : "Hypergryph";

    private static string SdkRoot(string server)
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "AppData", "LocalLow", ProviderName(server), "Endfield");

    private static string RegistryPath(string server)
        => $@"Software\{ProviderName(server)}\Endfield";

    private static void WriteActiveMap(string mapPath, string sdkDir)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(mapPath)!);
        File.WriteAllText(mapPath, JsonSerializer.Serialize(new { sdkDir }));
    }

    private static string ResolveActiveSdkDir(string server, string mapPath = "")
    {
        string root = SdkRoot(server);
        if (!Directory.Exists(root))
        {
            return "";
        }

        if (mapPath.Length > 0 && File.Exists(mapPath))
        {
            try
            {
                string? name = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(mapPath))
                    .TryGetProperty("sdkDir", out JsonElement d) ? d.GetString() : null;
                if (IsSdkName(name) && name is not null
                    && Directory.Exists(Path.Combine(root, name))
                    && HasLoginPair(Path.Combine(root, name)))
                {
                    return Path.Combine(root, name);
                }
            }
            catch { }
        }
        return Directory.GetDirectories(root, "sdk_data_*")
            .Where(d => IsSdkName(Path.GetFileName(d)) && HasLoginPair(d))
            .OrderByDescending(d => LoginFiles.Max(f => LastWrite(Path.Combine(d, f))))
            .FirstOrDefault() ?? "";
    }

    private static bool IsSdkName(string? name)
        => name is not null && SdkDirNameRegex.IsMatch(name);

    private static string Sanitize(string value)
    {
        string s = Regex.Replace((value ?? "").ToLowerInvariant(), "[^a-z0-9-]", "-");
        return s.Trim('-') is { Length: > 0 } t ? t : "default";
    }

    private static DateTime LastWrite(string path)
    {
        try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue; }
        catch { return DateTime.MinValue; }
    }

    private static bool HasLoginPair(string directory)
    {
        foreach (string file in LoginFiles)
        {
            string path = Path.Combine(directory, file);
            if (File.Exists(path) && new FileInfo(path).Length > 0 && File.Exists(path + ".crc"))
            {
                return true;
            }
        }
        return false;
    }

    private static Dictionary<string, string> CaptureFiles(string directory)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(directory))
        {
            return result;
        }
        Capture(directory);
        return result;

        void Capture(string current)
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException(ProviderData.T("p.err.badSnapshot"));
            }
            foreach (string path in Directory.GetFiles(current))
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidOperationException(ProviderData.T("p.err.badSnapshot"));
                }
                result[Path.GetRelativePath(directory, path)] = Sha256(path);
            }
            foreach (string child in Directory.GetDirectories(current))
            {
                Capture(child);
            }
        }
    }

    private static void CopyFiles(string source, string destination, IEnumerable<string> files)
    {
        foreach (string file in files)
        {
            string target = Path.Combine(destination, file);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(source, file), target, overwrite: true);
        }
    }

    private static bool Same(Dictionary<string, string> left, Dictionary<string, string> right)
        => left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out string? value) && value == pair.Value);

    private static string Sha256(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string Fingerprint(string directory, string server)
    {
        Dictionary<string, string> files = CaptureFiles(directory);
        var text = new StringBuilder();
        foreach (var pair in files.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            text.Append(pair.Key).Append(':').Append(pair.Value).Append(';');
        }
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()));
        return Convert.ToHexString(digest)[..16];
    }

    private static void ReplaceDirectory(string staging, string destination)
    {
        string rollback = destination + ".previous-" + Guid.NewGuid().ToString("N");
        bool existed = Directory.Exists(destination);
        if (existed)
        {
            Directory.Move(destination, rollback);
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            Directory.Move(staging, destination);
        }
        catch
        {
            if (existed) Directory.Move(rollback, destination);
            throw;
        }
        if (existed)
        {
            try { Directory.Delete(rollback, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static bool TryLoadSnapshot(string path, out Snapshot? snapshot)
    {
        snapshot = null;
        try
        {
            if (!File.Exists(path)) return false;
            snapshot = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(path), JsonOptions);
            return snapshot?.Version == 1 && snapshot.Files is not null && snapshot.Registry is not null;
        }
        catch { return false; }
    }

    private static string LookupName(string packId, string uid)
    {
        if (uid.Length == 0)
        {
            return "";
        }
        try
        {
            foreach (string name in PackDataStore.List(packId, PackDataStore.CommunityAccountPrefix))
            {
                if (PackDataStore.GetText(packId, name) is not { Length: > 0 } text)
                {
                    continue;
                }
                var entry = JsonSerializer.Deserialize<PackAccountEntry>(text);
                if (entry is not null && entry.Uid == uid && entry.Name.Length > 0)
                {
                    return entry.Name;
                }
            }
        }
        catch { }
        return "";
    }

    private static Ids ReadIds(string server)
    {
        string path = RegistryPath(server);
        using var key = Registry.CurrentUser.OpenSubKey(path);
        if (key is null) return new Ids();
        return new Ids
        {
            RoleId = ReadText(key, RoleIdPrefix),
            UserId = ReadText(key, UserIdPrefix),
            AccountUid = ReadText(key, AccountUidPrefix),
        };
    }

    private static string ReadText(RegistryKey key, string prefix)
    {
        foreach (string name in key.GetValueNames())
        {
            if (!name.StartsWith(prefix, StringComparison.Ordinal)) continue;
            object? raw = key.GetValue(name);
            byte[]? bytes = raw as byte[];
            string text = bytes is not null
                ? Encoding.UTF8.GetString(bytes).TrimEnd('\0')
                : raw as string ?? "";
            if (text.Length > 0) return text;
        }
        return "";
    }

    private static Dictionary<string, RegValue> CaptureRegistry(string server)
    {
        var result = new Dictionary<string, RegValue>(StringComparer.OrdinalIgnoreCase);
        using var key = Registry.CurrentUser.OpenSubKey(RegistryPath(server));
        if (key is null) return result;
        foreach (string name in key.GetValueNames())
        {
            if (!name.StartsWith(RoleIdPrefix, StringComparison.Ordinal)
                && !name.StartsWith(UserIdPrefix, StringComparison.Ordinal)
                && !name.StartsWith(AccountUidPrefix, StringComparison.Ordinal))
            {
                continue;
            }
            object? raw = key.GetValue(name);
            string? text = raw as string;
            byte[] bytes = raw switch
            {
                byte[] b => b,
                int i => BitConverter.GetBytes(i),
                long l => BitConverter.GetBytes(l),
                _ => [],
            };
            result[name] = new RegValue
            {
                Name = name,
                Kind = (int)key.GetValueKind(name),
                Text = text,
                Bytes = bytes,
            };
        }
        return result;
    }

    private static void RestoreRegistry(string server, Dictionary<string, RegValue> values)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RegistryPath(server), writable: true);
        if (key is null) return;
        foreach (RegValue value in values.Values)
        {
            if (value.Text is not null && value.Kind == (int)RegistryValueKind.String)
            {
                key.SetValue(value.Name, value.Text, RegistryValueKind.String);
            }
            else
            {
                key.SetValue(value.Name, value.Bytes, (RegistryValueKind)value.Kind);
            }
        }
    }

    private static void EnsureGameClosed()
    {
        Process[] processes = Process.GetProcessesByName("Endfield");
        try
        {
            if (processes.Length > 0)
            {
                throw new InvalidOperationException(ProviderData.T("p.err.gameRunning"));
            }
        }
        finally
        {
            foreach (Process process in processes) process.Dispose();
        }
    }
}
