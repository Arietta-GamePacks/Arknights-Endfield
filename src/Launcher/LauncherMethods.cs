using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Endfield.Plugin;

public static partial class LauncherMethods
{
    private const string AsHost = "https://as.hypergryph.com";
    private const string BindingHost = "https://binding-api-account-prod.hypergryph.com";
    private const string HgAppCode = "be36d44aa36bfb5b";
    private const string GameAppCode = "endfield";

    private static readonly Dictionary<string, string> GachaLogPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        ["hypergryph"] = "AppData/LocalLow/Hypergryph/Endfield/sdklogs/HGWebview.log",
        ["gryphline"] = "AppData/LocalLow/Gryphline/Endfield/sdklogs/HGWebview.log",
    };

    [GeneratedRegex(@"https://ef-webview\.(hypergryph|gryphline)\.com/page/gacha_[^\s\""'<>\\]*")]
    private static partial Regex GachaUrlRegex();

    private static string Param(JsonObject p, params string[] keys)
    {
        foreach (string key in keys)
        {
            if (p[key] is JsonNode node && node.GetValueKind() == JsonValueKind.String)
            {
                string value = node.GetValue<string>()?.Trim() ?? "";
                if (value.Length > 0) return value;
            }
        }
        return "";
    }

    private static JsonObject Common(ProviderData.Channel channel, string language) => new()
    {
        ["appcode"] = channel.AppCode,
        ["language"] = language,
        ["channel"] = channel.ChannelCode,
        ["sub_channel"] = channel.SubChannel,
        ["platform"] = "Windows",
        ["source"] = "launcher",
    };

    private static async Task<(JsonArray Banners, JsonArray Groups)> FetchNotice(
        ProviderData.Channel channel, string language, CancellationToken ct)
    {
        JsonObject common = Common(channel, language);
        var body = new JsonObject
        {
            ["seq"] = channel.Seq,
            ["proxy_reqs"] = new JsonArray
            {
                new JsonObject { ["kind"] = "get_banner", ["get_banner_req"] = common.DeepClone() },
                new JsonObject { ["kind"] = "get_announcement", ["get_announcement_req"] = common.DeepClone() },
            },
        };
        JsonElement rsp = await HttpJsonClient.Json(channel.Url, body, ct).ConfigureAwait(false);
        if (rsp.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException(ProviderData.T("p.err.noticeBad"));
        }
        var banners = new JsonArray();
        var groups = new JsonArray();
        if (!rsp.TryGetProperty("proxy_rsps", out var reqs)) return (banners, groups);

        JsonElement Find(string kind, string field)
        {
            foreach (var r in reqs.EnumerateArray())
            {
                if (r.ValueKind == JsonValueKind.Object
                    && r.TryGetProperty("kind", out var k) && k.GetString() == kind
                    && r.TryGetProperty(field, out var f))
                {
                    return f;
                }
            }
            return default;
        }

        JsonElement bannerRsp = Find("get_banner", "get_banner_rsp");
        if (bannerRsp.ValueKind == JsonValueKind.Object && bannerRsp.TryGetProperty("banners", out var bs))
        {
            foreach (var b in bs.EnumerateArray())
            {
                string url = GetString(b, "url");
                if (url.Length > 0)
                {
                    banners.Add(new JsonObject { ["url"] = url, ["jump_url"] = GetString(b, "jump_url") });
                }
            }
        }

        JsonElement annRsp = Find("get_announcement", "get_announcement_rsp");
        if (annRsp.ValueKind == JsonValueKind.Object && annRsp.TryGetProperty("tabs", out var tabs))
        {
            foreach (var tab in tabs.EnumerateArray())
            {
                var items = new JsonArray();
                if (tab.TryGetProperty("announcements", out var anns))
                {
                    foreach (var a in anns.EnumerateArray())
                    {
                        string date = "";
                        if (a.TryGetProperty("start_ts", out var ts) && ts.ValueKind == JsonValueKind.Number
                            && long.TryParse(ts.GetRawText(), out long ms))
                        {
                            try { date = DateTimeOffset.FromUnixTimeMilliseconds(ms).ToString("yyyy-MM-dd"); }
                            catch { date = ""; }
                        }
                        items.Add(new JsonObject
                        {
                            ["title"] = GetString(a, "content"),
                            ["date"] = date,
                            ["link"] = GetString(a, "jump_url"),
                        });
                    }
                }
                if (items.Count > 0)
                {
                    groups.Add(new JsonObject { ["header"] = GetString(tab, "tabName"), ["items"] = items });
                }
            }
        }
        return (banners, groups);
    }

    private static string GetString(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : "";

    public static async Task<object> Notice(JsonObject p, CancellationToken ct)
    {
        var channel = ProviderData.ResolveChannel(Param(p, "server"));
        string language = ProviderData.ResolveNoticeLanguage(channel, Param(p, "lang", "ui_lang"));
        (JsonArray banners, JsonArray groups) = await FetchNotice(channel, language, ct).ConfigureAwait(false);
        if (banners.Count == 0 && groups.Count == 0 && channel.FixedLanguage is null && language != "en-us")
        {
            (banners, groups) = await FetchNotice(channel, "en-us", ct).ConfigureAwait(false);
        }
        if (banners.Count == 0 && groups.Count == 0)
        {
            throw new InvalidOperationException(ProviderData.T("p.err.noticeEmpty"));
        }
        return new JsonObject { ["banners"] = banners, ["groups"] = groups };
    }

    public static async Task<object> Background(JsonObject p, CancellationToken ct)
    {
        var channel = ProviderData.ResolveChannel(Param(p, "server"));
        string language = ProviderData.ResolveNoticeLanguage(channel, Param(p, "lang", "ui_lang"));
        var body = new JsonObject
        {
            ["seq"] = channel.Seq,
            ["proxy_reqs"] = new JsonArray
            {
                new JsonObject { ["kind"] = "get_main_bg_image", ["get_main_bg_image_req"] = Common(channel, language) },
            },
        };
        JsonElement rsp = await HttpJsonClient.Json(channel.Url, body, ct).ConfigureAwait(false);
        JsonElement bg = default;
        if (rsp.ValueKind == JsonValueKind.Object && rsp.TryGetProperty("proxy_rsps", out var reqs))
        {
            foreach (var r in reqs.EnumerateArray())
            {
                if (r.ValueKind == JsonValueKind.Object
                    && r.TryGetProperty("kind", out var k) && k.GetString() == "get_main_bg_image"
                    && r.TryGetProperty("get_main_bg_image_rsp", out var inner)
                    && inner.ValueKind == JsonValueKind.Object
                    && inner.TryGetProperty("main_bg_image", out var found))
                {
                    bg = found;
                    break;
                }
            }
        }
        string video = bg.ValueKind == JsonValueKind.Object ? GetString(bg, "video_url") : "";
        if (video.Length == 0)
        {
            throw new InvalidOperationException(ProviderData.T("p.err.bgEmpty"));
        }
        return new JsonObject { ["video"] = video, ["poster"] = bg.ValueKind == JsonValueKind.Object ? GetString(bg, "url") : "" };
    }

    public static async Task<JsonObject> ResolveCredential(string token, CancellationToken ct)
    {
        if (token.Length == 0)
        {
            throw new InvalidOperationException(ProviderData.T("p.err.emptyToken"));
        }
        JsonElement granted = await HttpJsonClient.Json($"{AsHost}/user/oauth2/v2/grant",
            new JsonObject { ["token"] = token, ["appCode"] = HgAppCode, ["type"] = 1 }, ct).ConfigureAwait(false);
        if (GetInt(granted, "status") != 0) throw new InvalidOperationException(ProviderData.T("p.err.credInvalid"));
        string oauth = GetString(granted.GetProperty("data"), "token");
        if (oauth.Length == 0) throw new InvalidOperationException(ProviderData.T("p.err.grantNoToken"));

        string listingUrl = $"{BindingHost}/account/binding/v1/binding_list?token={Uri.EscapeDataString(oauth)}&appCode={GameAppCode}";
        JsonElement listing = await HttpJsonClient.Json(listingUrl, null, ct).ConfigureAwait(false);
        if (GetInt(listing, "status") != 0)
        {
            throw new InvalidOperationException(ProviderData.T("p.err.bindingList", GetString(listing, "msg")));
        }
        JsonElement binding = default;
        if (listing.TryGetProperty("data", out var data) && data.TryGetProperty("list", out var apps))
        {
            foreach (var app in apps.EnumerateArray())
            {
                if (GetString(app, "appCode") != GameAppCode) continue;
                if (!app.TryGetProperty("bindingList", out var bindings)) continue;
                foreach (var b in bindings.EnumerateArray())
                {
                    if (ulong.TryParse(GetString(b, "uid"), out _)) { binding = b; break; }
                }
                if (binding.ValueKind != JsonValueKind.Undefined) break;
            }
        }
        if (binding.ValueKind == JsonValueKind.Undefined)
        {
            throw new InvalidOperationException(ProviderData.T("p.err.noBinding"));
        }
        JsonElement role = default;
        if (binding.TryGetProperty("roles", out var roles) && roles.GetArrayLength() > 0) role = roles[0];
        string serverId = GetString(role, "serverId"); if (serverId.Length == 0) serverId = "1";
        string roleId = GetString(role, "roleId");

        JsonElement exchanged = await HttpJsonClient.Json($"{BindingHost}/account/binding/v1/u8_token_by_uid",
            new JsonObject { ["token"] = oauth, ["uid"] = GetString(binding, "uid") }, ct).ConfigureAwait(false);
        if (GetInt(exchanged, "status") != 0)
        {
            throw new InvalidOperationException(ProviderData.T("p.err.u8Exchange", GetString(exchanged, "msg")));
        }
        string u8 = exchanged.TryGetProperty("data", out var d2) ? GetString(d2, "token") : "";
        if (u8.Length == 0) throw new InvalidOperationException(ProviderData.T("p.err.noU8"));

        return new JsonObject
        {
            ["u8_token"] = u8,
            ["uid"] = roleId.Length > 0 ? roleId : GetString(binding, "uid"),
            ["role_id"] = roleId,
            ["server_id"] = serverId,
            ["channel"] = GetString(binding, "channelName"),
            ["nickname"] = GetString(binding, "nickName"),
        };
    }

    private static int GetInt(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v)
           && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : -1;

    private static string AccountContext(JsonObject p, out string packId, out string server, out string mapPath)
    {
        packId = Param(p, "pack_id");
        server = Param(p, "server");
        mapPath = GameAccountStore.MapPath(packId, server);
        return mapPath;
    }

    public static Task<object> Accounts(JsonObject p, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _ = AccountContext(p, out string packId, out string server, out string mapPath);
        return Task.FromResult<object>(GameAccountStore.List(packId, server, mapPath));
    }

    public static Task<object> SaveAccount(JsonObject p, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _ = AccountContext(p, out string packId, out string server, out string mapPath);
        return Task.FromResult<object>(GameAccountStore.Save(packId, server, mapPath));
    }

    public static Task<object> SwitchAccount(JsonObject p, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string id = Param(p, "account", "id");
        if (id.Length == 0)
        {
            throw new InvalidOperationException(ProviderData.T("p.err.accountNotFound"));
        }
        _ = AccountContext(p, out string packId, out string server, out string mapPath);

        if (id == "current")
        {
            return Task.FromResult<object>(GameAccountStore.List(packId, server, mapPath));
        }
        return Task.FromResult<object>(GameAccountStore.Switch(packId, server, id, mapPath));
    }

    private static async Task<JsonObject?> ParseGachaLink(string text, CancellationToken ct)
    {
        Match match = GachaUrlRegex().Match(text);
        if (!match.Success) return null;
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(match.Value).Query);
        string Pick(params string[] keys)
        {
            foreach (string key in keys)
            {
                string value = query[key]?.Trim() ?? "";
                if (value.Length > 0) return value;
            }
            return "";
        }
        string u8 = Pick("u8_token", "token");
        if (u8.Length == 0) return null;
        string provider = match.Groups[1].Value;
        string server = Pick("server_id", "serverId", "serverid", "server"); if (server.Length == 0) server = "1";
        string uid = await QueryUidFromU8(u8, provider, server, ct).ConfigureAwait(false);
        return new JsonObject
        {
            ["provider"] = provider,
            ["u8_token"] = u8,
            ["server_id"] = server,
            ["channel"] = Pick("channel"),
            ["uid"] = uid,
        };
    }

    public static async Task<string> QueryUidFromU8(string u8, string provider, string server, CancellationToken ct)
    {
        try
        {
            JsonElement res = await HttpJsonClient.Json($"https://u8.{provider}.com/game/role/v1/query_role_list",
                new JsonObject { ["token"] = u8, ["serverId"] = server }, ct).ConfigureAwait(false);
            if (!res.TryGetProperty("data", out var data) || !data.TryGetProperty("roles", out var roles)) return "";
            JsonElement? fallback = null;
            foreach (var role in roles.EnumerateArray())
            {
                string roleId = GetString(role, "roleId");
                if (roleId.Length == 0) continue;
                fallback ??= role;
                if (GetString(role, "serverId") == server) return roleId;
            }
            return fallback is null ? "" : GetString(fallback.Value, "roleId");
        }
        catch { return ""; }
    }

    public static async Task<object> GachaUrl(JsonObject p, CancellationToken ct)
    {
        string pasted = Param(p, "url");
        if (pasted.Length > 0)
        {
            JsonObject? parsed = await ParseGachaLink(pasted, ct).ConfigureAwait(false);
            if (parsed is null) throw new InvalidOperationException(ProviderData.T("p.err.badGachaUrl"));
            return parsed;
        }
        string prefer = Param(p, "provider");
        var order = GachaLogPaths.Keys.Where(k => prefer.Length == 0 || k.Equals(prefer, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (string provider in order)
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), GachaLogPaths[provider]);
            if (!File.Exists(path)) continue;
            string[] lines = File.ReadAllLines(path);
            for (int i = lines.Length - 1; i >= Math.Max(0, lines.Length - 4000); i--)
            {
                JsonObject? parsed = await ParseGachaLink(lines[i], ct).ConfigureAwait(false);
                if (parsed is not null) return parsed;
            }
        }
        throw new InvalidOperationException(ProviderData.T("p.err.noLogUrl"));
    }
}
