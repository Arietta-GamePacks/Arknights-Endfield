using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Endfield.Plugin;

internal static class GachaData
{

    internal const int SmallPityChar = 80;
    internal const int SmallPityWeapon = 40;
    internal const int BigPityChar = 120;
    internal const int BigPityWeapon = 80;
    internal const int ArsenalTenPullCost = 1980;

    internal static readonly Dictionary<int, int> ArsenalEarn = new() { [4] = 20, [5] = 200, [6] = 2000 };

    internal const string Color6 = "#FF5C5C";
    internal const string Color5 = "#FFD751";
    internal const string Color4 = "#A97EE3";
    internal const string FormerUpColor = "#3BA272";
    internal const string FreeMarkColor = "#FFD751";

    internal static readonly Dictionary<string, (string Label, string Kind)> CharPools = new(StringComparer.Ordinal)
    {
        ["E_CharacterGachaPoolType_Special"] = ("pool.special", "special"),
        ["E_CharacterGachaPoolType_Rerun"] = ("pool.rerun", "rerun"),
        ["E_CharacterGachaPoolType_Joint"] = ("pool.joint", "joint"),
        ["E_CharacterGachaPoolType_Standard"] = ("pool.standard", "standard"),
        ["E_CharacterGachaPoolType_Beginner"] = ("pool.beginner", "beginner"),
    };

    internal static readonly string[] CharOrder = ["special", "rerun", "joint", "standard", "beginner"];

    internal static readonly Dictionary<string, string> CharLabels = CharPools.Values
        .ToDictionary(v => v.Kind, v => v.Label, StringComparer.Ordinal);

    internal static readonly string[] FallbackCharPools = CharPools.Keys.ToArray();

    internal static readonly Dictionary<string, string> WeaponLabels = new(StringComparer.Ordinal)
    {
        ["special"] = "pool.arsenalLimited",
        ["constant"] = "pool.arsenalConstant",
        ["rerun"] = "pool.arsenalRerun",
        ["normal"] = "pool.arsenal",
    };

    internal static (string Mark, string Color) MarkFor(string tagKey, string? lang) => tagKey switch
    {
        "up" => ("up!", ""),
        "former_up" => ("up!", FormerUpColor),
        "free" => (TIn(lang, "g.mark.free"), FreeMarkColor),
        _ => ("", ""),
    };

    internal static string TagText(string tagKey, string? lang) => TIn(lang, $"g.tag.{tagKey}");

    internal static string T(string sid, params object[] args) => TIn(null, sid, args);

    internal static string TIn(string? lang, string sid, params object[] args)
        => PackLang.Text(string.IsNullOrWhiteSpace(lang) ? ProviderData.Language : lang!.Trim(), sid, args);

    private static readonly Dictionary<string, string> LangKeys = new(StringComparer.Ordinal)
    {
        ["zh-cn"] = "", ["zh-Hans"] = "", ["zh-TW"] = "zh_Hant", ["zh-Hant"] = "zh_Hant",
        ["en"] = "en", ["ja"] = "ja", ["ko"] = "ko", ["ru"] = "ru", ["th"] = "th",
    };

    internal static string CanonicalLanguage(string? lang)
    {
        string key = LangKeys.TryGetValue((lang ?? "").Trim(), out var mapped) ? mapped : "";
        return key switch { "" => "zh-cn", "zh_Hant" => "zh-TW", _ => key };
    }

    private static readonly Dictionary<string, string> ContentLangTags = new(StringComparer.Ordinal)
    {
        ["zh-cn"] = "zh-Hans", ["zh-Hans"] = "zh-Hans", ["zh-TW"] = "zh-Hant", ["zh-Hant"] = "zh-Hant",
        ["en"] = "en", ["ja"] = "ja", ["ko"] = "ko", ["ru"] = "ru", ["th"] = "th",
    };

    private static string ContentTag(string? lang)
        => string.IsNullOrWhiteSpace(lang) ? ""
           : ContentLangTags.TryGetValue(lang.Trim(), out var mapped) ? mapped : "zh-Hans";

    internal static Dictionary<string, string> ChromeFor(string? lang)
    {
        string tag = ContentTag(lang);
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["r_avg"] = TIn(tag, "g.chrome.r_avg"),
            ["r6"] = TIn(tag, "g.chrome.r6"),
            ["r5"] = TIn(tag, "g.chrome.r5"),
            ["r4"] = TIn(tag, "g.chrome.r4"),
            ["pity"] = TIn(tag, "g.chrome.pity"),
            ["count"] = TIn(tag, "g.chrome.count"),
            ["big"] = TIn(tag, "g.chrome.big"),
            ["demo"] = TIn(tag, "g.chrome.demo"),
            ["demo_sub"] = TIn(tag, "g.chrome.demoSub"),
        };
    }

    internal static Dictionary<string, string> HintsFor(string? lang)
    {
        string tag = ContentTag(lang);
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["needs_sync"] = TIn(tag, "g.hint.needsSync"),
            ["auth"] = TIn(tag, "g.hint.auth"),
        };
    }

    private static readonly Dictionary<string, Dictionary<string, string>> PoolLabelIds = new(StringComparer.Ordinal)
    {
        ["char"] = new(StringComparer.Ordinal)
        {
            ["special"] = "pool.special", ["rerun"] = "pool.rerun", ["joint"] = "pool.joint",
            ["standard"] = "pool.standard", ["beginner"] = "pool.beginner",
        },
        ["weapon"] = new(StringComparer.Ordinal)
        {
            ["special"] = "pool.arsenalLimited", ["constant"] = "pool.arsenalConstant",
            ["rerun"] = "pool.arsenalRerun", ["normal"] = "pool.arsenal",
        },
    };

    internal static string PoolLabel(string kind, bool weapon, string? lang)
    {

        string tag = ContentTag(lang);
        Dictionary<string, string> map = weapon ? PoolLabelIds["weapon"] : PoolLabelIds["char"];
        if (map.TryGetValue(kind, out var sid)) return TIn(tag, sid);
        if (weapon) return TIn(tag, "pool.arsenal");
        return CharLabels.TryGetValue(kind, out var labelSid) ? TIn(tag, labelSid) : "";
    }

    internal static bool HasBakedName(string name) => PackLang.HasName(name);

    internal static JsonArray AvailableLanguages()
    {
        var list = new JsonArray();
        if (!PackLang.HasAnyName) return list;
        list.Add(new JsonObject { ["code"] = "zh-cn", ["label"] = "简体中文" });
        list.Add(new JsonObject { ["code"] = "zh-TW", ["label"] = "繁體中文" });
        list.Add(new JsonObject { ["code"] = "en", ["label"] = "English" });
        list.Add(new JsonObject { ["code"] = "ja", ["label"] = "日本語" });
        list.Add(new JsonObject { ["code"] = "ko", ["label"] = "한국어" });
        list.Add(new JsonObject { ["code"] = "ru", ["label"] = "Русский" });
        list.Add(new JsonObject { ["code"] = "th", ["label"] = "ไทย" });
        return list;
    }

    internal static Func<string, string> NameTranslator(
        string? lang, Dictionary<string, Dictionary<string, string>>? extra)
    {
        if (!LangKeys.TryGetValue((lang ?? "").Trim(), out var key) || key.Length == 0)
        {
            return name => name;
        }
        return name =>
        {
            if (extra is not null && extra.TryGetValue(name, out var row)
                && row.TryGetValue(key, out var live) && !string.IsNullOrEmpty(live))
            {
                return live;
            }
            return PackLang.Name(key, name) ?? name;
        };
    }

    private static Dictionary<string, JsonObject>? _baked;

    internal static Dictionary<string, JsonObject> BakedPools()
    {
        if (_baked is not null) return _baked;
        var map = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var (pid, pool) in GachaPoolTable.Pools)
        {
            var row = new JsonObject
            {
                ["pool_name"] = pool.PoolName,
                ["pool_type"] = pool.PoolType,
                ["up6_ids"] = new JsonArray(pool.Up6Ids.Select(id => JsonValue.Create(id)).ToArray()),
            };
            if (pool.LimitedUpIds is { Length: > 0 } limited)
            {
                row["limited_up_ids"] = new JsonArray(limited.Select(id => JsonValue.Create(id)).ToArray());
            }
            map[pid] = row;
        }
        _baked = map;
        return map;
    }

    private static Dictionary<string, string>? _iconManifest;

    internal static Dictionary<string, string> IconManifest()
    {
        if (_iconManifest is not null) return _iconManifest;
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in WikiCatalog.Operators.Values.Concat(WikiCatalog.Weapons.Values))
        {
            if (entry.Name.Length > 0 && entry.Url.Length > 0) map[entry.Name] = entry.Url;
        }
        _iconManifest = map;
        return map;
    }
}

internal static class GachaWiki
{
    private const string CnHost = "https://zonai.skland.com";
    private const string CnReferer = "https://wiki.skland.com/";
    private const string IconReferer = "https://wiki.skland.com/";
    private const string PortHost = "https://zonai.skport.com";
    private const string PortReferer = "https://wiki.skport.com/";
    private const string DId = "5f3a9c7e2b1d4f6a8c0e2d4b6a8f1c3e";
    private const int CatalogTtlSeconds = 24 * 3600;

    private static readonly string[] IntlLangOrder = ["en", "ja", "ko", "zh_Hant", "ru_RU", "th_TH"];

    private static readonly Dictionary<string, string> IntlLangs = new(StringComparer.Ordinal)
    {
        ["en"] = "en", ["ja"] = "ja", ["ko"] = "ko", ["zh_Hant"] = "zh_Hant",
        ["ru_RU"] = "ru", ["th_TH"] = "th",
    };

    private static readonly Lazy<string?> Proxy = new(() =>
    {
        string configured = Environment.GetEnvironmentVariable("WIKI_PROXY") ?? "http://127.0.0.1:7897";
        return configured.Trim().Length == 0 ? null : configured.Trim();
    });

    private static readonly HttpClient Direct = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly Dictionary<string, HttpClient> Proxied = new(StringComparer.Ordinal);
    private static readonly object ProxiedLock = new();

    internal static HttpClient ClientFor(string? proxy)
    {
        if (string.IsNullOrEmpty(proxy)) return Direct;
        lock (ProxiedLock)
        {
            if (Proxied.TryGetValue(proxy, out var client)) return client;
            var handler = new HttpClientHandler { Proxy = new WebProxy(proxy), UseProxy = true };
            client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
            Proxied[proxy] = client;
            return client;
        }
    }

    internal static string GetString(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value)
           && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();

    internal static string Sign(string path, string query, long ts, string token)
    {
        string payload = "{\"platform\":\"3\",\"timestamp\":\"" + ts.ToString(CultureInfo.InvariantCulture)
                         + "\",\"dId\":\"" + DId + "\",\"vName\":\"1.0.0\"}";
        string message = path + (query ?? "") + ts.ToString(CultureInfo.InvariantCulture) + payload;
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(token ?? ""));
        string hmacHex = Hex(hmac.ComputeHash(Encoding.UTF8.GetBytes(message)));
        return Hex(MD5.HashData(Encoding.UTF8.GetBytes(hmacHex)));
    }

    internal static async Task<JsonObject?> ApiGet(
        string pathQuery, string token, string? lang, string host, string referer,
        string? proxy, CancellationToken ct)
    {
        int cut = pathQuery.IndexOf('?');
        string path = cut < 0 ? pathQuery : pathQuery[..cut];
        string query = cut < 0 ? "" : pathQuery[(cut + 1)..];
        long ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, host + pathQuery);
            request.Headers.TryAddWithoutValidation("platform", "3");
            request.Headers.TryAddWithoutValidation("timestamp", ts.ToString(CultureInfo.InvariantCulture));
            request.Headers.TryAddWithoutValidation("dId", DId);
            request.Headers.TryAddWithoutValidation("vName", "1.0.0");
            request.Headers.TryAddWithoutValidation("sign", Sign(path, query, ts, token));
            request.Headers.TryAddWithoutValidation("Referer", referer);
            request.Headers.TryAddWithoutValidation("User-Agent", HttpJsonClient.UserAgentValue);
            if (!string.IsNullOrEmpty(lang)) request.Headers.TryAddWithoutValidation("sk-language", lang);

            using var response = await ClientFor(proxy).SendAsync(request, ct).ConfigureAwait(false);
            string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return JsonNode.Parse(text) as JsonObject;
        }
        catch
        {
            return null;
        }
    }

    internal static async Task<Dictionary<string, string>> LiveCatalogNames(CancellationToken ct)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            JsonObject? refresh = await ApiGet("/web/v1/auth/refresh", "", null, CnHost, CnReferer, null, ct)
                .ConfigureAwait(false);
            string token = refresh?["data"]?["token"] is JsonNode node ? node.GetValueKind() == JsonValueKind.String
                ? node.GetValue<string>() : "" : "";
            if (token.Length == 0) return names;
            string query = "/web/v1/wiki/item/catalog?typeMainId=1&onlyOnline=true&_="
                           + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                JsonObject? response = await ApiGet(query, token, null, CnHost, CnReferer, null, ct)
                    .ConfigureAwait(false);
                foreach (var sub in SubTypes(response))
                {
                    string id = sub["id"] is JsonNode idNode ? AsText(idNode) : "";
                    if (id is not ("1" or "2")) continue;
                    if (sub["items"] is not JsonArray items) continue;
                    foreach (var item in items)
                    {
                        if (item is not JsonObject entry) continue;
                        string url = entry["brief"] is JsonObject brief && brief["cover"] is JsonNode cover
                            ? AsText(cover) : "";
                        string name = AsText(entry["name"]).Trim();
                        if (name.Length > 0 && url.Length > 0) names[name] = url;
                    }
                }
                if (names.Count > 0) return names;
                await Task.Delay(2000, ct).ConfigureAwait(false);
            }
        }
        catch
        {

        }
        return names;
    }

    private static IEnumerable<JsonObject> SubTypes(JsonObject? response)
    {
        if (response?["data"] is not JsonObject data) yield break;
        if (data["catalog"] is not JsonArray catalog || catalog.Count == 0) yield break;
        if (catalog[0] is not JsonObject first) yield break;
        if (first["typeSub"] is not JsonArray subs) yield break;
        foreach (var sub in subs)
        {
            if (sub is JsonObject obj) yield return obj;
        }
    }

    internal static async Task<List<(string Key, string Name)>> CatalogEntries(
        string token, string? lang, string host, string referer, string? proxy, CancellationToken ct)
    {
        var entries = new List<(string Key, string Name)>();
        string query = "/web/v1/wiki/item/catalog?typeMainId=1&onlyOnline=true&_="
                       + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            JsonObject? response = await ApiGet(query, token, lang, host, referer, proxy, ct).ConfigureAwait(false);
            entries.Clear();
            foreach (var sub in SubTypes(response))
            {
                string id = AsText(sub["id"]);
                if (id is not ("1" or "2")) continue;
                if (sub["items"] is not JsonArray items) continue;
                foreach (var item in items)
                {
                    if (item is not JsonObject entry) continue;
                    string key = "";
                    if (entry["brief"] is JsonObject brief && brief["associate"] is JsonObject associate)
                    {
                        key = AsText(associate["id"]).Trim();
                    }
                    if (key.Length == 0) key = AsText(entry["itemId"]).Trim();
                    string name = AsText(entry["name"]).Trim();
                    if (key.Length > 0 && name.Length > 0) entries.Add((key, name));
                }
            }
            if (entries.Count > 0) return entries;
            await Task.Delay(2000, ct).ConfigureAwait(false);
        }
        return entries;
    }

    internal static async Task<Dictionary<string, Dictionary<string, string>>> LiveIntlNames(
        string packId, HashSet<string> missing, bool allowDownload, CancellationToken ct)
    {
        var live = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        const string cacheName = "gacha-names-live.json";
        try
        {
            string? cached = Arietta.Features.GamePacks.PackDataStore.GetText(packId, cacheName);
            if (!string.IsNullOrEmpty(cached))
            {
                JsonNode? loaded = JsonNode.Parse(cached);
                if (loaded is JsonObject obj)
                {
                    foreach (var (name, row) in obj)
                    {
                        if (row is not JsonObject langs) continue;
                        var map = new Dictionary<string, string>(StringComparer.Ordinal);
                        foreach (var (code, value) in langs)
                        {
                            if (value is not null) map[code] = AsText(value);
                        }
                        live[name] = map;
                    }
                }
            }
        }
        catch
        {

        }
        if (!allowDownload || missing.Count == 0 || missing.All(m => live.ContainsKey(m))) return live;

        try
        {
            JsonObject? refresh = await ApiGet("/web/v1/auth/refresh", "", null, CnHost, CnReferer, null, ct)
                .ConfigureAwait(false);
            string token = refresh?["data"]?["token"] is JsonNode node && node.GetValueKind() == JsonValueKind.String
                ? node.GetValue<string>() : "";
            if (token.Length == 0) return live;

            var cn = (await CatalogEntries(token, null, CnHost, CnReferer, null, ct).ConfigureAwait(false))
                .GroupBy(e => e.Key, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First().Name, StringComparer.Ordinal);
            if (cn.Count == 0) return live;

            var intl = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            foreach (string lang in IntlLangOrder)
            {
                string key = IntlLangs[lang];
                foreach (var (associateId, name) in await CatalogEntries(
                             token, lang, PortHost, PortReferer, Proxy.Value, ct).ConfigureAwait(false))
                {
                    if (!intl.TryGetValue(associateId, out var row))
                    {
                        row = new Dictionary<string, string>(StringComparer.Ordinal);
                        intl[associateId] = row;
                    }
                    row[key] = name;
                }
            }
            foreach (var (associateId, zhName) in cn)
            {
                if (intl.TryGetValue(associateId, out var row) && !live.ContainsKey(zhName)) live[zhName] = row;
            }
            if (live.Count > 0)
            {
                Arietta.Features.GamePacks.PackDataStore.SetText(packId, cacheName,
                    JsonSerializer.Serialize(live, new JsonSerializerOptions
                    {
                        WriteIndented = true,
                        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                    }));
            }
        }
        catch
        {

        }
        return live;
    }

    internal static string AsText(JsonNode? node)
    {
        if (node is null) return "";
        try
        {
            return node.GetValueKind() switch
            {
                JsonValueKind.String => node.GetValue<string>() ?? "",
                JsonValueKind.Null or JsonValueKind.Undefined => "",
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => node.ToJsonString(),
            };
        }
        catch
        {
            return "";
        }
    }
}

internal sealed class GachaIcons
{
    private const int MaxWorkers = 6;
    private const double BudgetSeconds = 20.0;

    private readonly string? _cacheDir;
    private readonly bool _allowDownload;
    private Dictionary<string, string> _live = new(StringComparer.Ordinal);
    private DateTimeOffset _liveTs = DateTimeOffset.MinValue;

    internal GachaIcons(string? dataDir, bool allowDownload)
    {
        _cacheDir = string.IsNullOrWhiteSpace(dataDir) ? null : Path.Combine(dataDir, "gacha-icons");
        _allowDownload = allowDownload;
    }

    private static readonly Regex UnsafeChars = new(@"[\\/:*?""<>|\s]+", RegexOptions.Compiled);

    internal static string SafeName(string name)
    {
        string cleaned = UnsafeChars.Replace(name ?? "", "_").Trim('_');
        if (cleaned.Length > 60) cleaned = cleaned[..60];
        return cleaned.Length == 0 ? "unnamed" : cleaned;
    }

    private static bool IsPng(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            using var stream = File.OpenRead(path);
            Span<byte> head = stackalloc byte[4];
            return stream.Read(head) == 4 && head[0] == 0x89 && head[1] == 0x50 && head[2] == 0x4E && head[3] == 0x47;
        }
        catch
        {
            return false;
        }
    }

    private string? CachedPath(string name)
    {
        string trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0 || _cacheDir is null) return null;
        string dest = Path.Combine(_cacheDir, SafeName(trimmed) + ".png");
        return IsPng(dest) ? dest : null;
    }

    private async Task<string?> UrlFor(string name, CancellationToken ct)
    {
        if (GachaData.IconManifest().TryGetValue(name, out var url) && url.Length > 0) return url;
        if (!_allowDownload) return null;

        if ((DateTimeOffset.UtcNow - _liveTs).TotalSeconds > 24 * 3600)
        {
            _live = await GachaWiki.LiveCatalogNames(ct).ConfigureAwait(false);
            _liveTs = DateTimeOffset.UtcNow;
        }
        return _live.TryGetValue(name, out var liveUrl) ? liveUrl : null;
    }

    private async Task<string?> Download(string url, string dest, CancellationToken ct)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", HttpJsonClient.UserAgentValue);
            request.Headers.TryAddWithoutValidation("Referer", "https://wiki.skland.com/");
            using var response = await GachaWiki.ClientFor(null).SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            byte[] bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            string temp = dest + ".tmp";
            await File.WriteAllBytesAsync(temp, bytes, ct).ConfigureAwait(false);
            if (IsPng(temp))
            {
                File.Move(temp, dest, overwrite: true);
                return dest;
            }
            File.Delete(temp);
        }
        catch
        {

        }
        return null;
    }

    internal async Task<string?> Resolve(string name, CancellationToken ct)
    {
        string trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0 || _cacheDir is null) return null;
        string? cached = CachedPath(trimmed);
        if (cached is not null) return cached;
        string? url = await UrlFor(trimmed, ct).ConfigureAwait(false);
        if (url is null || url.Length == 0) return null;
        return await Download(url, Path.Combine(_cacheDir, SafeName(trimmed) + ".png"), ct).ConfigureAwait(false);
    }

    internal async Task<Dictionary<string, string>> ResolveMany(IEnumerable<string> names, CancellationToken ct)
    {
        var todo = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string raw in names)
        {
            string name = (raw ?? "").Trim();
            if (name.Length > 0 && seen.Add(name)) todo.Add(name);
        }

        var resolved = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        var missing = new List<string>();
        foreach (string name in todo)
        {
            string? cached = CachedPath(name);
            if (cached is not null) resolved[name] = cached;
            else missing.Add(name);
        }
        if (!_allowDownload || missing.Count == 0) return new Dictionary<string, string>(resolved, StringComparer.Ordinal);

        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(BudgetSeconds);
        using var gate = new SemaphoreSlim(MaxWorkers);
        var tasks = missing.Select(async name =>
        {
            TimeSpan left = deadline - DateTimeOffset.UtcNow;
            if (left <= TimeSpan.Zero) return;
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                TimeSpan remaining = deadline - DateTimeOffset.UtcNow;
                if (remaining <= TimeSpan.Zero) return;
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(remaining);
                string? path = await Resolve(name, cts.Token).ConfigureAwait(false);
                if (path is not null) resolved[name] = path;
            }
            catch
            {

            }
            finally
            {
                gate.Release();
            }
        });
        await Task.WhenAll(tasks).ConfigureAwait(false);
        return new Dictionary<string, string>(resolved, StringComparer.Ordinal);
    }
}
