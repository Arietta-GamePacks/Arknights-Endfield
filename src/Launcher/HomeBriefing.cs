using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Endfield.Plugin;

public static partial class LauncherMethods
{
    private const string KanbanPath = "/api/game/get_kanban";

    public static async Task<object> BriefingModel(JsonObject p, CancellationToken ct)
    {
        string credential = Param(p, "credential", "token");
        string server = Param(p, "server");
        var model = new JsonObject
        {
            ["title"] = ProviderData.T("briefing.title"),
            ["buttonIcon"] = "assets/dashboard/briefing_icon.png",
            ["role"] = "",
            ["uid"] = "",
            ["level"] = 0,
            ["items"] = new JsonArray(),
            ["hint"] = "",
        };
        if (credential.Length == 0)
        {

            model["hint"] = ProviderData.T("provider.panel.loginRequired");
            return model;
        }

        ProviderData.Channel channel = ProviderData.ResolveChannel(server);
        string host = new Uri(channel.Url).GetLeftPart(UriPartial.Authority);
        string language = ProviderData.ResolveNoticeLanguage(channel, ProviderData.Language);
        string url = $"{host}{KanbanPath}?game_appcode={Uri.EscapeDataString(channel.AppCode)}"
                     + $"&token={Uri.EscapeDataString(credential)}&language={Uri.EscapeDataString(language)}";
        JsonElement root = await HttpJsonClient.Json(url, null, ct).ConfigureAwait(false);

        string bizCode = root.TryGetProperty("biz_code", out JsonElement bizEl) ? (bizEl.GetString() ?? "") : "";
        if (bizCode != "beyond_kanban"
            || !root.TryGetProperty("beyond_kanban", out JsonElement kanban)
            || kanban.ValueKind != JsonValueKind.Object)
        {

            model["hint"] = ProviderData.T("briefing.noCharacter");
            return model;
        }

        model["role"] = Str(kanban, "nickname");
        model["uid"] = Str(kanban, "uid");
        int level = Int(Str(kanban, "level", "cur"));
        model["level"] = level;

        var items = new JsonArray
        {
            new JsonObject
            {
                ["icon"] = "assets/dashboard/sanity.png",
                ["title"] = ProviderData.T("briefing.sanity"),
                ["value"] = $"{Str(kanban, "ap", "current")}/{Str(kanban, "ap", "max")}",
                ["status"] = SanityStatus(kanban),
            },
            new JsonObject
            {
                ["icon"] = "assets/dashboard/daily_activity.png",
                ["title"] = ProviderData.T("briefing.dailyActivity"),
                ["value"] = $"{Str(kanban, "daily_task_info", "activity")}/{Str(kanban, "daily_task_info", "complete_count")}",
            },
            new JsonObject
            {
                ["icon"] = "assets/dashboard/weekly_affairs.png",
                ["title"] = ProviderData.T("briefing.weeklyAffairs"),
                ["value"] = $"{Str(kanban, "weekly_task_info", "cur")}/{Str(kanban, "weekly_task_info", "max")}",
            },
            new JsonObject
            {
                ["icon"] = "assets/dashboard/battle_pass_level.png",
                ["title"] = ProviderData.T("briefing.battlePass"),
                ["value"] = $"{Str(kanban, "bp_level", "cur")}/{Str(kanban, "bp_level", "max_level")}",
            },
            new JsonObject
            {
                ["icon"] = "assets/dashboard/permission_level.png",
                ["title"] = ProviderData.T("briefing.permission"),
                ["value"] = $"{Str(kanban, "level", "cur")}/{Str(kanban, "level", "max_level")}",
            },
        };
        model["items"] = items;
        return model;
    }

    private static string SanityStatus(JsonElement kanban)
    {
        if (!kanban.TryGetProperty("ap", out JsonElement ap) || ap.ValueKind != JsonValueKind.Object)
        {
            return "";
        }
        string tsText = Str(ap, "complete_recovery_time");
        if (!long.TryParse(tsText, NumberStyles.Integer, CultureInfo.InvariantCulture, out long ts) || ts <= 0)
        {
            return "";
        }
        long left = ts - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (left <= 0)
        {
            return ProviderData.T("briefing.full");
        }
        return string.Format(CultureInfo.InvariantCulture, ProviderData.T("briefing.fullIn"), FormatDuration(left));
    }

    private static string FormatDuration(long seconds)
    {
        var span = TimeSpan.FromSeconds(seconds);
        return span.TotalHours >= 1
            ? $"{(int)span.TotalHours}h{span.Minutes:00}m"
            : $"{span.Minutes}m{span.Seconds:00}s";
    }

    private static string Str(JsonElement root, params string[] path)
    {
        JsonElement cur = root;
        foreach (string key in path)
        {
            if (cur.ValueKind != JsonValueKind.Object || !cur.TryGetProperty(key, out cur))
            {
                return "";
            }
        }
        return cur.ValueKind switch
        {
            JsonValueKind.String => cur.GetString() ?? "",
            JsonValueKind.Number => cur.GetRawText(),
            _ => "",
        };
    }

    private static int Int(string text)
        => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : 0;
}
