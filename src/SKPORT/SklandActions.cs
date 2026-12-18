using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Endfield.Plugin;

public static class SklandActions
{
    private static readonly Dictionary<int, string> ScanStates = new()
    {
        [0] = "confirmed", [100] = "pending", [101] = "scanned", [102] = "expired",
    };

    private static JsonObject OkResult(string? credential = null, string? state = null, string? scanId = null, string? url = null)
    {
        var obj = new JsonObject { ["ok"] = true };
        if (credential is not null) obj["credential"] = credential;
        if (state is not null) obj["state"] = state;
        if (scanId is not null) obj["scanId"] = scanId;
        if (url is not null) obj["url"] = url;
        return obj;
    }

    private static JsonObject FailResult(string message) => new() { ["ok"] = false, ["message"] = message };

    public static async Task<JsonObject> CommunityAction(JsonObject p, CancellationToken ct)
    {
        string action = ProviderUtil.Param(p, "action");
        var client = new SklandClient(HttpJsonClient.Http);
        try
        {
            switch (action)
            {
                case "login-sms-send":
                {
                    string phone = ProviderUtil.Param(p, "phone");
                    var body = new JsonObject { ["phone"] = phone, ["type"] = 2 };
                    if (p["captcha"] is JsonObject captcha) body["captcha"] = captcha.DeepClone();
                    JsonElement rsp = await client.Request("https://as.hypergryph.com/general/v1/send_phone_code",
                        body, LoginHeaders(), ct: ct).ConfigureAwait(false);
                    int status = rsp.ValueKind == JsonValueKind.Object && rsp.TryGetProperty("status", out var s)
                        && s.ValueKind == JsonValueKind.Number ? s.GetInt32() : -1;
                    if (status == 0) return OkResult();
                    return OkResult();
                }
                case "login-phone":
                {
                    string phone = ProviderUtil.Param(p, "phone"), code = ProviderUtil.Param(p, "code");
                    JsonElement rsp = await client.Request("https://as.hypergryph.com/user/auth/v2/token_by_phone_code",
                        new JsonObject { ["phone"] = phone, ["code"] = code }, LoginHeaders(), ct: ct).ConfigureAwait(false);
                    string token = GetTokenFromStatus(rsp, ProviderData.T("k.login.failedStatus"));
                    return OkResult(credential: token);
                }
                case "login-password":
                {
                    string phone = ProviderUtil.Param(p, "phone"), password = ProviderUtil.Param(p, "password");
                    JsonElement rsp = await client.Request("https://as.hypergryph.com/user/auth/v1/token_by_phone_password",
                        new JsonObject { ["phone"] = phone, ["password"] = password }, LoginHeaders(), ct: ct).ConfigureAwait(false);
                    string token = GetTokenFromStatus(rsp, ProviderData.T("k.login.wrongPassword"));
                    return OkResult(credential: token);
                }
                case "login-qrcode-create":
                {
                    JsonElement rsp = await client.Request("https://as.hypergryph.com/general/v1/gen_scan/login",
                        new JsonObject { ["appCode"] = "4ca99fa6b56cc2ba" }, LoginHeaders(), ct: ct).ConfigureAwait(false);
                    JsonElement data = rsp.TryGetProperty("data", out var d) ? d : default;
                    string scanId = ProviderUtil.GetString(data, "scanId");
                    if (scanId.Length == 0) return FailResult(ProviderData.T("k.login.qrFailed"));
                    string url = ProviderUtil.GetString(data, "scanUrl");
                    if (url.Length == 0) url = $"hypergryph://scan_login?scanId={Uri.EscapeDataString(scanId)}";
                    return OkResult(scanId: scanId, url: url);
                }
                case "login-qrcode-poll":
                {
                    string scanId = ProviderUtil.Param(p, "scanId");
                    JsonElement rsp = await client.Request(
                        $"https://as.hypergryph.com/general/v1/scan_status?scanId={Uri.EscapeDataString(scanId)}",
                        headers: LoginHeaders(), method: "GET", ct: ct).ConfigureAwait(false);
                    int status = ProviderUtil.GetInt(rsp, "status");
                    if (!ScanStates.TryGetValue(status, out string? state)) return FailResult(ProviderData.T("k.login.qrPollFailed", status));
                    if (state != "confirmed") return OkResult(state: state);
                    JsonElement data = rsp.TryGetProperty("data", out var d) ? d : default;
                    string scanCode = ProviderUtil.GetString(data, "scanCode");
                    if (scanCode.Length == 0) return FailResult(ProviderData.T("k.login.qrNoAuthCode"));
                    JsonElement tok = await client.Request("https://as.hypergryph.com/user/auth/v1/token_by_scan_code",
                        new JsonObject { ["scanCode"] = scanCode }, LoginHeaders(), ct: ct).ConfigureAwait(false);
                    string token = GetTokenFromStatus(tok, ProviderData.T("k.login.qrExchangeFailed"));
                    return OkResult(state: "confirmed", credential: token);
                }

                case "h5-terminal":
                    return await WebTerminal(p, client, ct).ConfigureAwait(false);
                case "signin":
                    return await SignIn(p, client, ct).ConfigureAwait(false);
                default:
                    return FailResult(ProviderData.T("p.err.unknownAction", action.Length > 0 ? action : "-"));
            }
        }
        catch (SklandClient.SklandException ex)
        {
            return FailResult(ex.Message);
        }
    }

    private static async Task<JsonObject> WebTerminal(JsonObject p, SklandClient client, CancellationToken ct)
    {
        string token = ProviderUtil.Param(p, "credential", "token");
        if (token.Length == 0) return FailResult(ProviderData.T("p.err.noCredShort"));
        var (cred, _) = await client.Login(token, ct).ConfigureAwait(false);

        const string ua = "Mozilla/5.0 (Linux; Android 13; 23049RAD8C Build/TQ3A.230805.001; wv) "
            + "AppleWebKit/537.36 (KHTML, like Gecko) Version/4.0 Chrome/124.0.0.0 Mobile "
            + "Safari/537.36 skland/2.4.0";
        string script = WebTerminalScript.Replace("__CRED__", JsonSerializer.Serialize(cred), StringComparison.Ordinal);
        return new JsonObject
        {
            ["ok"] = true,
            ["webWindow"] = new JsonObject
            {
                ["title"] = ProviderData.T("menu.gamedata"),
                ["url"] = SklandMethods.H5Overview,
                ["ua"] = ua,
                ["script"] = script,
            },
        };
    }

    private const string WebTerminalScript = """
        (() => {
          const orig = document.createEvent.bind(document);
          document.createEvent = function (type) {
            if (String(type).toLowerCase() === 'touchevent') { return orig('Event'); }
            return orig(type);
          };
        })();
        (() => {
          const CRED = __CRED__;
          const body = (extra) => JSON.stringify(Object.assign({ code: 0 }, extra || {}));
          const jump = (raw) => {
            let url = String(raw || '');
            const wrap = 'skland://web?url=';
            if (url.startsWith(wrap)) { try { url = decodeURIComponent(url.slice(wrap.length)); } catch {} }
            if (!/^https?:\/\//.test(url)) { return; }
            if (url.startsWith(location.origin)) { location.assign(url); }
            else { window.open(url, '_blank'); }
          };
          const send = (id, text, tries) => {
            const f = window.skland && window.skland.callBack;
            if (f) { f(id, text); return; }
            if (tries > 0) { setTimeout(() => send(id, text, tries - 1), 50); }
          };
          const handle = (t, m, p, id) => {
            let obj = null;
            try { obj = typeof p === 'string' && p.charAt(0) === '{' ? JSON.parse(p) : null; } catch {}
            let extra = null;
            if (t === 'SKPage' && m === 'userInfo') { extra = { cred: CRED }; }
            // pageInfo 字段缺一个就是 NaN → React 静默丢弃样式 → 标签栏与标题栏叠死
            if (t === 'SKPage' && m === 'pageInfo') { extra = {
              screen_width: window.innerWidth, screen_height: window.innerHeight,
              has_navigation_bar: false, navigation_bar_height: 0,
              status_bar_height: 0, top: 0, left: 0, bottom: 0, right: 0 };
            }
            if (t === 'SKNavigation' && m === 'openURL' && obj && obj.url) { jump(obj.url); }
            if (t === 'SKNavigation' && m === 'dispatch' && typeof p === 'string') { jump(p); }
            if (t === 'SKPage' && m === 'pop') { try { history.length > 1 && history.back(); } catch {} }
            send(id, body(extra), 20);
          };
          for (const t of ["SKPage", "SKEnvironment", "SKNavigation", "SKModal", "SKMessage",
                           "SKHandle", "SKShare", "SKPermission", "SKNetwork", "SKGame"]) {
            window[t] = new Proxy({}, { get: (_o, m) => typeof m === 'symbol' ? undefined :
              (p, id) => handle(t, m, p, id) });
          }
        })();
        """;

    private static async Task<JsonObject> SignIn(JsonObject p, SklandClient client, CancellationToken ct)
    {
        string token = ProviderUtil.Param(p, "credential", "token");
        if (token.Length == 0) return FailResult(ProviderData.T("p.err.noCredShort"));
        client.SetToken(token);
        try
        {
            var (cred, secret) = await client.Login(token, ct).ConfigureAwait(false);
            var (query, roleId, serverId) = await client.BindingQuery(cred, secret, ct).ConfigureAwait(false);
            var gameRole = new Dictionary<string, string> { ["sk-game-role"] = $"3_{roleId}_{serverId}" };

            async Task<bool> AlreadySigned()
            {
                JsonElement att = await client.SignedGet("/web/v1/game/endfield/attendance", query, cred, secret, ct).ConfigureAwait(false);
                if (!att.TryGetProperty("calendar", out var calendar)) return false;
                int done = 0, available = 0;
                foreach (var x in calendar.EnumerateArray())
                {
                    if (x.ValueKind == JsonValueKind.Object && x.TryGetProperty("done", out var d)
                        && d.ValueKind == JsonValueKind.True) done++;
                    if (x.ValueKind == JsonValueKind.Object && x.TryGetProperty("available", out var a)
                        && a.ValueKind == JsonValueKind.True) available++;
                }
                return available == 0 && done > 0;
            }

            SklandClient.SklandException? last = null;
            async Task<JsonObject> PostAttendance(string body)
            {
                try
                {
                    await client.SignedPost("/web/v1/game/endfield/attendance", body, cred, secret, ct, gameRole).ConfigureAwait(false);
                    return OkResult();
                }
                catch (SklandClient.SklandException ex)
                {
                    last = ex;
                    return FailResult("");
                }
            }

            JsonObject result = await PostAttendance("").ConfigureAwait(false);
            if (result["ok"]?.GetValue<bool>() == true) return result;
            result = await PostAttendance("{}").ConfigureAwait(false);
            if (result["ok"]?.GetValue<bool>() == true) return result;
            try
            {
                if (await AlreadySigned().ConfigureAwait(false)) return OkResult();
            }
            catch (SklandClient.SklandException)
            {

            }
            throw last!;
        }
        catch (SklandClient.SklandException ex)
        {
            return FailResult(ex.Message);
        }
    }

    private static Dictionary<string, string> LoginHeaders() => new()
    {
        ["X-Requested-With"] = "com.hypergryph.arknights",
    };

    private static string GetTokenFromStatus(JsonElement rsp, string fallback)
    {
        int status = ProviderUtil.GetInt(rsp, "status");
        if (status != 0) throw new SklandClient.SklandException(fallback);
        JsonElement data = rsp.TryGetProperty("data", out var d) ? d : default;
        string token = ProviderUtil.GetString(data, "token");
        if (token.Length == 0) throw new SklandClient.SklandException(ProviderData.T("k.login.noToken"));
        return token;
    }
}
