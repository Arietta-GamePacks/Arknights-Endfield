using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Endfield.Plugin;

internal static class CSharpProvider
{
    private const string PackId = "arknights-endfield";
    private const string PackVersion = "1.0.2";

    private static readonly HashSet<string> OwnedMethods = new(StringComparer.Ordinal)
    {
        "ping",
        "notice",
        "briefing-model",
        "background",
        "accounts",
        "account-save",
        "account-switch",
        "gacha-url",
        "community-action",
        "skland-overview",
        "community-model",
        "crisis-data",
        "monument-model",
        "echoes-model",
        "fetch",
        "update",
        "gacha-stats",
        "gacha-model",
        "gacha-export",
        "gacha-import",

        "update-run",
        "predownload-run",
        "repair-run",

        "repair",
    };

    internal static IReadOnlySet<string> HandledMethods => OwnedMethods;

    internal static async Task<string> InvokeAsync(string method, string paramsJson, CancellationToken ct)
    {
        try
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

            p["pack_id"] = PackId;

            object? result = method switch
            {
                "ping" => Ping(p),
                "notice" => await LauncherMethods.Notice(p, ct).ConfigureAwait(false),
                "briefing-model" => await LauncherMethods.BriefingModel(p, ct).ConfigureAwait(false),
                "background" => await LauncherMethods.Background(p, ct).ConfigureAwait(false),
                "accounts" => await LauncherMethods.Accounts(p, ct).ConfigureAwait(false),
                "account-save" => await LauncherMethods.SaveAccount(p, ct).ConfigureAwait(false),
                "account-switch" => await LauncherMethods.SwitchAccount(p, ct).ConfigureAwait(false),
                "gacha-url" => await LauncherMethods.GachaUrl(p, ct).ConfigureAwait(false),
                "community-action" => await SklandActions.CommunityAction(p, ct).ConfigureAwait(false),
                "skland-overview" => await SklandMethods.SklandOverview(p, ct).ConfigureAwait(false),
                "community-model" => await SklandMethods.CommunityModel(p, ct).ConfigureAwait(false),
                "crisis-data" => await SklandMethods.CrisisData(p, ct).ConfigureAwait(false),
                "monument-model" => await SklandMethods.MonumentModel(p, ct).ConfigureAwait(false),
                "echoes-model" => await SklandMethods.EchoesModel(p, ct).ConfigureAwait(false),
                "fetch" => await GachaMethods.Fetch(p, ct).ConfigureAwait(false),
                "update" => await UpdateMethods.Update(p, ct).ConfigureAwait(false),
                "repair" => await UpdateMethods.Repair(p, ct).ConfigureAwait(false),
                "gacha-stats" => await GachaMethods.GachaStats(p, ct).ConfigureAwait(false),
                "gacha-model" => await GachaMethods.GachaModel(p, ct).ConfigureAwait(false),
                "gacha-export" => await GachaMethods.GachaExport(p, ct).ConfigureAwait(false),
                "gacha-import" => await GachaMethods.GachaImport(p, ct).ConfigureAwait(false),
                _ => null,
            };
            if (result is null)
            {
                return Error("not_implemented", ProviderData.T("provider.error.notImplemented", method));
            }
            return Success(result);
        }
        catch (ProviderFailure ex)
        {

            return Error(ex.Category, ex.UserMessage, toast: ex.Category == ProviderFailure.Credential);
        }
        catch (Exception ex)
        {

            return Error("internal_error", $"{ex.GetType().Name}: {ex.Message}", toast: false);
        }
    }

    private static object Ping(JsonObject p)
    {
        string[] capabilities =
        [
            "accounts", "account-save", "account-switch", "fetch", "notice", "briefing-model", "background", "update", "repair", "gacha-stats",
            "gacha-url", "gacha-model", "gacha-export", "gacha-import",
            "skland-overview", "community-model", "community-action", "crisis-data",
            "monument-model", "echoes-model",
        ];
        return new { pack = PackId, protocol = 1, version = PackVersion, capabilities };
    }

    private static string Success(object result)
    {
        var node = JsonSerializer.SerializeToNode(result) ?? new JsonObject();
        var envelope = new JsonObject { ["ok"] = true, ["result"] = node };

        if (node is JsonObject obj && obj["toast"] is JsonObject toast)
        {
            envelope["toast"] = toast.DeepClone();
            obj.Remove("toast");
        }
        return envelope.ToJsonString();
    }

    internal static string Error(string code, string message, bool toast = false)
    {
        var envelope = new JsonObject
        {
            ["ok"] = false,
            ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
        };
        if (toast)
        {
            envelope["toast"] = new JsonObject
            {
                ["message"] = message,
                ["severity"] = "error",
            };
        }
        return envelope.ToJsonString();
    }
}
