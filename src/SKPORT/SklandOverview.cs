using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Endfield.Plugin;

public static partial class SklandMethods
{
    private static readonly TimeSpan CnOffset = TimeSpan.FromHours(8);
    private const string CardDetailPath = "/web/v1/game/endfield/card/detail";
    private const string AttendancePath = "/web/v1/game/endfield/attendance";
    private const string WarEchoesPath = "/api/v1/game/endfield/card/war-echoes";
    private const string CrisisContractPath = "/api/v1/game/endfield/card/crisis-contract";

    internal const string H5Overview = "https://game.skland.com/endfield/game-data?header=0";
    private const string H5Home = "https://www.skland.com/";
    private const string H5Sign = "https://game.skland.com/endfield/sign-in?header=0";
    private const string H5Monument = "https://game.skland.com/endfield/game-data/umbral-monument?header=0";
    private const string H5Echoes = "https://game.skland.com/endfield/game-data/war-echoes?header=0";
    private const string H5Crisis = "https://game.skland.com/endfield/game-data/crisis-contract?header=0";

    [GeneratedRegex(@"<@ba\.(key|info)>([\s\S]*?)</>")]
    private static partial Regex FeatureRunsRegex();

    private static JsonElement SkProp(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) ? v : default;

    private static bool IsObject(JsonElement el) => el.ValueKind == JsonValueKind.Object;

    private static bool HasObject(JsonElement el) => IsObject(el) && el.EnumerateObject().Any();

    private static IEnumerable<JsonElement> AsArray(JsonElement el)
        => el.ValueKind == JsonValueKind.Array ? el.EnumerateArray() : Enumerable.Empty<JsonElement>();

    private static JsonNode? Node(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.Undefined or JsonValueKind.Null => null,
        JsonValueKind.Object or JsonValueKind.Array => JsonNode.Parse(el.GetRawText()),
        _ => JsonValue.Create(el),
    };

    private static bool Bool(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.Number => v.TryGetInt32(out int n) && n != 0,
        JsonValueKind.String => !string.IsNullOrEmpty(v.GetString()),
        _ => false,
    };

    private static string Scalar(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString() ?? "",
        JsonValueKind.Number => v.GetRawText(),
        _ => "",
    };

    private static int Num(JsonElement v, int fallback = 0)
    {
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n)) return n;
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString()?.Trim(), out n)) return n;
        return fallback;
    }

    private static long LongOf(JsonElement v)
    {
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n)) return n;
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString()?.Trim(), out n)) return n;
        return 0;
    }

    private static string LocalTime(JsonElement v, string format)
    {
        long n = LongOf(v);
        if (n <= 0) return "";
        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(n).ToOffset(CnOffset)
                .ToString(format, CultureInfo.InvariantCulture);
        }
        catch { return ""; }
    }

    private static string Ts(JsonElement v) => LocalTime(v, "yyyy-MM-dd HH:mm");

    private static string EchoDateRange(JsonElement v)
    {
        string s = Ts(v);
        return s.Length > 0 ? s : "—";
    }
    private static string DateOf(JsonElement v) => LocalTime(v, "yyyy/MM/dd");
    private static string MonthDay(JsonElement v) => LocalTime(v, "MM-dd");
    private static string MinuteStamp(JsonElement v) => LocalTime(v, "yyyy-MM-dd HH:mm");

    private static string Mmss(JsonElement v)
    {
        long n = LongOf(v);
        if (n <= 0) return "";
        long h = n / 3600, rem = n % 3600, m = rem / 60, s = rem % 60;
        return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m:00}:{s:00}";
    }

    private static string Relative(JsonElement v)
    {
        long n = LongOf(v);
        if (n <= 0) return "";
        long hours = Math.Max(1, (DateTimeOffset.UtcNow.ToUnixTimeSeconds() - n) / 3600);
        return hours < 48 ? ProviderData.T("skland.crisis.hoursAgo", hours)
                          : ProviderData.T("skland.crisis.daysAgo", hours / 24);
    }

    private static JsonObject Chip(string label, object value, string icon, bool full = false)
        => new() { ["label"] = label, ["value"] = value.ToString(), ["icon"] = icon, ["tone"] = full ? "good" : "" };

    private static JsonObject Row(string label, object value, string tone = "", string icon = "")
    {
        var row = new JsonObject { ["label"] = label, ["value"] = value.ToString(), ["tone"] = tone };
        if (icon.Length > 0) row["icon"] = icon;
        return row;
    }

    private static JsonObject Card(string label, object value, string hint = "", string tone = "")
        => new() { ["label"] = label, ["value"] = value.ToString(), ["hint"] = hint, ["tone"] = tone };

    private static JsonArray FeatureRuns(string text)
    {
        var runs = new JsonArray();
        int pos = 0;
        foreach (Match m in FeatureRunsRegex().Matches(text ?? ""))
        {
            if (m.Index > pos)
            {
                runs.Add(new JsonObject { ["tone"] = "plain", ["text"] = text[pos..m.Index] });
            }
            runs.Add(new JsonObject { ["tone"] = m.Groups[1].Value, ["text"] = m.Groups[2].Value });
            pos = m.Index + m.Length;
        }
        if (pos < (text?.Length ?? 0))
        {
            runs.Add(new JsonObject { ["tone"] = "plain", ["text"] = text![pos..] });
        }
        return runs;
    }

    private static JsonObject ModuleSign(JsonElement att)
    {
        JsonElement calendarEl = SkProp(att, "calendar");
        JsonElement firstEl = SkProp(att, "first");
        JsonElement resource = SkProp(att, "resourceInfoMap");

        JsonElement AwardInfo(JsonElement awardId)
        {
            string aid = Scalar(awardId);
            var candidates = new List<string> { aid };
            int cut = aid.LastIndexOf('_');
            if (cut >= 0)
            {
                candidates.Add(aid[(cut + 1)..]);
                int prev = aid.LastIndexOf('_', cut - 1);
                if (prev >= 0) candidates.Add(aid[(prev + 1)..]);
            }
            foreach (string key in candidates)
            {
                JsonElement info = SkProp(resource, key);
                if (HasObject(info)) return info;
            }
            return default;
        }

        string AwardName(JsonElement awardId)
        {
            JsonElement info = AwardInfo(awardId);
            string name = ProviderUtil.GetString(info, "name");
            if (name.Length == 0) name = ProviderUtil.GetString(info, "itemName");
            if (name.Length > 0) return name;
            string aid = Scalar(awardId);
            if (aid.Length == 0) return ProviderData.T("skland.sign.awardFallback");
            int cut = aid.LastIndexOf('_');
            return cut >= 0 ? aid[(cut + 1)..] : aid;
        }

        var days = new JsonArray();
        int index = 1;
        foreach (JsonElement item in AsArray(calendarEl))
        {
            JsonElement info = AwardInfo(SkProp(item, "awardId"));
            days.Add(new JsonObject
            {
                ["day"] = index++,
                ["award"] = AwardName(SkProp(item, "awardId")),
                ["icon"] = ProviderUtil.GetString(info, "icon"),
                ["done"] = Bool(SkProp(item, "done")),
                ["available"] = Bool(SkProp(item, "available")),
            });
        }

        int done = AsArray(calendarEl).Count(x => Bool(SkProp(x, "done")));
        int available = AsArray(calendarEl).Count(x => Bool(SkProp(x, "available")));
        bool signedToday = available == 0 && done > 0;

        var extraItems = new JsonArray();
        foreach (JsonElement item in AsArray(firstEl))
        {
            JsonElement awardId = SkProp(item, "awardId");
            extraItems.Add(new JsonObject
            {
                ["name"] = AwardName(awardId),
                ["icon"] = ProviderUtil.GetString(AwardInfo(awardId), "icon"),
                ["done"] = Bool(SkProp(item, "done")),
                ["available"] = Bool(SkProp(item, "available")),
            });
        }

        return new JsonObject
        {
            ["title"] = ProviderData.T("skland.sign.title"),
            ["icon"] = "sign",
            ["calendar"] = days,
            ["header"] = new JsonObject
            {
                ["status"] = new JsonObject
                {
                    ["text"] = ProviderData.T(signedToday ? "skland.sign.already" : "skland.sign.notSigned"),
                    ["tone"] = signedToday ? "" : "good",
                },
                ["progress"] = ProviderData.T("skland.sign.progress", done, AsArray(calendarEl).Count()),
                ["extra"] = new JsonObject
                {
                    ["label"] = ProviderData.T("skland.sign.extra"),
                    ["items"] = extraItems,
                },
                ["toggles"] = new JsonArray { new JsonObject { ["id"] = "auto", ["label"] = ProviderData.T("skland.sign.auto") } },
                ["actions"] = new JsonArray { new JsonObject { ["id"] = "signin", ["label"] = ProviderData.T("skland.sign.now"), ["disabled"] = signedToday } },
            },
        };
    }

    private static JsonObject CrisisRecord(JsonElement r, string dateMode)
    {
        bool pass = Bool(SkProp(r, "isPass"));
        int wave = Math.Clamp(Num(SkProp(r, "passWave")), 0, 3);
            var pips = new JsonArray();
            for (int k = 1; k <= 3; k++)
            {
                pips.Add(k <= wave ? $"assets/crisis/pip-{k}.png" : $"assets/crisis/pipf-{k}.png");
            }
        var chars = new JsonArray();
        foreach (JsonElement ch in AsArray(SkProp(r, "chars")))
        {
            int p = Num(SkProp(ch, "potentialLevel"));
            chars.Add(new JsonObject
            {
                ["avatar"] = ProviderUtil.GetString(ch, "avatarUrl"),
                ["level"] = Num(SkProp(ch, "level")),
                ["mark"] = p > 0 ? $"assets/crisis/potential_{p}.png" : "",
            });
        }
        return new JsonObject
        {
            ["state"] = new JsonObject
            {
                ["text"] = ProviderData.T(pass ? "skland.crisis.success" : "skland.crisis.fail"),
                ["tone"] = pass ? "good" : "bad",
            },
            ["subImage"] = "assets/crisis/sublogo.png",
            ["background"] = $"assets/crisis/bg-{(pass ? "success" : "fail")}.png",
            ["calendarIcon"] = "assets/crisis/calendar.png",
            ["date"] = dateMode == "minute" ? MinuteStamp(SkProp(r, "ts")) : Relative(SkProp(r, "ts")),
            ["count"] = new JsonObject
            {
                ["value"] = Num(SkProp(r, "indicatorCount")).ToString(),
                ["arrow"] = "assets/crisis/arrow.svg",
                ["pips"] = pips,
            },
            ["total"] = new JsonObject
            {
                ["label"] = ProviderData.T("skland.crisis.indicatorTotal"),
                ["icon"] = "assets/crisis/indicator.svg",
                ["badge"] = Bool(SkProp(r, "isBest")) ? ProviderData.T("skland.crisis.newRecord") : "",
            },
            ["duration"] = new JsonObject
            {
                ["value"] = Mmss(SkProp(r, "passTs")),
                ["label"] = ProviderData.T("skland.crisis.actionTime"),
                ["icon"] = "assets/crisis/clock.png",
            },
            ["chars"] = chars,
        };
    }

    private static JsonObject ModuleCrisis(JsonElement detail, JsonElement crisisData)
    {
        JsonElement fallback = default;
        foreach (JsonElement item in AsArray(SkProp(detail, "crisisContract"))) { fallback = item; break; }
        JsonElement crisisCc = SkProp(crisisData, "crisisContract");
        JsonElement status = SkProp(crisisCc, "status");
        JsonElement c = HasObject(status) ? status : fallback;
        if (!HasObject(c))
        {
            return new JsonObject { ["placeholder"] = ProviderData.T("skland.crisis.noSnapshot") };
        }

        JsonElement achv = SkProp(c, "achieve");
        JsonElement ach = SkProp(achv, "achievementData");
        JsonElement weekly = SkProp(c, "weeklyMission");
        JsonElement indicator = SkProp(c, "indicatorMission");
        JsonElement stage = SkProp(c, "stageMission");

        string nameFull = ProviderUtil.GetString(c, "name");
        if (nameFull.Length == 0) nameFull = ProviderData.T("skland.crisis.current");
        int space = nameFull.IndexOf(' ');
        string nameShort = space >= 0 ? nameFull[(space + 1)..] : nameFull;

        string platedIcon = Bool(SkProp(achv, "isPlated")) ? ProviderUtil.GetString(ach, "platedIcon") : "";
        string overlayIcon = platedIcon.Length > 0 ? platedIcon : ProviderUtil.GetString(ach, "initIcon");

        int weeklyTotal = Num(SkProp(weekly, "total")), weeklyCount = Num(SkProp(weekly, "count"));
        int indicatorTotal = Num(SkProp(indicator, "total")), indicatorCount = Num(SkProp(indicator, "count"));
        int stageTotal = Num(SkProp(stage, "total")), stageCount = Num(SkProp(stage, "count"));

        var block = new JsonObject
        {
            ["title"] = nameShort,
            ["image"] = ProviderUtil.GetString(c, "kvImage").Length > 0 ? ProviderUtil.GetString(c, "kvImage") : ProviderUtil.GetString(c, "headerImage"),
            ["imageOverlay"] = new JsonObject
            {
                ["label"] = ProviderData.T("skland.crisis.highest"),
                ["icon"] = overlayIcon,
                ["value"] = Num(SkProp(c, "highest")).ToString(),
                ["valueIcon"] = "assets/crisis/highest.svg",
            },
            ["cards"] = new JsonArray
            {
                Chip(ProviderData.T("skland.crisis.challenges"), Num(SkProp(c, "challengeCount")), "assets/crisis/chip-challenge.png"),
                Chip(ProviderData.T("skland.crisis.weekly"), $"{weeklyCount} / {weeklyTotal}", "assets/crisis/chip-weekly.png",
                    weeklyTotal > 0 && weeklyCount >= weeklyTotal),
                Chip(ProviderData.T("skland.crisis.indicator"), $"{indicatorCount} / {indicatorTotal}", "assets/crisis/chip-indicator.png",
                    indicatorTotal > 0 && indicatorCount >= indicatorTotal),
                Chip(ProviderData.T("skland.crisis.stageTask"), $"{stageCount} / {stageTotal}", "assets/crisis/chip-stage.png",
                    stageTotal > 0 && stageCount >= stageTotal),
            },
        };

        JsonElement hist = HasObject(SkProp(crisisCc, "history")) ? SkProp(crisisCc, "history") : SkProp(c, "history");
        JsonElement best = SkProp(hist, "bestRecord");
        var records = new JsonObject
        {
            ["bestLabel"] = "// " + ProviderData.T("skland.crisis.bestSec"),
            ["historyLabel"] = "// " + ProviderData.T("skland.crisis.historySec"),
            ["empty"] = ProviderData.T("skland.crisis.noHistory"),
        };
        if (HasObject(best)) records["best"] = CrisisRecord(best, "minute");
        var recs = new JsonArray();
        foreach (JsonElement r in AsArray(SkProp(hist, "records")))
        {
            if (HasObject(r)) recs.Add(CrisisRecord(r, "rel"));
        }
        if (recs.Count > 0) records["items"] = recs;

        return new JsonObject
        {
            ["title"] = ProviderData.T("skland.crisis.title"),
            ["period"] = $"{DateOf(SkProp(c, "startAtTs"))} - {DateOf(SkProp(c, "gameplayEndAtTs"))}",
            ["blocks"] = new JsonArray { block },
            ["records"] = records,
        };
    }

    private static string CrisisSnapshotName(string roleId)
        => string.IsNullOrEmpty(roleId) ? "" : "crisis/" + roleId + ".json";

    private static JsonElement CrisisSnapshotRead(string packId, string roleId)
    {
        string name = CrisisSnapshotName(roleId);
        if (name.Length == 0) return default;
        try
        {
            string? text = Arietta.Features.GamePacks.PackDataStore.GetText(packId, name);
            if (string.IsNullOrEmpty(text)) return default;
            using var doc = JsonDocument.Parse(text);
            JsonElement snap = doc.RootElement.Clone();
            return HasObject(SkProp(SkProp(snap, "crisisContract"), "status")) ? snap : default;
        }
        catch { return default; }
    }

    private static void CrisisSnapshotWrite(string packId, string roleId, JsonElement crisis)
    {
        string name = CrisisSnapshotName(roleId);
        if (name.Length == 0 || !HasObject(SkProp(SkProp(crisis, "crisisContract"), "status"))) return;
        try
        {
            var payload = new JsonObject
            {
                ["takenAt"] = DateTimeOffset.Now.ToOffset(CnOffset).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                ["crisisContract"] = Node(SkProp(crisis, "crisisContract")),
            };
            Arietta.Features.GamePacks.PackDataStore.SetText(packId, name, payload.ToJsonString());
        }
        catch { }
    }

    private static JsonObject ModuleMonument(JsonElement detail)
    {
        var blocks = new JsonArray();
        int normalDone = 0, hardDone = 0, total = 0;
        JsonElement groups = SkProp(SkProp(detail, "indieHard"), "indieHardGroups");
        foreach (JsonElement g in AsArray(groups))
        {
            var rows = new JsonArray();
            foreach (JsonElement dg in AsArray(SkProp(g, "dungeonGroups")))
            {
                JsonElement normal = SkProp(dg, "normalDungeon"), hard = SkProp(dg, "hardDungeon");
                total++;
                bool npass = Bool(SkProp(normal, "isPass")), hpass = Bool(SkProp(hard, "isPass"));
                if (npass) normalDone++;
                if (hpass) hardDone++;
                string stageName = ProviderUtil.GetString(normal, "name");
                if (stageName.Length == 0) stageName = ProviderUtil.GetString(hard, "name");
                if (stageName.Length == 0) stageName = ProviderData.T("common.stage");
                string normalMark = ProviderData.T("common.normal") + (npass ? " ✓" : " ✗");
                string hardMark = ProviderData.T("skland.monument.hard") + (hpass ? " ✓" : " ✗");
                rows.Add(Row(stageName, normalMark + " · " + hardMark,
                    npass && hpass ? "good" : (npass ? "" : "muted")));
            }
            string title = ProviderUtil.GetString(g, "name");
            if (title.Length == 0) title = ProviderData.T("skland.monument.series");
            if (rows.Count == 0)
            {
                rows.Add(Row(ProviderData.T("common.none"), ProviderData.T("skland.monument.seriesNoData")));
            }
            blocks.Add(new JsonObject { ["title"] = title, ["rows"] = rows });
        }
        var cards = new JsonArray
        {
            Card(ProviderData.T("skland.monument.series"), AsArray(groups).Count()),
            Card(ProviderData.T("common.stage"), total),
            Card(ProviderData.T("skland.monument.normalDone"), $"{normalDone} / {total}", "", normalDone > 0 ? "good" : ""),
            Card(ProviderData.T("skland.monument.hardDone"), $"{hardDone} / {total}", "", hardDone > 0 ? "good" : "muted"),
        };
        if (!AsArray(groups).Any())
        {
            blocks.Add(new JsonObject
            {
                ["title"] = ProviderData.T("skland.monument.title"),
                ["rows"] = new JsonArray { Row(ProviderData.T("skland.crisis.status"), ProviderData.T("skland.monument.noGroups")) },
            });
        }
        return new JsonObject
        {
            ["title"] = ProviderData.T("skland.monument.title"),
            ["icon"] = "data",
            ["h5"] = H5Monument,
            ["cards"] = cards,
            ["blocks"] = blocks,
            ["note"] = ProviderData.T("skland.monument.note"),
        };
    }

    private static JsonObject ModuleEchoes(JsonElement detail, JsonElement war)
    {
        JsonElement seasons = SkProp(war, "seasons");
        if (seasons.ValueKind != JsonValueKind.Array) seasons = SkProp(SkProp(detail, "warEchoes"), "seasons");
        JsonElement achieves = SkProp(war, "achieves");
        JsonElement activity = SkProp(war, "activity");
        JsonElement best = SkProp(war, "bestRecord");
        if (best.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            best = SkProp(SkProp(detail, "warEchoes"), "bestRecord");
        }

        int totalStars = AsArray(seasons).Sum(s => Num(SkProp(s, "stars")));
        var cards = new JsonArray
        {
            Card(ProviderData.T("skland.echoes.season"), AsArray(seasons).Count()),
            Card(ProviderData.T("skland.echoes.totalStars"), totalStars),
            Card(ProviderData.T("skland.echoes.seasonStars"), AsArray(seasons).Any() ? Num(SkProp(AsArray(seasons).First(), "stars")) : 0),
            Card(ProviderData.T("skland.echoes.achievements"), AsArray(achieves).Count()),
        };
        if (IsObject(best))
        {
            string label = ProviderUtil.GetString(best, "name");
            if (label.Length == 0) label = ProviderUtil.GetString(best, "score");
            if (label.Length == 0) label = "—";
            cards.Add(Card(ProviderData.T("skland.echoes.best"), label));
        }
        else if (best.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
        {
            cards.Add(Card(ProviderData.T("skland.echoes.best"), best.GetRawText()));
        }

        var blocks = new JsonArray();
        foreach (JsonElement s in AsArray(seasons))
        {
            var rows = new JsonArray
            {
                Row(ProviderData.T("skland.echoes.period"), $"{EchoDateRange(SkProp(s, "startTs"))} ~ {EchoDateRange(SkProp(s, "endTs"))}"),
                Row(ProviderData.T("skland.echoes.seasonStarCount"), Num(SkProp(s, "stars"))),
                Row(ProviderData.T("skland.echoes.allBonus"), Bool(SkProp(s, "allPlusTasks")) ? ProviderData.T("common.yes") : ProviderData.T("common.no")),
            };
            foreach (JsonElement w in AsArray(SkProp(s, "weeks")))
            {
                JsonElement dungeonsEl = SkProp(w, "dungeonGroups");
                int plus = AsArray(dungeonsEl).Count(d => Bool(SkProp(d, "plusTask")));
                int dungeonCount = AsArray(dungeonsEl).Count();
                string weekName = ProviderUtil.GetString(w, "name");
                if (weekName.Length == 0) weekName = ProviderData.T("skland.echoes.rotation");
                rows.Add(Row(weekName, $"★ {Num(SkProp(w, "stars"))} · {ProviderData.T("skland.echoes.bonus", plus, dungeonCount)}",
                    Num(SkProp(w, "stars")) > 0 ? "good" : ""));
                int shown = 0;
                foreach (JsonElement d in AsArray(dungeonsEl))
                {
                    if (shown++ >= 8) break;
                    string dungeonName = ProviderUtil.GetString(d, "name");
                    if (dungeonName.Length == 0) dungeonName = ProviderData.T("common.stage");
                    string value = $"★ {Num(SkProp(d, "star"))}" + (Bool(SkProp(d, "plusTask")) ? " · " + ProviderData.T("skland.echoes.bonusOk") : "");
                    rows.Add(Row("　" + dungeonName, value));
                }
            }
            string seasonName = ProviderUtil.GetString(s, "name");
            if (seasonName.Length == 0) seasonName = ProviderData.T("skland.echoes.season");
            blocks.Add(new JsonObject { ["title"] = seasonName, ["rows"] = rows });
        }
        if (HasObject(activity))
        {
            var rows = new JsonArray();
            foreach (JsonProperty item in activity.EnumerateObject())
            {
                if (item.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) continue;
                string text = item.Value.ToString();
                if (text.Length > 120) text = text[..120];
                rows.Add(Row(item.Name, text));
            }
            if (rows.Count == 0)
            {
                rows.Add(Row(ProviderData.T("skland.crisis.status"), ProviderData.T("skland.echoes.activityObj")));
            }
            blocks.Add(new JsonObject { ["title"] = ProviderData.T("skland.echoes.activity"), ["rows"] = rows });
        }
        if (AsArray(achieves).Any())
        {
            var rows = new JsonArray();
            int shown = 0;
            foreach (JsonElement a in AsArray(achieves))
            {
                if (shown++ >= 20) break;
                string label = ProviderUtil.GetString(a, "name");
                if (label.Length == 0) label = ProviderUtil.GetString(a, "id");
                if (label.Length == 0) label = ProviderData.T("skland.echoes.achievements");
                string value = ProviderUtil.GetString(a, "desc");
                if (value.Length == 0) value = ProviderUtil.GetString(a, "value");
                if (value.Length == 0) value = ProviderData.T("skland.echoes.achieved");
                rows.Add(Row(label, value));
            }
            blocks.Add(new JsonObject { ["title"] = ProviderData.T("skland.echoes.achievements"), ["rows"] = rows });
        }
        if (blocks.Count == 0)
        {
            blocks.Add(new JsonObject
            {
                ["title"] = ProviderData.T("skland.echoes.title"),
                ["rows"] = new JsonArray { Row(ProviderData.T("skland.crisis.status"), ProviderData.T("skland.echoes.noSeasons")) },
            });
        }
        return new JsonObject
        {
            ["title"] = ProviderData.T("skland.echoes.title"),
            ["icon"] = "data",
            ["h5"] = H5Echoes,
            ["cards"] = cards,
            ["blocks"] = blocks,
            ["note"] = ProviderData.T("skland.echoes.note"),
        };
    }

    private static async Task<JsonObject> Overview(string token, IReadOnlyCollection<string>? modules,
        string packId, CancellationToken ct)
    {
        bool all = modules is null;
        var want = new HashSet<string>(modules ?? Array.Empty<string>(), StringComparer.Ordinal);
        var client = new SklandClient(HttpJsonClient.Http, token);
        var (cred, secret) = await client.Login(token, ct).ConfigureAwait(false);
        var (query, roleId, _) = await client.BindingQuery(cred, secret, ct).ConfigureAwait(false);

        Task<JsonElement> cardTask = client.SignedGet(CardDetailPath, query, cred, secret, ct);
        Task<JsonElement> attTask = client.SignedGet(AttendancePath, query, cred, secret, ct);
        Task<JsonElement>? warTask = (all || want.Contains("echoes"))
            ? client.SignedGet(WarEchoesPath, query, cred, secret, ct) : null;
        Task<JsonElement> rawCrisisTask = (all || want.Contains("crisis"))
            ? client.SignedGet(CrisisContractPath, query, cred, secret, ct) : Task.FromResult(default(JsonElement));

        Task<JsonElement> crisisTask = rawCrisisTask.ContinueWith(
            t => t.Status == TaskStatus.RanToCompletion ? t.Result : default, TaskScheduler.Default);

        await Task.WhenAll(cardTask, attTask, warTask ?? Task.FromResult(default(JsonElement)), crisisTask)
            .ConfigureAwait(false);

        JsonElement card = cardTask.Result;
        JsonElement att = attTask.Result;
        JsonElement war = warTask?.Result ?? default;
        JsonElement crisis = crisisTask.Result;
        JsonElement detail = SkProp(card, "detail");
        JsonElement accountBase = SkProp(detail, "base");

        var account = new JsonObject
        {
            ["name"] = ProviderUtil.GetString(accountBase, "name").Length > 0 ? ProviderUtil.GetString(accountBase, "name") : ProviderData.T("skland.account.fallbackName"),
            ["uid"] = roleId,
            ["level"] = Num(SkProp(accountBase, "level")),
            ["worldLevel"] = Num(SkProp(accountBase, "worldLevel")),
            ["roleId"] = roleId,
            ["serverName"] = ProviderUtil.GetString(accountBase, "serverName"),
            ["charNum"] = Num(SkProp(accountBase, "charNum")),
            ["weaponNum"] = Num(SkProp(accountBase, "weaponNum")),
            ["docNum"] = Num(SkProp(accountBase, "docNum")),
            ["avatar"] = ProviderUtil.GetString(accountBase, "avatarUrl"),
            ["createTime"] = Ts(SkProp(accountBase, "createTime")),
            ["lastLogin"] = Ts(SkProp(accountBase, "lastLoginTime")),
            ["saveTime"] = Ts(SkProp(accountBase, "saveTime")),
            ["currentTs"] = Ts(SkProp(card, "currentTs")),
        };

        var built = new JsonObject();
        if (all || want.Contains("sign")) built["sign"] = ModuleSign(att);
        if (all || want.Contains("crisis"))
        {
            if (HasObject(SkProp(SkProp(crisis, "crisisContract"), "status")))
            {
                CrisisSnapshotWrite(packId, roleId, crisis);
                built["crisis"] = ModuleCrisis(detail, crisis);
            }
            else
            {
                JsonElement snap = CrisisSnapshotRead(packId, roleId);
                if (snap.ValueKind != JsonValueKind.Undefined)
                {
                    var fallbackCrisis = new JsonObject
                    {
                        ["crisisContract"] = Node(SkProp(snap, "crisisContract")),
                    };
                    JsonElement wrapped = JsonDocument.Parse(fallbackCrisis.ToJsonString()).RootElement.Clone();
                    built["crisis"] = ModuleCrisis(detail, wrapped);
                    var crisisNode = (JsonObject)built["crisis"]!;
                    crisisNode["note"] = ProviderData.T("skland.crisis.snapshotNote", ProviderUtil.GetString(snap, "takenAt"));
                    crisisNode["snapshot"] = true;
                }
                else
                {
                    built["crisis"] = ModuleCrisis(detail, default);
                }
            }
        }
        if (all || want.Contains("monument")) built["monument"] = ModuleMonument(detail);
        if (all || want.Contains("echoes")) built["echoes"] = ModuleEchoes(detail, war);

        return new JsonObject
        {
            ["source"] = "live",
            ["updatedAt"] = DateTimeOffset.Now.ToOffset(CnOffset).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            ["account"] = account,
            ["modules"] = built,
            ["crisis"] = crisis.ValueKind == JsonValueKind.Object ? Node(crisis) ?? new JsonObject() : new JsonObject(),
            ["h5"] = new JsonObject { ["overview"] = H5Overview, ["home"] = H5Home },
        };
    }

    private static bool CommunityIsWip(JsonObject p)
        => string.Equals(ProviderUtil.Param(p, "server"), "GL", StringComparison.OrdinalIgnoreCase);

    public static async Task<JsonObject> SklandOverview(JsonObject p, CancellationToken ct)
    {
        string token = ProviderUtil.Param(p, "token", "credential");
        return await Overview(token, null, ProviderUtil.Param(p, "pack_id"), ct).ConfigureAwait(false);
    }

    public static async Task<JsonObject> CommunityModel(JsonObject p, CancellationToken ct)
    {
        string token = ProviderUtil.Param(p, "credential", "token");
        bool wip = CommunityIsWip(p);
        string[] unfinished = wip ? ["sign", "crisis", "monument", "echoes", "gamedata"] : [];
        string wipText = ProviderData.T(wip ? "provider.panel.wipGl" : "provider.panel.wip");

        var gamedata = new JsonObject
        {
            ["id"] = "gamedata",
            ["label"] = ProviderData.T("menu.gameData"),
            ["icon"] = "assets/toolbox/gamedata.png",
            ["separator"] = true,
        };
        if (!wip) gamedata["action"] = "h5-terminal";

        var panels = new JsonObject();
        foreach (string mid in unfinished) panels[mid] = new JsonObject { ["placeholder"] = wipText };

        var model = new JsonObject
        {
            ["account"] = null,
            ["items"] = new JsonArray
            {
                new JsonObject { ["id"] = "sign", ["label"] = ProviderData.T("skland.sign.title"), ["icon"] = "assets/toolbox/daily-checkin.png" },
                new JsonObject { ["id"] = "crisis", ["label"] = ProviderData.T("skland.crisis.title"), ["icon"] = "assets/section/crisis-contract.png" },
                new JsonObject { ["id"] = "monument", ["label"] = ProviderData.T("skland.monument.title"), ["icon"] = "assets/section/monument.png" },
                new JsonObject { ["id"] = "echoes", ["label"] = ProviderData.T("skland.echoes.title"), ["icon"] = "assets/section/war-echo.png" },
                gamedata,
            },
            ["credential"] = new JsonObject
            {
                ["label"] = ProviderData.T("provider.credential.label"),
                ["help"] = ProviderData.T("provider.credential.help"),
                ["required"] = true,
            },
            ["accountSwitcher"] = new JsonObject { ["enabled"] = !wip },
            ["panels"] = panels,
            ["error"] = null,
        };
        if (wip) return model;
        if (token.Length == 0)
        {

            string loginRequired = ProviderData.T("provider.panel.loginRequired");
            JsonObject panelsNode = (JsonObject)model["panels"]!;
            foreach (string mid in new[] { "sign", "crisis", "monument", "echoes", "gamedata" })
            {
                panelsNode[mid] = new JsonObject { ["placeholder"] = loginRequired };
            }

            if (model["items"] is JsonArray itemsNode)
            {
                foreach (JsonNode? item in itemsNode)
                {
                    if (item is JsonObject menuItem
                        && menuItem.TryGetPropertyValue("id", out JsonNode? idNode)
                        && idNode?.GetValue<string>() == "gamedata")
                    {
                        menuItem.Remove("action");
                    }
                }
            }
            return model;
        }

        JsonObject ov;
        try
        {
            ov = await Overview(token, ["sign", "crisis"], ProviderUtil.Param(p, "pack_id"), ct).ConfigureAwait(false);
        }
        catch (SklandClient.SklandException ex)
        {
            model["error"] = ex.Message;

            model["toast"] = new JsonObject
            {
                ["message"] = ex.Message,
                ["severity"] = "warning",
            };
            ((JsonObject)model["panels"]!)["crisis"] = new JsonObject { ["placeholder"] = "NO INFO" };
            return model;
        }

        JsonElement acc = JsonDocument.Parse(ov["account"]!.ToJsonString()).RootElement.Clone();
        model["account"] = new JsonObject
        {
            ["name"] = ProviderUtil.GetString(acc, "name"),
            ["uid"] = ProviderUtil.GetString(acc, "uid"),
            ["level"] = Num(SkProp(acc, "level")),
            ["avatar"] = ProviderUtil.GetString(acc, "avatar"),
        };

        var resultPanels = (JsonObject)model["panels"]!.DeepClone();
        JsonObject modules = (JsonObject)ov["modules"]!;
        if (modules["sign"] is JsonObject sign)
        {
            var panel = (JsonObject)sign.DeepClone();
            string h5 = ProviderUtil.Param(sign, "h5");
            if (h5.Length > 0)
            {
                panel["links"] = new JsonArray
                {
                    new JsonObject { ["label"] = ProviderData.T("provider.panel.openH5"), ["url"] = h5 },
                };
            }
            resultPanels["sign"] = panel;
        }
        if (modules["crisis"] is JsonObject crisis && crisis.Count > 0)
        {
            resultPanels["crisis"] = crisis.DeepClone();
        }

        resultPanels["monument"] = new JsonObject { ["title"] = ProviderData.T("skland.monument.title") };
        resultPanels["echoes"] = new JsonObject { ["title"] = ProviderData.T("skland.echoes.title") };
        foreach (string mid in unfinished) resultPanels[mid] = new JsonObject { ["placeholder"] = wipText };
        model["panels"] = resultPanels;
        return model;
    }

    public static async Task<JsonObject> CrisisData(JsonObject p, CancellationToken ct)
    {
        string token = ProviderUtil.Param(p, "credential", "token");
        if (token.Length == 0) return new JsonObject { ["error"] = ProviderData.T("common.error.noCredential") };
        if (CommunityIsWip(p)) return new JsonObject { ["error"] = ProviderData.T("provider.panel.wipGl") };

        JsonObject ov;
        try
        {
            ov = await Overview(token, ["crisis"], ProviderUtil.Param(p, "pack_id"), ct).ConfigureAwait(false);
        }
        catch (SklandClient.SklandException ex)
        {
            return new JsonObject { ["error"] = ex.Message };
        }

        JsonElement crisis = JsonDocument.Parse(ov["crisis"]!.ToJsonString()).RootElement.Clone();
        if (!HasObject(SkProp(SkProp(crisis, "crisisContract"), "status")))
        {
            return new JsonObject { ["error"] = ProviderData.T("skland.crisis.noSnapshot") };
        }
        string note = "";
        if (ov["modules"] is JsonObject modules && modules["crisis"] is JsonObject crisisPanel)
        {
            note = ProviderUtil.Param(crisisPanel, "note");
        }
        return new JsonObject
        {
            ["error"] = null,
            ["account"] = ov["account"]?.DeepClone(),
            ["crisis"] = ov["crisis"]?.DeepClone(),
            ["updatedAt"] = ov["updatedAt"]?.DeepClone(),
            ["snapshotNote"] = note,
            ["strings"] = new JsonObject
            {
                ["success"] = ProviderData.T("skland.crisis.success"),
                ["fail"] = ProviderData.T("skland.crisis.fail"),
                ["indicatorTotal"] = ProviderData.T("skland.crisis.indicatorTotal"),
                ["newRecord"] = ProviderData.T("skland.crisis.newRecord"),
                ["actionTime"] = ProviderData.T("skland.crisis.actionTime"),
                ["bestSec"] = "// " + ProviderData.T("skland.crisis.bestSec"),
                ["historySec"] = "// " + ProviderData.T("skland.crisis.historySec"),
                ["noHistory"] = ProviderData.T("skland.crisis.noHistory"),
                ["highest"] = ProviderData.T("skland.crisis.highest"),
                ["hoursAgo"] = ProviderData.T("skland.crisis.hoursAgo"),
                ["daysAgo"] = ProviderData.T("skland.crisis.daysAgo"),
                ["challenges"] = ProviderData.T("skland.crisis.challenges"),
                ["weekly"] = ProviderData.T("skland.crisis.weekly"),
                ["indicator"] = ProviderData.T("skland.crisis.indicator"),
                ["common.stage"] = ProviderData.T("skland.crisis.stageTask"),
            },
        };
    }
}
