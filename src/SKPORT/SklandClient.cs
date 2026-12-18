using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Endfield.Plugin;

internal sealed partial class SklandClient
{
    private const string AsHost = "https://as.hypergryph.com";
    private const string SkHost = "https://zonai.skland.com";
    private const string SklandAppCode = "4ca99fa6b56cc2ba";
    private const string Platform = "1";
    private const string Did = "de9759a5afaa634f";
    private const string VName = "1.0.1";
    private const int TsOffset = -5;

    private readonly HttpClient _http;
    private string _token = "";

    internal SklandClient(HttpClient http, string token = "")
    {
        _http = http;
        _token = token;
    }

    internal void SetToken(string token) => _token = token;

    internal sealed class SklandException : Exception
    {
        internal SklandException(string message) : base(message) { }
    }

    private static string GetString(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : "";

    internal async Task<JsonElement> Request(string url, JsonObject? body = null,
        Dictionary<string, string>? headers = null, string method = "", byte[]? rawBody = null,
        CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(string.IsNullOrEmpty(method) ? (body is null ? HttpMethod.Get : HttpMethod.Post) : new HttpMethod(method), url);
        req.Headers.TryAddWithoutValidation("User-Agent", HttpJsonClient.UserAgentValue);
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        if (rawBody is not null)
        {
            req.Content = new ByteArrayContent(rawBody);
            req.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json") { CharSet = "UTF-8" };
        }
        else if (body is not null)
        {
            req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }
        if (headers is not null)
        {
            foreach (var kv in headers) req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
        }
        string raw;
        try
        {
            using var rsp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            raw = await rsp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            throw new SklandException(ProviderData.T("err.network", ex.Message));
        }
        try { return JsonDocument.Parse(raw).RootElement.Clone(); }
        catch { throw new SklandException(ProviderData.T("k.err.notJson", raw.Length > 160 ? raw[..160] : raw)); }
    }

    internal async Task<(string Cred, string Secret)> Login(string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token)) throw new SklandException(ProviderData.T("k.err.noCred"));
        JsonElement grant = await Request($"{AsHost}/user/oauth2/v2/grant",
            new JsonObject { ["token"] = token, ["appCode"] = SklandAppCode, ["type"] = 0 }, ct: ct).ConfigureAwait(false);
        string code = grant.TryGetProperty("data", out var gd) ? GetString(gd, "code") : "";
        if (code.Length == 0) throw new SklandException(ProviderData.T("k.err.credInvalid"));
        JsonElement credRsp = await Request($"{SkHost}/api/v1/user/auth/generate_cred_by_code",
            new JsonObject { ["kind"] = 1, ["code"] = code }, ct: ct).ConfigureAwait(false);
        JsonElement data = credRsp.TryGetProperty("data", out var d) ? d : default;
        string cred = GetString(data, "cred"), secret = GetString(data, "token");
        if (GetInt(credRsp, "code") != 0 || cred.Length == 0 || secret.Length == 0)
        {
            throw new SklandException(ProviderData.T("k.err.credExchange", GetString(credRsp, "message")));
        }
        return (cred, secret);
    }

    private static int GetInt(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v)
           && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : -1;

    private static (string Sign, Dictionary<string, string> Headers) Sign(string path, string payload, string cred, string secret)
    {
        string ts = (DateTimeOffset.UtcNow.ToUnixTimeSeconds() + TsOffset).ToString();
        var four = new Dictionary<string, string>
        {
            ["platform"] = Platform, ["timestamp"] = ts, ["dId"] = Did, ["vName"] = VName,
        };
        string fourJson = "{\"platform\":\"" + Platform + "\",\"timestamp\":\"" + ts +
                          "\",\"dId\":\"" + Did + "\",\"vName\":\"" + VName + "\"}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        byte[] mac = hmac.ComputeHash(Encoding.UTF8.GetBytes(path + payload + ts + fourJson));
        string sign = MD5.HashData(Encoding.UTF8.GetBytes(Convert.ToHexString(mac).ToLowerInvariant())) is var md5
            ? Convert.ToHexString(md5).ToLowerInvariant() : "";
        var headers = new Dictionary<string, string>(four) { ["cred"] = cred, ["sign"] = sign };
        return (sign, headers);
    }

    internal async Task<JsonElement> SignedGet(string path, string query, string cred, string secret,
        CancellationToken ct, bool retryOnNotLoggedIn = true)
    {
        var (_, headers) = Sign(path, query, cred, secret);
        JsonElement rsp = await Request(SkHost + path + (query.Length > 0 ? "?" + query : ""),
            headers: headers, ct: ct).ConfigureAwait(false);
        int code = GetInt(rsp, "code");

        if (code == 10002 && _token.Length > 0 && retryOnNotLoggedIn)
        {
            var (freshCred, freshSecret) = await Login(_token, ct).ConfigureAwait(false);
            return await SignedGet(path, query, freshCred, freshSecret, ct, false).ConfigureAwait(false);
        }
        if (code != 0)
        {
            throw new SklandException(ProviderData.T("k.err.sklandCode", code, GetString(rsp, "message")));
        }
        return rsp.TryGetProperty("data", out var data) ? data : default;
    }

    internal async Task<JsonElement> SignedPost(string path, string body, string cred, string secret,
        CancellationToken ct, Dictionary<string, string>? extraHeaders = null, bool retryOnNotLoggedIn = true)
    {
        var (_, headers) = Sign(path, body, cred, secret);
        if (extraHeaders is not null)
        {
            foreach (var kv in extraHeaders) headers[kv.Key] = kv.Value;
        }
        JsonElement rsp = await Request(SkHost + path, headers: headers, method: "POST",
            rawBody: Encoding.UTF8.GetBytes(body), ct: ct).ConfigureAwait(false);
        int code = GetInt(rsp, "code");
        if (code == 10002 && _token.Length > 0 && retryOnNotLoggedIn)
        {
            var (freshCred, freshSecret) = await Login(_token, ct).ConfigureAwait(false);
            return await SignedPost(path, body, freshCred, freshSecret, ct, extraHeaders, false).ConfigureAwait(false);
        }
        if (code != 0)
        {
            throw new SklandException(ProviderData.T("k.err.sklandCode", code, GetString(rsp, "message")));
        }
        return rsp.TryGetProperty("data", out var data) ? data : default;
    }

    internal async Task<(string Query, string RoleId, string ServerId)> BindingQuery(string cred, string secret, CancellationToken ct)
    {
        JsonElement binding = await SignedGet("/api/v1/game/player/binding", "", cred, secret, ct).ConfigureAwait(false);
        JsonElement app = default;
        if (binding.TryGetProperty("list", out var list))
        {
            foreach (var a in list.EnumerateArray())
            {
                if (GetString(a, "appCode") == "endfield") { app = a; break; }
            }
        }
        JsonElement bound = default, role = default;
        if (app.ValueKind == JsonValueKind.Object && app.TryGetProperty("bindingList", out var entries) && entries.GetArrayLength() > 0)
        {
            bound = entries[0];
            if (bound.TryGetProperty("roles", out var roles) && roles.GetArrayLength() > 0) role = roles[0];
        }
        string roleId = GetString(role, "roleId");
        string serverId = GetString(role, "serverId");
        if (serverId.Length == 0) serverId = GetString(bound, "channelMasterId");
        if (roleId.Length == 0) throw new SklandException(ProviderData.T("k.err.noRoleId"));

        JsonElement teenager = await SignedGet("/api/v1/user/teenager", "", cred, secret, ct).ConfigureAwait(false);
        JsonElement teen = teenager.TryGetProperty("teenager", out var t) ? t : default;
        string userId = GetString(teen, "userId");
        if (userId.Length == 0) throw new SklandException(ProviderData.T("k.err.noUserId"));

        string q = $"roleId={Uri.EscapeDataString(roleId)}&serverId={Uri.EscapeDataString(serverId)}&userId={Uri.EscapeDataString(userId)}";
        return (q, roleId, serverId);
    }
}
