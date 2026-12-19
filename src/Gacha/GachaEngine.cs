using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using static Endfield.Plugin.GachaJson;

namespace Endfield.Plugin;

internal static class GachaJson
{
    internal static string GText(JsonNode? node)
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

    internal static int? GInt(JsonNode? node)
    {
        if (node is null) return null;
        try
        {
            switch (node.GetValueKind())
            {
                case JsonValueKind.Number:
                    if (node.AsValue().TryGetValue<int>(out int number)) return number;
                    if (node.AsValue().TryGetValue<double>(out double real)) return (int)real;
                    return null;
                case JsonValueKind.String:
                    string text = (node.GetValue<string>() ?? "").Trim();
                    return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
                        ? parsed : null;
                default:
                    return null;
            }
        }
        catch
        {
            return null;
        }
    }

    internal static bool GBool(JsonNode? node)
    {
        if (node is null) return false;
        try
        {
            switch (node.GetValueKind())
            {
                case JsonValueKind.True: return true;
                case JsonValueKind.False: return false;
                case JsonValueKind.String: return (node.GetValue<string>() ?? "").Length > 0;
                case JsonValueKind.Number:
                    return node.AsValue().TryGetValue<double>(out double real) && real != 0;
                case JsonValueKind.Array: return node.AsArray().Count > 0;
                case JsonValueKind.Object: return node.AsObject().Count > 0;
                default: return false;
            }
        }
        catch
        {
            return false;
        }
    }

    internal static int GSeq(JsonNode? node)
        => int.TryParse(GText(node).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : 0;

    internal static JsonNode? GNode(JsonElement element) => JsonNode.Parse(element.GetRawText());

    internal static JsonArray GArray<T>(IEnumerable<T> items) where T : JsonNode
    {
        var array = new JsonArray();
        foreach (var item in items) array.Add(item);
        return array;
    }
}

internal sealed class PullRecord
{
    internal string Pool = "";
    internal string PoolName = "";
    internal string PoolType = "";
    internal string Kind = "";
    internal bool Weapon;
    internal string ItemId = "";
    internal string Name = "";
    internal int? Rarity;
    internal bool IsFree;
    internal bool IsNew;
    internal string Time = "";
    internal string Seq = "";
    internal JsonNode? PoolVersion;

    internal bool DifferentSegment(PullRecord other)
        => !string.Equals(Pool, other.Pool, StringComparison.Ordinal)
           || !JsonNode.DeepEquals(PoolVersion, other.PoolVersion);
}

internal static class GachaCalc
{

    internal static (JsonObject Meta, List<PullRecord> Rows) Normalize(JsonObject ugf)
    {
        JsonObject? account = null;
        if (ugf["accounts"] is JsonArray accounts && accounts.Count > 0) account = accounts[0] as JsonObject;
        var rows = new List<PullRecord>();
        if (account?["records"] is JsonArray raw)
        {
            foreach (var node in raw)
            {
                if (node is not JsonObject record) continue;
                var extra = record["x_endfield"] as JsonObject ?? new JsonObject();
                string pool = GText(record["pool"]).Trim();
                string poolType = GText(extra["pool_type"]).Trim();
                bool isWeapon = GText(record["item_type"]) == "武器" || GText(extra["item_type"]) == "weapon";
                string poolName = GText(extra["pool_name"]).Trim();
                rows.Add(new PullRecord
                {
                    Pool = pool,
                    PoolName = poolName.Length > 0 ? poolName : pool,
                    PoolType = poolType,
                    Kind = isWeapon ? WeaponKind(poolType, pool) : CharKind(poolType, pool),
                    Weapon = isWeapon,
                    ItemId = GText(record["item_id"]).Trim(),
                    Name = GText(record["name"]).Trim(),
                    Rarity = GInt(record["rarity"]),
                    IsFree = GBool(extra["is_free"]),
                    IsNew = GBool(extra["is_new"]),
                    Time = GText(record["time"]),
                    Seq = GText(record["id"]).Trim(),
                    PoolVersion = extra["pool_version"]?.DeepClone(),
                });
            }
        }
        rows = rows.OrderBy(r => r.Time, StringComparer.Ordinal).ThenBy(r => GSeq(r.Seq)).ToList();
        var meta = new JsonObject
        {
            ["uid"] = GText(account?["uid"]),
            ["server"] = GText(account?["server"]),
            ["lang"] = GText(account?["lang"]),
            ["timezone"] = GText(account?["timezone"]),
            ["records"] = rows.Count,
        };
        return (meta, rows);
    }

    internal static string CharKind(string poolType, string poolId)
    {
        if (GachaData.CharPools.TryGetValue(poolType, out var entry)) return entry.Kind;
        string pid = (poolId ?? "").ToLowerInvariant();
        if (pid.StartsWith("rerun_chr_", StringComparison.Ordinal) || pid.Contains("rerun_chr", StringComparison.Ordinal))
            return "rerun";
        if (pid.Contains("joint", StringComparison.Ordinal)) return "joint";
        if (pid.Contains("special", StringComparison.Ordinal)) return "special";
        if (pid.Contains("beginner", StringComparison.Ordinal)) return "beginner";
        return "standard";
    }

    internal static string WeaponKind(string poolType, string poolId)
    {
        string pid = (poolId ?? "").ToLowerInvariant();
        string pt = (poolType ?? "").ToLowerInvariant();
        if (pt == "rerun" || pid.StartsWith("rerun", StringComparison.Ordinal)
            || pid.Contains("rerun_wpn", StringComparison.Ordinal)) return "rerun";
        if (pt == "constant" || pid.Contains("constant", StringComparison.Ordinal)) return "constant";
        if (pt is "special" or "normal" or "") return "special";
        return pt;
    }

    private static Dictionary<int, int> CountRarity(List<PullRecord> pulls)
    {
        var counts = new Dictionary<int, int> { [6] = 0, [5] = 0, [4] = 0 };
        foreach (var pull in pulls)
        {
            if (pull.Rarity is int rarity && counts.ContainsKey(rarity)) counts[rarity]++;
        }
        return counts;
    }

    private static JsonArray Bars(List<PullRecord> pulls)
    {
        var counts = CountRarity(pulls);
        return new JsonArray
        {
            new JsonObject { ["label"] = "6★", ["value"] = counts[6], ["color"] = GachaData.Color6 },
            new JsonObject { ["label"] = "5★", ["value"] = counts[5], ["color"] = GachaData.Color5 },
            new JsonObject { ["label"] = "4★", ["value"] = counts[4], ["color"] = GachaData.Color4 },
        };
    }

    private static int ArsenalEarned(List<PullRecord> pulls)
        => pulls.Sum(p => p.Rarity is int rarity && GachaData.ArsenalEarn.TryGetValue(rarity, out int value) ? value : 0);

    private static int TenPullCount(List<PullRecord> pulls)
    {
        var byTime = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        foreach (var pull in pulls)
        {
            if (pull.IsFree) continue;
            if (!byTime.TryGetValue(pull.Time, out var list))
            {
                list = new List<int>();
                byTime[pull.Time] = list;
            }
            list.Add(GSeq(pull.Seq));
        }
        int total = 0;
        foreach (var seqs in byTime.Values)
        {
            if (seqs.Count == 0) continue;
            seqs.Sort();
            int groups = 1;
            for (int i = 1; i < seqs.Count; i++)
            {
                if (seqs[i] != seqs[i - 1] + 1) groups++;
            }
            total += groups;
        }
        return total;
    }

    private static int PityFromEnd(List<PullRecord> pulls, bool upOnly = false,
        HashSet<string>? upIds = null, int? cap = null, bool perPool = false)
    {
        int count = 0;
        PullRecord? latest = pulls.Count > 0 ? pulls[^1] : null;
        for (int i = pulls.Count - 1; i >= 0; i--)
        {
            var pull = pulls[i];
            if (perPool && latest is not null && pull.DifferentSegment(latest)) break;
            if (pull.IsFree) continue;
            if (pull.Rarity == 6)
            {
                if (!upOnly || (upIds is not null && upIds.Count > 0 && upIds.Contains(pull.ItemId))) break;
            }
            count++;
            if (cap is not null && count >= cap.Value) return cap.Value;
        }
        return count;
    }

    private static List<JsonObject> SixHistory(List<PullRecord> pulls, HashSet<string>? upIds,
        bool perPool = false, Dictionary<string, HashSet<string>>? upMap = null, HashSet<string>? allUpIds = null,
        string? lang = null)
    {
        var history = new List<JsonObject>();
        int paidPity = 0;
        PullRecord? prev = null;
        foreach (var pull in pulls)
        {
            if (perPool && prev is not null && pull.DifferentSegment(prev)) paidPity = 0;
            prev = pull;
            if (pull.Rarity != 6)
            {
                if (!pull.IsFree) paidPity++;
                continue;
            }

            string tagKey;
            string tone;
            int pity;
            if (pull.IsFree)
            {
                tagKey = "free";
                tone = "muted";
                pity = 0;
            }
            else
            {
                paidPity++;
                pity = paidPity;
                paidPity = 0;
                HashSet<string>? ids = upMap is not null
                    ? (upMap.TryGetValue(pull.Pool, out var found) ? found : null)
                    : upIds;
                if (ids is not null && ids.Count > 0 && ids.Contains(pull.ItemId))
                {
                    tagKey = "up";
                    tone = "good";
                }
                else if (allUpIds is not null && allUpIds.Count > 0 && allUpIds.Contains(pull.ItemId))
                {
                    tagKey = "former_up";
                    tone = "good";
                }
                else if (ids is null || ids.Count == 0)
                {
                    tagKey = "six";
                    tone = "muted";
                }
                else
                {
                    tagKey = "off";
                    tone = "bad";
                }
            }
            history.Add(new JsonObject
            {
                ["time"] = SliceTime(pull.Time),
                ["name"] = pull.Name.Length > 0 ? pull.Name : pull.ItemId.Length > 0 ? pull.ItemId : "—",
                ["pity"] = pity,
                ["tag"] = GachaData.TagText(tagKey, lang),
                ["tagKey"] = tagKey,
                ["tone"] = tone,
                ["free"] = pull.IsFree,
                ["new"] = pull.IsNew,
                ["pool"] = pull.PoolName,
            });
        }
        history.Reverse();
        return history;
    }

    private static List<JsonObject> RareHistory(List<PullRecord> pulls, int rarity,
        bool perPool, bool resetHi)
    {
        var output = new List<JsonObject>();
        int pity = 0;
        PullRecord? prev = null;
        foreach (var pull in pulls)
        {
            if (perPool && prev is not null && pull.DifferentSegment(prev)) pity = 0;
            prev = pull;
            if (!pull.IsFree) pity++;
            if (pull.Rarity == rarity)
            {
                var row = new JsonObject
                {
                    ["name"] = pull.Name.Length > 0 ? pull.Name : pull.ItemId,
                    ["pity"] = pull.IsFree ? 0 : pity,
                    ["time"] = SliceTime(pull.Time),
                    ["current"] = false,
                    ["tag"] = "",
                };
                if (pull.IsFree)
                {
                    row["mark"] = GachaData.T("g.mark.free");
                    row["markColor"] = GachaData.FreeMarkColor;
                }
                if (resetHi)
                {
                    row["pityPoint"] = 8;
                    row["pityGuarantee"] = 10;
                }
                output.Add(row);
                if (!pull.IsFree) pity = 0;
            }
            else if (resetHi && pull.Rarity == 6)
            {
                pity = 0;
            }
        }
        output.Reverse();
        return output;
    }

    private static string AvgSix(List<PullRecord> pulls, int? tail = null)
    {
        int six = pulls.Count(p => p.Rarity == 6 && !p.IsFree);
        if (six == 0) return "—";
        int totalPaid = pulls.Count(p => !p.IsFree);
        int tailValue = tail ?? PityFromEnd(pulls);
        return ((totalPaid - tailValue) / (double)six).ToString("F1", CultureInfo.InvariantCulture);
    }

    private static string SliceTime(string time)
    {
        string text = time.Length > 16 ? time[..16] : time;
        return text.Replace('T', ' ');
    }

    private static List<string> DistinctPoolIds(List<PullRecord> pulls)
    {
        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pull in pulls)
        {
            if (pull.Pool.Length > 0 && seen.Add(pull.Pool)) ids.Add(pull.Pool);
        }
        return ids;
    }

    private static HashSet<string>? UpIds(JsonObject poolInfo, List<string> poolIds)
    {
        if (poolInfo.Count == 0) return null;
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (string pid in poolIds)
        {
            var info = poolInfo[pid] as JsonObject;
            var ids = new List<string>();
            if (info?["up6_ids"] is JsonArray array && array.Count > 0)
            {
                foreach (var item in array) ids.Add(GText(item).Trim());
            }
            else if (info?["up6_id"] is JsonNode single && GText(single).Trim().Length > 0)
            {
                ids.Add(GText(single).Trim());
            }
            ids = ids.Where(id => id.Length > 0).ToList();
            if (ids.Count == 0) return null;
            found.UnionWith(ids);
        }
        return found.Count > 0 ? found : null;
    }

    private static int? OfficialCount(JsonObject rerunCounts, string kind, List<string> poolIds)
    {
        var table = rerunCounts[kind] as JsonObject ?? new JsonObject();
        var values = new List<int>();
        foreach (string pid in poolIds)
        {
            int? value = GInt(table[pid]);
            if (value is not null && value.Value >= 0) values.Add(value.Value);
        }
        return values.Count == 0 ? null : values.Max();
    }

    private static JsonObject Card(string label, string value, string hint = "", string tone = "")
        => new() { ["label"] = label, ["value"] = value, ["hint"] = hint, ["tone"] = tone };

    private static JsonObject Group(List<PullRecord> pulls, string gid, string label, string badge,
        JsonObject poolInfo, JsonObject rerunCounts, bool isWeapon,
        string? officialKind = null, int? bigPityMax = null, Dictionary<string, string>? poolLabelMap = null)
    {
        var counts = CountRarity(pulls);
        int paid = pulls.Count(p => !p.IsFree);
        int free = pulls.Count - paid;
        var poolIds = DistinctPoolIds(pulls);
        var up = UpIds(poolInfo, poolIds);

        int smallMax = isWeapon ? GachaData.SmallPityWeapon : GachaData.SmallPityChar;
        int small = PityFromEnd(pulls, cap: smallMax);
        var history = SixHistory(pulls, up);
        bool gotUp = history.Any(h => GText(h["tagKey"]) == "up");
        int off = history.Count(h => GText(h["tagKey"]) == "off");
        int upCount = history.Count(h => GText(h["tagKey"]) == "up");

        var cards = new JsonArray
        {
            Card(GachaData.T("g.card.total"), pulls.Count.ToString(CultureInfo.InvariantCulture),
                GachaData.T("g.card.totalHint", paid, free)),
            Card("6★", counts[6].ToString(CultureInfo.InvariantCulture),
                counts[6] > 0 ? GachaData.T("g.card.sixAvg", AvgSix(pulls)) : GachaData.T("g.card.noSix")),
            Card(GachaData.T("g.card.pityNow"), small.ToString(CultureInfo.InvariantCulture),
                GachaData.T("g.card.pityHint", smallMax, Math.Max(0, smallMax - small))),
            Card(GachaData.T("g.card.upOff"), $"{upCount} / {off}",
                up is null ? GachaData.T("g.card.upOffNoList") : GachaData.T("g.card.upOffByList"),
                up is null ? "muted" : ""),
        };

        if (bigPityMax is not null)
        {
            int? official = officialKind is not null ? OfficialCount(rerunCounts, officialKind, poolIds) : null;
            int sinceUp = PityFromEnd(pulls, upOnly: true, upIds: up, cap: bigPityMax);
            int big;
            string hint;
            if (official is not null && !gotUp)
            {
                big = Math.Min(Math.Max(official.Value, sinceUp), bigPityMax.Value);
                hint = GachaData.T("g.card.officialHint");
            }
            else
            {
                big = sinceUp;
                hint = GachaData.T("g.card.sinceUpHint");
            }
            cards.Add(Card(GachaData.T("g.chrome.big"), $"{big}/{bigPityMax.Value}", hint, gotUp ? "good" : ""));
        }

        if (isWeapon)
        {
            int ten = TenPullCount(pulls);
            cards.Add(Card(GachaData.T("g.card.arsenalCost"),
                (ten * GachaData.ArsenalTenPullCost).ToString("N0", CultureInfo.InvariantCulture),
                GachaData.T("g.card.arsenalCostHint", ten, GachaData.ArsenalTenPullCost)));
        }
        else
        {
            cards.Add(Card(GachaData.T("g.card.arsenalEarn"),
                ArsenalEarned(pulls).ToString("N0", CultureInfo.InvariantCulture),
                GachaData.T("g.card.arsenalEarnHint")));
        }

        bool mergeByName = !isWeapon && gid == "rerun";
        var order = new List<string>();
        var buckets = new Dictionary<string, List<PullRecord>>(StringComparer.Ordinal);
        foreach (var pull in pulls)
        {
            string key = mergeByName ? pull.PoolName : pull.Pool;
            if (!buckets.TryGetValue(key, out var list))
            {
                list = new List<PullRecord>();
                buckets[key] = list;
                order.Add(key);
            }
            list.Add(pull);
        }
        string latestKey = mergeByName ? pulls[^1].PoolName : pulls[^1].Pool;
        var poolRows = new List<JsonObject>();
        foreach (string key in order)
        {
            var items = buckets[key];
            int six = items.Count(x => x.Rarity == 6);
            string display = poolLabelMap is not null && poolLabelMap.TryGetValue(key, out var mapped) ? mapped : key;
            if (display.Length == 0) display = key;
            poolRows.Add(new JsonObject
            {
                ["label"] = display,
                ["value"] = GachaData.T("g.pool.count", items.Count),
                ["hint"] = GachaData.T("g.pool.hint", six, PityFromEnd(items, cap: smallMax)),
                ["current"] = key == latestKey,
            });
        }
        poolRows.Reverse();

        return new JsonObject
        {
            ["id"] = gid,
            ["label"] = label,
            ["badge"] = badge,
            ["cards"] = cards,
            ["bars"] = Bars(pulls),
            ["pools"] = GArray(poolRows),
            ["history"] = GArray(history),
        };
    }

    internal static JsonObject Analyze(JsonObject ugf, JsonObject? poolInfo,
        JsonObject? rerunCounts, string source)
    {
        var (meta, rows) = Normalize(ugf);
        poolInfo ??= new JsonObject();
        rerunCounts ??= new JsonObject();

        var charRows = rows.Where(r => !r.Weapon).ToList();
        var weaponRows = rows.Where(r => r.Weapon).ToList();

        var charGroups = new List<JsonObject>();
        foreach (string kind in GachaData.CharOrder)
        {
            var pulls = charRows.Where(r => r.Kind == kind).ToList();
            if (pulls.Count == 0) continue;
            int? big = kind is "special" or "rerun" ? GachaData.BigPityChar : null;
            charGroups.Add(Group(pulls, kind, GachaData.T(GachaData.CharLabels[kind]),
                big is not null ? GachaData.T("g.badge.big", GachaData.BigPityChar) : GachaData.T("g.badge.small", GachaData.SmallPityChar),
                poolInfo, rerunCounts, false,
                kind is "special" or "rerun" ? "char" : null, big));
        }
        var known = new HashSet<string>(GachaData.CharOrder, StringComparer.Ordinal);
        var other = charRows.Where(r => !known.Contains(r.Kind)).ToList();
        if (other.Count > 0)
        {
            charGroups.Add(Group(other, "other-char", GachaData.T("g.group.otherChar"), "", poolInfo, rerunCounts, false));
        }

        var weaponGroups = new List<JsonObject>();
        var weaponOrder = new List<string>();
        var weaponBuckets = new Dictionary<string, List<PullRecord>>(StringComparer.Ordinal);
        foreach (var pull in weaponRows)
        {
            if (!weaponBuckets.TryGetValue(pull.Pool, out var list))
            {
                list = new List<PullRecord>();
                weaponBuckets[pull.Pool] = list;
                weaponOrder.Add(pull.Pool);
            }
            list.Add(pull);
        }
        foreach (string pid in weaponOrder)
        {
            var pulls = weaponBuckets[pid];
            string kind = pulls[^1].Kind;
            string label = pulls[^1].PoolName;
            if (label.Length == 0) label = pid;
            if (label.Length == 0) label = GachaData.WeaponLabels.TryGetValue(kind, out var sid) ? GachaData.T(sid) : GachaData.T("pool.arsenal");
            weaponGroups.Add(Group(pulls, pid.Length > 0 ? pid : $"weapon-{weaponGroups.Count}", label,
                GachaData.WeaponLabels.TryGetValue(kind, out var badgeSid) ? GachaData.T(badgeSid) : GachaData.T("pool.arsenal"),
                poolInfo, rerunCounts, true,
                kind == "rerun" ? "weapon" : null, GachaData.BigPityWeapon));
        }
        weaponGroups.Reverse();

        var allCounts = CountRarity(rows);
        var charCounts = CountRarity(charRows);
        var weaponCounts = CountRarity(weaponRows);
        int earned = ArsenalEarned(charRows);
        int consumed = weaponBuckets.Values.Sum(v => GachaData.ArsenalTenPullCost * TenPullCount(v));
        string sixAvg = AvgSix(rows);

        var cards = new JsonArray
        {
            Card(GachaData.T("g.card.all"), rows.Count.ToString(CultureInfo.InvariantCulture),
                GachaData.T("g.card.allHint", charRows.Count, weaponRows.Count)),
            Card("6★", allCounts[6].ToString(CultureInfo.InvariantCulture),
                GachaData.T("g.card.allHint", charCounts[6], weaponCounts[6]), "good"),
            Card(GachaData.T("g.card.avgSix"), sixAvg, GachaData.T("g.card.avgSixHint")),
            Card("5★ / 4★", $"{allCounts[5]} / {allCounts[4]}", GachaData.T("g.card.rareHint")),
            Card(GachaData.T("g.card.arsenalNet"),
                (earned - consumed).ToString("N0", CultureInfo.InvariantCulture),
                GachaData.T("g.card.arsenalNetHint",
                    earned.ToString("N0", CultureInfo.InvariantCulture),
                    consumed.ToString("N0", CultureInfo.InvariantCulture))),
            Card(GachaData.T("g.card.pools"),
                (weaponBuckets.Count + charRows.Where(p => p.Pool.Length > 0).Select(p => p.Pool).Distinct().Count())
                .ToString(CultureInfo.InvariantCulture),
                GachaData.T("g.card.poolsHint"), "muted"),
        };

        var notes = new JsonArray
        {
            GachaData.T("g.note.free"),
            GachaData.T("g.note.charPity"),
            GachaData.T("g.note.arsenal"),
            GachaData.T("g.note.upList"),
        };
        if (source == "demo")
        {
            var withDemo = new JsonArray { GachaData.T("g.note.demo") };
            foreach (var note in notes) withDemo.Add(note?.DeepClone());
            notes = withDemo;
        }

        var metaOut = new JsonObject();
        foreach (var (key, value) in meta) metaOut[key] = value?.DeepClone();
        metaOut["source"] = source;
        metaOut["pool_count"] = weaponBuckets.Count;

        return new JsonObject
        {
            ["meta"] = metaOut,
            ["cards"] = cards,
            ["tabs"] = new JsonArray
            {
                new JsonObject { ["id"] = "char", ["label"] = GachaData.T("g.tab.char"), ["groups"] = GArray(charGroups) },
                new JsonObject { ["id"] = "weapon", ["label"] = GachaData.T("pool.arsenal"), ["groups"] = GArray(weaponGroups) },
            },
            ["notes"] = notes,
        };
    }

    internal static async Task<JsonObject> WinUiModelAsync(JsonObject ugf, JsonObject? poolInfo, bool demo,
        string uid, GachaIcons? icons, string lang, JsonObject? rerunCounts,
        Dictionary<string, Dictionary<string, string>>? extraNames, CancellationToken ct)
    {
        var (meta, rows) = Normalize(ugf);
        poolInfo ??= new JsonObject();
        rerunCounts ??= new JsonObject();

        var allUpIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, node) in poolInfo)
        {
            if (node is not JsonObject info) continue;
            var source = info["limited_up_ids"] as JsonArray;
            if (source is null || source.Count == 0) source = info["up6_ids"] as JsonArray;
            if (source is null) continue;
            foreach (var id in source)
            {
                string text = GText(id).Trim();
                if (text.Length > 0) allUpIds.Add(text);
            }
        }

        var order = new List<string>();
        var groups = new Dictionary<string, (string Label, bool Weapon, List<PullRecord> Rows)>(StringComparer.Ordinal);
        foreach (var pull in rows)
        {
            string key = pull.Weapon ? "weapon" : "char:" + pull.Kind;
            if (!groups.TryGetValue(key, out var group))
            {
                string label = GachaData.PoolLabel(pull.Weapon ? "normal" : pull.Kind, pull.Weapon, lang);
                if (label.Length == 0) label = pull.PoolName.Length > 0 ? pull.PoolName : pull.Pool;
                group = (label, pull.Weapon, new List<PullRecord>());
                groups[key] = group;
                order.Add(key);
            }
            group.Rows.Add(pull);
        }

        var chrome = GachaData.ChromeFor(lang);
        var pools = new List<JsonObject>();
        foreach (string key in order)
        {
            var (label, isWeapon, pulls) = groups[key];
            int total = pulls.Count;
            if (total == 0) continue;
            var counts = CountRarity(pulls);
            int guarantee = isWeapon ? GachaData.SmallPityWeapon : GachaData.SmallPityChar;
            int pityPoint = isWeapon ? 30 : guarantee * 5 / 6;
            int pity = PityFromEnd(pulls, cap: guarantee, perPool: isWeapon);

            var found = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (string pid in DistinctPoolIds(pulls))
            {
                var ids = UpIds(poolInfo, [pid]);
                if (ids is not null) found[pid] = ids;
            }
            var upMap = found.Count > 0 ? found : null;
            var history = SixHistory(pulls, null, isWeapon, upMap, allUpIds.Count > 0 ? allUpIds : null, lang);

            var items6 = new List<JsonObject>();
            if (!isWeapon)
            {
                items6.Add(new JsonObject
                {
                    ["name"] = chrome["pity"], ["pity"] = pity, ["up"] = false,
                    ["time"] = "", ["current"] = true, ["tag"] = "",
                });
            }
            foreach (var row in history)
            {
                var (mark, markColor) = GachaData.MarkFor(GText(row["tagKey"]), lang);
                items6.Add(new JsonObject
                {
                    ["name"] = GText(row["name"]),
                    ["pity"] = row["pity"]?.DeepClone(),
                    ["mark"] = mark,
                    ["markColor"] = markColor,
                    ["time"] = GText(row["time"]),
                    ["current"] = false,
                    ["tag"] = GText(row["tag"]),
                });
            }

            string Pct(int value) => total > 0
                ? $"{value} [{(value / (double)total * 100).ToString("F2", CultureInfo.InvariantCulture)}%]"
                : "0 [0.00%]";

            int? cap = key is "char:special" or "char:rerun"
                ? GachaData.BigPityChar
                : isWeapon ? GachaData.BigPityWeapon : null;
            string big = "";
            int bigValue = 0;
            string latestPid = pulls[^1].Pool;
            HashSet<string>? latestUp = upMap is not null && upMap.TryGetValue(latestPid, out var foundUp)
                ? foundUp : null;
            bool online = poolInfo[latestPid] is JsonObject latestInfo && GBool(latestInfo["online"]);
            if (cap is not null && online && latestUp is not null)
            {
                int value;
                if (key == "char:rerun")
                {

                    string lastName = pulls[^1].PoolName;
                    var segment = pulls.Where(p => p.PoolName == lastName).ToList();
                    var segmentUp = new HashSet<string>(StringComparer.Ordinal);
                    foreach (string pid in segment.Select(p => p.Pool).Distinct(StringComparer.Ordinal))
                    {
                        if (upMap is not null && upMap.TryGetValue(pid, out var ids)) segmentUp.UnionWith(ids);
                    }
                    value = PityFromEnd(segment, upOnly: true,
                        upIds: segmentUp.Count > 0 ? segmentUp : null, cap: cap);
                    int? official = GInt((rerunCounts["char"] as JsonObject)?[latestPid]);
                    if (official is not null
                        && !history.Any(h => GText(h["tagKey"]) == "up" && GText(h["pool"]) == lastName))
                    {
                        value = Math.Max(value, official.Value);
                    }
                }
                else
                {
                    var segment = pulls.Where(p => p.Pool == latestPid).ToList();
                    value = PityFromEnd(segment, upOnly: true, upIds: latestUp, cap: cap);
                }
                value = Math.Min(value, cap.Value);
                bigValue = value;
                big = $"{value}/{cap.Value}";
            }

            var statRows = new List<JsonObject>();
            if (big.Length > 0)
            {
                statRows.Add(new JsonObject
                {
                    ["label"] = chrome["big"],
                    ["value"] = big,
                    ["color"] = bigValue >= cap!.Value - 20 ? "s6" : "",
                });
            }
            statRows.Add(new JsonObject
            {
                ["label"] = chrome["r_avg"],
                ["value"] = AvgSix(pulls, PityFromEnd(pulls, perPool: isWeapon)),
                ["color"] = "avg",
            });
            statRows.Add(new JsonObject { ["label"] = chrome["r6"], ["value"] = Pct(counts[6]), ["color"] = "s6" });
            statRows.Add(new JsonObject { ["label"] = chrome["r5"], ["value"] = Pct(counts[5]), ["color"] = "s5" });
            statRows.Add(new JsonObject { ["label"] = chrome["r4"], ["value"] = Pct(counts[4]), ["color"] = "s4" });

            string start = SliceTime(pulls[0].Time);
            string end = SliceTime(pulls[^1].Time);
            pools.Add(new JsonObject
            {
                ["id"] = key,
                ["name"] = label,
                ["range"] = $"{start} - {end}",
                ["total"] = total.ToString(CultureInfo.InvariantCulture),
                ["rows"] = GArray(statRows),
                ["tabs"] = new JsonArray
                {
                    new JsonObject { ["label"] = "6★", ["items"] = GArray(items6) },
                    new JsonObject
                    {
                        ["label"] = "5★",
                        ["items"] = GArray(RareHistory(pulls, 5, isWeapon, resetHi: true)),
                    },
                },
                ["pityPoint"] = pityPoint,
                ["pityGuarantee"] = guarantee,
                ["showUpColumn"] = items6.Any(item => GText(item["mark"]).Length > 0),
            });
        }

        var items = new List<(string Name, int Count, int Quality)>();
        var itemIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var pull in rows)
        {
            if (pull.Rarity is not (4 or 5 or 6) || pull.Name.Length == 0) continue;
            if (itemIndex.TryGetValue(pull.Name, out int at))
            {
                var entry = items[at];
                items[at] = (entry.Name, entry.Count + 1, Math.Max(entry.Quality, pull.Rarity.Value));
            }
            else
            {
                itemIndex[pull.Name] = items.Count;
                items.Add((pull.Name, 1, pull.Rarity.Value));
            }
        }
        var itemCards = items
            .OrderByDescending(item => item.Quality)
            .ThenBy(item => item.Name, StringComparer.Ordinal)
            .Select(item => new JsonObject
            {
                ["name"] = item.Name,
                ["count"] = chrome["count"].Replace("{n}", item.Count.ToString(CultureInfo.InvariantCulture)),
                ["quality"] = item.Quality,
            })
            .ToList();

        if (icons is not null)
        {
            var named = new List<JsonObject>();
            foreach (var pool in pools)
            {
                if (pool["tabs"] is not JsonArray tabs) continue;
                foreach (var tab in tabs)
                {
                    if (tab?["items"] is not JsonArray tabItems) continue;
                    foreach (var row in tabItems)
                    {
                        if (row is JsonObject obj && GText(obj["name"]).Length > 0 && !GBool(obj["current"]))
                        {
                            named.Add(obj);
                        }
                    }
                }
            }
            var allNames = named.Select(row => GText(row["name"]))
                .Concat(itemCards.Select(card => GText(card["name"])))
                .ToList();
            var resolved = await icons.ResolveMany(allNames, ct).ConfigureAwait(false);
            foreach (var row in named)
            {
                row["icon"] = resolved.TryGetValue(GText(row["name"]), out var path) ? path : null;
            }
            foreach (var card in itemCards)
            {
                card["icon"] = resolved.TryGetValue(GText(card["name"]), out var path) ? path : null;
            }
        }

        var translate = GachaData.NameTranslator(lang, extraNames);
        foreach (var pool in pools)
        {
            if (pool["tabs"] is not JsonArray tabs) continue;
            foreach (var tab in tabs)
            {
                if (tab?["items"] is not JsonArray tabItems) continue;
                foreach (var row in tabItems)
                {
                    if (row is JsonObject obj && GText(obj["name"]).Length > 0 && !GBool(obj["current"]))
                    {
                        obj["name"] = translate(GText(obj["name"]));
                    }
                }
            }
        }
        foreach (var card in itemCards) card["name"] = translate(GText(card["name"]));

        string metaUid = GText(meta["uid"]);
        string owner = uid.Length > 0 ? uid : metaUid.Length > 0 ? metaUid : "—";
        return new JsonObject
        {
            ["demo"] = demo,
            ["language"] = GachaData.CanonicalLanguage(lang),
            ["account"] = new JsonObject
            {
                ["uid"] = owner,
                ["display"] = demo ? chrome["demo"] : owner,
                ["subtitle"] = demo ? chrome["demo_sub"] : "",
            },
            ["pools"] = GArray(pools),
            ["items"] = GArray(itemCards),
        };
    }

    internal static JsonObject DemoUgf()
    {
        const string special = "E_CharacterGachaPoolType_Special";
        const string rerun = "E_CharacterGachaPoolType_Rerun";
        const string beginner = "E_CharacterGachaPoolType_Beginner";
        var records = new JsonArray();

        void Add(string pool, string poolType, int seq, int rarity, string name, string item,
            bool free = false, bool weapon = false, string poolName = "", string timestamp = "")
        {
            string time = timestamp.Length > 0
                ? timestamp
                : $"2026-11-0{Math.Min(seq / 30 + 1, 9)}T10:{seq % 60:00}:00+08:00";
            records.Add(new JsonObject
            {
                ["pool"] = pool,
                ["time"] = time,
                ["item_id"] = item,
                ["name"] = name,
                ["item_type"] = weapon ? "武器" : "角色",
                ["rarity"] = rarity,
                ["count"] = 1,
                ["pity_group"] = pool,
                ["id"] = seq.ToString(CultureInfo.InvariantCulture),
                ["x_endfield"] = new JsonObject
                {
                    ["is_free"] = free,
                    ["is_new"] = false,
                    ["pool_name"] = poolName.Length > 0 ? poolName : pool,
                    ["pool_type"] = poolType,
                },
            });
        }

        for (int i = 1; i <= 20; i++)
        {
            int rarity = i is 1 or 5 or 18 ? 6 : i % 7 == 0 ? 5 : 4;
            string name = i == 5 ? GachaData.T("g.demo.up") : i == 18 ? GachaData.T("g.demo.six") : GachaData.T("g.demo.char", i);
            string item = i == 5 ? "chr_up" : i == 18 ? "chr_off" : $"chr_{i}";
            Add("special_pool_1", special, i, rarity, name, item, free: i == 1, poolName: GachaData.T("g.demo.poolSpecial"));
        }
        for (int i = 21; i <= 30; i++)
        {
            Add("rerun_chr_1", rerun, i, 4, GachaData.T("g.demo.char", i), $"chr_{i}", free: i == 25, poolName: GachaData.T("g.demo.poolRerun"));
        }
        for (int i = 31; i <= 35; i++)
        {
            Add("beginner", beginner, i, i == 35 ? 6 : 4, GachaData.T("g.demo.item", i), $"chr_{i}", poolName: GachaData.T("pool.beginner"));
        }
        for (int i = 41; i <= 52; i++)
        {
            Add("weaponbox_1_0_1", "special", i, i == 50 ? 6 : 5,
                i == 50 ? GachaData.T("g.demo.wpnUp") : GachaData.T("g.demo.weapon", i), i == 50 ? "wpn_up" : $"wpn_{i}",
                weapon: true, poolName: GachaData.T("g.demo.poolWeapon"), timestamp: "2026-11-05T12:00:00+08:00");
        }

        return new JsonObject
        {
            ["format"] = "UGF",
            ["version"] = "1.3",
            ["accounts"] = new JsonArray
            {
                new JsonObject
                {
                    ["game"] = "arknights-endfield",
                    ["uid"] = "10000001",
                    ["server"] = "1",
                    ["timezone"] = "+08:00",
                    ["records"] = records,
                },
            },
        };
    }

    internal static JsonObject DemoPoolInfo() => new()
    {
        ["special_pool_1"] = new JsonObject
        {
            ["up6_ids"] = new JsonArray { "chr_up" },
            ["online"] = true,
        },
        ["weaponbox_1_0_1"] = new JsonObject
        {
            ["up6_ids"] = new JsonArray { "wpn_up" },
            ["online"] = true,
        },
    };
}

public static partial class GachaMethods
{
    private const string WebviewHost = "https://ef-webview.hypergryph.com";
    private const string WebviewGryphlineHost = "https://ef-webview.gryphline.com";
    private const int CacheVersion = 2;
    private const int MaxPages = 500;
    private const int MaxPoolInfo = 24;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static string FetchLang(JsonObject p)
    {
        string lang = ProviderUtil.Param(p, "lang");
        return lang.Length > 0 ? lang : "zh-cn";
    }

    private static string CacheKey(JsonObject p)
    {
        string seed = ProviderUtil.Param(p, "credential", "token");
        if (seed.Length == 0) seed = ProviderUtil.Param(p, "u8_token");
        if (seed.Length == 0) return "";
        byte[] hash = SHA1.HashData(Encoding.UTF8.GetBytes(seed));
        return Convert.ToHexString(hash).ToLowerInvariant()[..16];
    }

    private static string Query(string u8, string server)
        => "lang=zh-cn&token=" + Uri.EscapeDataString(u8) + "&server_id=" + Uri.EscapeDataString(server);

    private static string ElemText(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            ? GText(GNode(value)) : "";

    private const string CacheNamePrefix = "gacha-";

    private static string CacheName(string key) => CacheNamePrefix + key + ".json";

    private static JsonObject? ReadCacheText(string? text)
    {
        try
        {
            var doc = JsonNode.Parse(text ?? "") as JsonObject;
            return doc is not null && GInt(doc["version"]) == CacheVersion ? doc : null;
        }
        catch
        {
            return null;
        }
    }

    private static JsonObject? LoadCache(string packId, string key)
        => string.IsNullOrEmpty(packId) || string.IsNullOrEmpty(key)
            ? null : ReadCacheText(Arietta.Features.GamePacks.PackDataStore.GetText(packId, CacheName(key)));

    private static JsonObject? LoadOnlyCache(string packId)
    {
        if (string.IsNullOrEmpty(packId)) return null;
        List<string> names = Arietta.Features.GamePacks.PackDataStore.List(packId, CacheNamePrefix)
            .Where(n => n != "gacha-names-live.json").ToList();
        return names.Count != 1
            ? null : ReadCacheText(Arietta.Features.GamePacks.PackDataStore.GetText(packId, names[0]));
    }

    private static void SaveCache(string packId, string key, JsonObject cache)
    {
        if (string.IsNullOrEmpty(packId) || string.IsNullOrEmpty(key)) return;
        Arietta.Features.GamePacks.PackDataStore.SetText(packId, CacheName(key), cache.ToJsonString());
    }

    private static JsonObject CacheCredential(JsonObject cache) => new()
    {
        ["uid"] = GText(cache["uid"]),
        ["server_id"] = GText(cache["server"]) is { Length: > 0 } server ? server : "1",
        ["channel"] = GText(cache["channel"]),
        ["nickname"] = GText(cache["nickname"]),
    };

    private static int MaxSeq(JsonObject? pools)
    {
        int best = 0;
        if (pools is null) return 0;
        foreach (var (_, items) in pools)
        {
            if (items is not JsonArray array) continue;
            foreach (var item in array) best = Math.Max(best, GSeq(item?["seqId"]));
        }
        return best;
    }

    private static JsonObject MergePools(JsonObject? oldPools, JsonObject? newPools)
    {
        var merged = new JsonObject();
        if (oldPools is not null)
        {
            foreach (var (key, items) in oldPools) merged[key] = items?.DeepClone();
        }
        if (newPools is null) return merged;
        foreach (var (key, items) in newPools)
        {
            if (merged[key] is not JsonArray bucket)
            {
                bucket = new JsonArray();
                merged[key] = bucket;
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in bucket) seen.Add(GText(item?["seqId"]));
            if (items is not JsonArray incoming) continue;
            foreach (var item in incoming)
            {
                string id = GText(item?["seqId"]);
                if (id.Length > 0 && seen.Contains(id)) continue;
                bucket.Add(item?.DeepClone());
                if (id.Length > 0) seen.Add(id);
            }
        }
        return merged;
    }

    private static JsonArray Bucket(JsonObject parent, string key)
    {
        if (parent[key] is JsonArray existing) return existing;
        var created = new JsonArray();
        parent[key] = created;
        return created;
    }

    private static async Task<JsonArray> FetchPages(string path, string u8, string server,
        JsonObject extra, string host, int stopSeq, CancellationToken ct)
    {
        var rows = new JsonArray();
        string nextSeq = "";
        for (int page = 0; page < MaxPages; page++)
        {
            var query = new List<string>
            {
                "lang=zh-cn",
                "token=" + Uri.EscapeDataString(u8),
                "server_id=" + Uri.EscapeDataString(server),
            };
            foreach (var (key, value) in extra) query.Add($"{Uri.EscapeDataString(key)}={Uri.EscapeDataString(GText(value))}");
            if (nextSeq.Length > 0) query.Add("seq_id=" + Uri.EscapeDataString(nextSeq));

            JsonElement response = await HttpJsonClient.Json($"{host}{path}?{string.Join("&", query)}", null, ct)
                .ConfigureAwait(false);
            int code = ProviderUtil.GetInt(response, "code");
            if (code != 0)
            {
                throw new InvalidOperationException(
                    GachaData.T("p.err.codeMsg", code, ElemText(response, "msg")));
            }
            if (!response.TryGetProperty("data", out var data)) break;
            if (!data.TryGetProperty("list", out var items) || items.ValueKind != JsonValueKind.Array) break;
            int count = items.GetArrayLength();
            if (count == 0) break;

            if (stopSeq > 0)
            {
                bool caughtUp = false;
                foreach (var item in items.EnumerateArray())
                {
                    if (GSeq(GNode(item.TryGetProperty("seqId", out var seqValue) ? seqValue : default)) <= stopSeq)
                    {
                        caughtUp = true;
                        break;
                    }
                    rows.Add(GNode(item));
                }
                if (caughtUp) break;
            }
            else
            {
                foreach (var item in items.EnumerateArray()) rows.Add(GNode(item));
            }

            bool hasMore = data.TryGetProperty("hasMore", out var more) && GBool(GNode(more));
            if (!hasMore) break;
            nextSeq = ElemText(items[count - 1], "seqId");
            if (nextSeq.Length == 0) break;
            await Task.Delay(Random.Shared.Next(40, 100), ct).ConfigureAwait(false);
        }
        return rows;
    }

    private static async Task<List<string>> CharPoolTypes(string u8, string server, string host,
        CancellationToken ct)
    {
        try
        {
            JsonElement response = await HttpJsonClient.Json($"{host}/api/record/char/meta?{Query(u8, server)}", null, ct)
                .ConfigureAwait(false);
            if (response.TryGetProperty("data", out var data)
                && data.TryGetProperty("tabs", out var tabs)
                && tabs.ValueKind == JsonValueKind.Array)
            {
                var types = new List<string>();
                foreach (var tab in tabs.EnumerateArray())
                {
                    string poolType = ElemText(tab, "poolType").Trim();
                    if (poolType.Length > 0 && !types.Contains(poolType)) types.Add(poolType);
                }
                if (types.Count > 0) return types;
            }
        }
        catch
        {

        }
        return GachaData.FallbackCharPools.ToList();
    }

    private static async Task<List<JsonElement>> WeaponPools(string u8, string server, string host,
        CancellationToken ct)
    {
        try
        {
            JsonElement response = await HttpJsonClient.Json($"{host}/api/record/weapon/pool?{Query(u8, server)}", null, ct)
                .ConfigureAwait(false);
            if (response.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                return data.EnumerateArray().Select(item => item.Clone()).ToList();
            }
        }
        catch
        {

        }
        return new List<JsonElement>();
    }

    private static async Task<(JsonObject Char, JsonObject Weapon, JsonObject WeaponMeta)> FetchAllPools(
        string u8, string server, string host, int stopChar, int stopWeapon, CancellationToken ct)
    {
        Task<List<string>> typesTask = CharPoolTypes(u8, server, host, ct);
        Task<List<JsonElement>> weaponsTask = WeaponPools(u8, server, host, ct);
        await Task.WhenAll(typesTask, weaponsTask).ConfigureAwait(false);
        List<string> charTypes = await typesTask.ConfigureAwait(false);
        List<JsonElement> weaponList = await weaponsTask.ConfigureAwait(false);

        var charPools = new JsonObject();
        var weaponPools = new JsonObject();
        var weaponMeta = new JsonObject();
        var rerunIds = new List<string>();
        var jobs = new List<(string Family, string Key, Func<Task<JsonArray>> Run)>();

        foreach (string poolType in charTypes)
        {
            string captured = poolType;
            jobs.Add(("char", captured, () => FetchPages("/api/record/char", u8, server,
                new JsonObject { ["pool_type"] = captured }, host, stopChar, ct)));
        }
        foreach (var entry in weaponList)
        {
            string pid = ElemText(entry, "poolId").Trim();
            if (pid.Length == 0) continue;
            string poolType = ElemText(entry, "poolType").Trim();
            if (poolType.Length == 0) poolType = "normal";
            weaponMeta[pid] = poolType;
            if (poolType == "rerun")
            {
                rerunIds.Add(pid);
                continue;
            }
            string captured = pid;
            jobs.Add(("weapon", captured, () => FetchPages("/api/record/weapon", u8, server,
                new JsonObject { ["pool_id"] = captured }, host, stopWeapon, ct)));
        }
        if (rerunIds.Count > 0)
        {
            string joined = string.Join(",", rerunIds);
            jobs.Add(("rerun", joined, () => FetchPages("/api/record/weapon", u8, server,
                new JsonObject { ["pool_ids"] = joined }, host, stopWeapon, ct)));
        }

        var results = new ConcurrentBag<(string Family, string Key, JsonArray Rows)>();
        using var gate = new SemaphoreSlim(8);
        await Task.WhenAll(jobs.Select(async job =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            JsonArray rows;
            try
            {
                rows = await job.Run().ConfigureAwait(false);
            }
            catch
            {
                rows = new JsonArray();
            }
            finally
            {
                gate.Release();
            }
            results.Add((job.Family, job.Key, rows));
        })).ConfigureAwait(false);

        foreach (var (family, key, rows) in results)
        {
            if (family == "char")
            {
                charPools[key] = rows;
            }
            else if (family == "weapon")
            {
                weaponPools[key] = rows;
            }
            else
            {
                foreach (string pid in rerunIds)
                {
                    if (weaponPools[pid] is null) weaponPools[pid] = new JsonArray();
                }
                foreach (var item in rows)
                {
                    string pid = GText(item?["poolId"]).Trim();
                    Bucket(weaponPools, pid).Add(item?.DeepClone());
                }
            }
        }
        return (charPools, weaponPools, weaponMeta);
    }

    private static async Task<JsonObject> FetchPoolInfo(string server, string host,
        IEnumerable<string> poolIds, CancellationToken ct)
    {
        var info = new JsonObject();
        foreach (var (pid, entry) in GachaData.BakedPools()) info[pid] = entry.DeepClone();

        foreach (string pid in poolIds.Distinct(StringComparer.Ordinal).Take(MaxPoolInfo))
        {
            try
            {
                string query = $"lang=zh-cn&pool_id={Uri.EscapeDataString(pid)}&server_id={Uri.EscapeDataString(server)}";
                JsonElement response = await HttpJsonClient.Json($"{host}/api/content?{query}", null, ct).ConfigureAwait(false);
                if (ProviderUtil.GetInt(response, "code") != 0) continue;
                if (!response.TryGetProperty("data", out var data)) continue;
                if (!data.TryGetProperty("pool", out var pool) || pool.ValueKind != JsonValueKind.Object) continue;
                if (!pool.EnumerateObject().Any()) continue;

                JsonElement items = pool.TryGetProperty("all", out var all) && all.ValueKind == JsonValueKind.Array
                    ? all : default;
                string up6Name = ElemText(pool, "up6_name").Trim();
                bool isExtra = ElemText(pool, "pool_type").Trim() == "extra";
                var ids = new JsonArray();
                var limited = new JsonArray();
                if (items.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in items.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object) continue;
                        if (ElemText(item, "rarity") != "6") continue;
                        string name = ElemText(item, "name").Trim();
                        string id = ElemText(item, "id").Trim();
                        if (id.Length == 0) continue;
                        if (isExtra || name == up6Name) ids.Add(id);
                        if (isExtra && up6Name.Length > 0 && name == up6Name) limited.Add(id);
                    }
                }
                var entry = new JsonObject
                {
                    ["up6_ids"] = ids,
                    ["pool_name"] = ElemText(pool, "pool_name").Trim() is { Length: > 0 } poolName ? poolName : pid,
                    ["pool_type"] = ElemText(pool, "pool_type").Trim(),
                    ["online"] = true,
                };
                if (isExtra && up6Name.Length > 0 && !JsonNode.DeepEquals(limited, ids))
                {
                    entry["limited_up_ids"] = limited;
                }
                info[pid] = entry;
                await Task.Delay(Random.Shared.Next(120, 280), ct).ConfigureAwait(false);
            }
            catch
            {

            }
        }
        return info;
    }

    private static async Task<JsonObject> FetchRerunCounts(string u8, string server, string host,
        CancellationToken ct)
    {
        var output = new JsonObject { ["char"] = new JsonObject(), ["weapon"] = new JsonObject() };
        foreach (string kind in new[] { "char", "weapon" })
        {
            try
            {
                JsonElement response = await HttpJsonClient.Json($"{host}/api/record/{kind}/rerun-counts?{Query(u8, server)}",
                    null, ct).ConfigureAwait(false);
                if (!response.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) continue;
                var table = output[kind] as JsonObject ?? new JsonObject();
                foreach (var entry in data.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.Object) continue;
                    string pid = ElemText(entry, "poolId").Trim();
                    if (pid.Length == 0) continue;
                    if (!entry.TryGetProperty("totalPullCount", out var count)) continue;
                    if (count.ValueKind != JsonValueKind.Number || !count.TryGetDouble(out double value)) continue;
                    int current = GInt(table[pid]) ?? 0;
                    table[pid] = Math.Max(current, (int)value);
                }
                output[kind] = table;
            }
            catch
            {

            }
        }
        return output;
    }

    private static JsonObject MergePoolInfo(JsonObject? baseInfo)
    {
        var output = new JsonObject();
        if (baseInfo is not null)
        {
            foreach (var (key, value) in baseInfo) output[key] = value?.DeepClone();
        }
        foreach (var (pid, entry) in GachaData.BakedPools())
        {
            var current = output[pid] as JsonObject;
            bool currentHasUp = current?["up6_ids"] is JsonArray up && up.Count > 0;
            if (!currentHasUp)
            {
                output[pid] = entry.DeepClone();
                continue;
            }
            bool currentLimited = current?["limited_up_ids"] is JsonArray cur && cur.Count > 0;
            bool bakedLimited = GachaPoolTable.Pools.TryGetValue(pid, out var pool) && pool.LimitedUpIds is { Length: > 0 };
            if (bakedLimited && !currentLimited) output[pid] = entry.DeepClone();
        }
        return output;
    }

    private static TimeSpan ParseOffset(string text)
    {
        string value = (text ?? "").Trim();
        if (value.Length == 6 && (value[0] == '+' || value[0] == '-') && value[3] == ':'
            && int.TryParse(value.AsSpan(1, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out int hours)
            && int.TryParse(value.AsSpan(4, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out int minutes))
        {
            var span = new TimeSpan(hours, minutes, 0);
            return value[0] == '-' ? -span : span;
        }
        return TimeSpan.Zero;
    }

    private static string ToIso(JsonNode? milliseconds, string offset)
    {
        string text = GText(milliseconds).Trim();
        if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value)) return "";
        try
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(value)
                .ToOffset(ParseOffset(offset))
                .ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
        }
        catch
        {
            return "";
        }
    }

    private static string PityGroup(string kind, string poolType, string poolId)
    {
        if (kind == "char")
        {
            return poolType is "E_CharacterGachaPoolType_Special" or "E_CharacterGachaPoolType_Rerun"
                ? poolType : poolId;
        }
        return poolType == "rerun" ? "weapon-rerun" : poolId;
    }

    private static JsonObject BuildUgf(JsonObject credential, JsonObject? charPools, JsonObject? weaponPools,
        JsonObject? weaponMeta, string lang)
    {
        var records = new List<JsonObject>();

        void Push(string poolId, string poolType, string itemId, string name, string itemType,
            JsonNode? rarity, JsonNode? gachaTs, string seqId, JsonObject extra, string kind)
        {
            int? rarityValue = GInt(rarity);
            var extraOut = new JsonObject();
            foreach (var (key, value) in extra)
            {
                if (value is not null) extraOut[key] = value.DeepClone();
            }
            extraOut["pool_type"] = poolType;

            var record = new JsonObject
            {
                ["pool"] = poolId,
                ["time"] = ToIso(gachaTs, "+08:00"),
            };
            if (itemId.Length > 0) record["item_id"] = itemId;
            if (name.Length > 0) record["name"] = name;
            record["item_type"] = itemType;
            if (rarityValue is not null) record["rarity"] = rarityValue.Value;
            record["count"] = 1;
            record["pity_group"] = PityGroup(kind, poolType, poolId);
            if (seqId.Length > 0) record["id"] = seqId;
            record["x_endfield"] = extraOut;
            records.Add(record);
        }

        if (charPools is not null)
        {
            foreach (var (poolType, items) in charPools)
            {
                if (items is not JsonArray array) continue;
                foreach (var item in array)
                {
                    if (item is not JsonObject entry) continue;
                    if (GText(entry["kind"]).StartsWith("gift", StringComparison.Ordinal)) continue;
                    string nameText = GText(entry["nameText"]).Trim();
                    Push(
                        GText(entry["poolId"]).Trim(),
                        poolType,
                        GText(entry["charId"]).Trim(),
                        nameText.Length > 0 ? nameText : GText(entry["charName"]).Trim(),
                        "角色",
                        entry["rarity"]?.DeepClone(),
                        entry["gachaTs"]?.DeepClone(),
                        GText(entry["seqId"]).Trim(),
                        new JsonObject
                        {
                            ["is_free"] = GBool(entry["isFree"]),
                            ["is_new"] = GBool(entry["isNew"]),
                            ["pool_name"] = GText(entry["poolName"]).Trim() is { Length: > 0 } poolName
                                ? JsonValue.Create(poolName) : null,
                            ["pool_version"] = entry["poolVersion"]?.DeepClone(),
                        },
                        "char");
                }
            }
        }

        if (weaponPools is not null)
        {
            foreach (var (poolId, items) in weaponPools)
            {
                if (items is not JsonArray array) continue;
                string weaponType = weaponMeta?[poolId] is JsonNode node ? GText(node) : "normal";
                foreach (var item in array)
                {
                    if (item is not JsonObject entry) continue;
                    if (GText(entry["kind"]).StartsWith("gift", StringComparison.Ordinal)) continue;
                    string nameText = GText(entry["nameText"]).Trim();
                    Push(
                        GText(entry["poolId"]) is { Length: > 0 } itemPool ? itemPool.Trim() : poolId.Trim(),
                        weaponType,
                        GText(entry["weaponId"]).Trim(),
                        nameText.Length > 0 ? nameText : GText(entry["weaponName"]).Trim(),
                        "武器",
                        entry["rarity"]?.DeepClone(),
                        entry["gachaTs"]?.DeepClone(),
                        GText(entry["seqId"]).Trim(),
                        new JsonObject
                        {
                            ["is_new"] = GBool(entry["isNew"]),
                            ["weapon_type"] = GText(entry["weaponType"]).Trim() is { Length: > 0 } wt
                                ? JsonValue.Create(wt) : null,
                            ["pool_name"] = GText(entry["poolName"]).Trim() is { Length: > 0 } poolName
                                ? JsonValue.Create(poolName) : null,
                            ["pool_version"] = entry["poolVersion"]?.DeepClone(),
                        },
                        "weapon");
                }
            }
        }

        var sorted = records
            .OrderBy(r => GText(r["time"]), StringComparer.Ordinal)
            .ThenBy(r => GText(r["id"]), StringComparer.Ordinal)
            .ToList();

        string serverId = GText(credential["server_id"]);
        var account = new JsonObject
        {
            ["game"] = PackInfo.Id,
            ["uid"] = GText(credential["uid"]),
            ["server"] = serverId,
        };

        if (serverId == "1") account["timezone"] = "+08:00";
        account["lang"] = lang;
        account["records"] = GArray(sorted);

        return new JsonObject
        {
            ["format"] = "UGF",
            ["version"] = "1.3",
            ["exporter"] = new JsonObject
            {
                ["name"] = $"{PackInfo.Id}-provider",
                ["version"] = PackInfo.Version,
                ["exported_at"] = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
            },
            ["accounts"] = new JsonArray { account },
        };
    }

    private static int RecordCount(JsonObject ugf)
        => ugf["accounts"] is JsonArray accounts && accounts.Count > 0
           && accounts[0]?["records"] is JsonArray records ? records.Count : 0;

    public static async Task<object> Fetch(JsonObject p, CancellationToken ct)
    {
        string lang = FetchLang(p);
        string mode = ProviderUtil.Param(p, "mode").ToLowerInvariant();
        if (mode is not ("cache" or "incremental" or "full")) mode = "cache";
        string packId = ProviderUtil.Param(p, "pack_id");
        string key = CacheKey(p);

        if (mode == "cache")
        {
            var cache = LoadCache(packId, key) ?? LoadOnlyCache(packId);
            if (cache is null)
            {

                return new JsonObject { ["needs_sync"] = true };
            }
            var cred = CacheCredential(cache);
            var ugf = BuildUgf(cred, cache["char"] as JsonObject, cache["weapon"] as JsonObject,
                cache["weapon_meta"] as JsonObject, lang);
            return new JsonObject
            {
                ["ugf"] = ugf,
                ["summary"] = new JsonObject
                {
                    ["uid"] = GText(cred["uid"]),
                    ["server"] = GText(cred["server_id"]),
                    ["channel"] = GText(cred["channel"]),
                    ["nickname"] = GText(cred["nickname"]),
                    ["records"] = RecordCount(ugf),
                    ["provider"] = "cache",
                    ["source"] = "cache",
                    ["cached_at"] = GText(cache["updated"]),
                    ["pool_info"] = MergePoolInfo(cache["pool_info"] as JsonObject),
                    ["rerun_counts"] = cache["rerun_counts"]?.DeepClone() ?? new JsonObject(),
                },
            };
        }

        string directU8 = ProviderUtil.Param(p, "u8_token");
        string providerName = ProviderUtil.Param(p, "provider").ToLowerInvariant();
        if (providerName is not ("hypergryph" or "gryphline")) providerName = "hypergryph";
        JsonObject credential;
        string host;
        if (directU8.Length > 0)
        {
            string server = ProviderUtil.Param(p, "server_id");
            if (server.Length == 0) server = "1";
            string uid = ProviderUtil.Param(p, "uid");
            if (uid.Length == 0)
            {
                uid = await LauncherMethods.QueryUidFromU8(directU8, providerName, server, ct).ConfigureAwait(false);
                if (uid.Length == 0) uid = "local-log";
            }
            credential = new JsonObject
            {
                ["u8_token"] = directU8,
                ["uid"] = uid,
                ["server_id"] = server,
                ["channel"] = ProviderUtil.Param(p, "channel"),
                ["nickname"] = "",
            };
            host = providerName == "gryphline" ? WebviewGryphlineHost : WebviewHost;
        }
        else
        {
            credential = await LauncherMethods.ResolveCredential(ProviderUtil.Param(p, "credential", "token"), ct).ConfigureAwait(false);
            host = WebviewHost;
            providerName = "hypergryph";
        }
        string u8 = GText(credential["u8_token"]);
        string serverId = GText(credential["server_id"]);

        var cached = LoadCache(packId, key);
        int stopChar = cached is not null && mode == "incremental" ? GSeq(cached["max_seq_char"]) : 0;
        int stopWeapon = cached is not null && mode == "incremental" ? GSeq(cached["max_seq_weapon"]) : 0;
        var (charPools, weaponPools, weaponMeta) = await FetchAllPools(u8, serverId, host, stopChar, stopWeapon, ct)
            .ConfigureAwait(false);
        if (cached is not null && mode == "incremental")
        {
            charPools = MergePools(cached["char"] as JsonObject, charPools);
            weaponPools = MergePools(cached["weapon"] as JsonObject, weaponPools);
            if (weaponMeta.Count == 0) weaponMeta = cached["weapon_meta"] as JsonObject ?? new JsonObject();
        }

        var document = BuildUgf(credential, charPools, weaponPools, weaponMeta, lang);

        var poolIds = new List<string>();
        var seenPools = new HashSet<string>(StringComparer.Ordinal);
        if (document["accounts"] is JsonArray accounts && accounts.Count > 0
            && accounts[0]?["records"] is JsonArray records)
        {
            foreach (var record in records)
            {
                string pid = GText(record?["pool"]).Trim();
                if (pid.Length > 0 && seenPools.Add(pid)) poolIds.Add(pid);
            }
        }
        string withPoolInfo = p["with_pool_info"] is JsonNode node ? GText(node).Trim().ToLowerInvariant() : "true";
        bool wantPoolInfo = withPoolInfo is not ("false" or "0" or "no");
        var poolInfo = wantPoolInfo
            ? await FetchPoolInfo(serverId, host, poolIds, ct).ConfigureAwait(false)
            : new JsonObject();
        var rerunCounts = await FetchRerunCounts(u8, serverId, host, ct).ConfigureAwait(false);

        string updated = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
        SaveCache(packId, key, new JsonObject
        {
            ["version"] = CacheVersion,
            ["uid"] = GText(credential["uid"]),
            ["server"] = serverId,
            ["channel"] = GText(credential["channel"]),
            ["nickname"] = GText(credential["nickname"]),
            ["updated"] = updated,
            ["max_seq_char"] = MaxSeq(charPools),
            ["max_seq_weapon"] = MaxSeq(weaponPools),
            ["char"] = charPools,
            ["weapon"] = weaponPools,
            ["weapon_meta"] = weaponMeta,
            ["pool_info"] = poolInfo,
            ["rerun_counts"] = rerunCounts,
        });

        return new JsonObject
        {
            ["ugf"] = document,
            ["summary"] = new JsonObject
            {
                ["uid"] = GText(credential["uid"]),
                ["server"] = serverId,
                ["channel"] = GText(credential["channel"]),
                ["nickname"] = GText(credential["nickname"]),
                ["records"] = RecordCount(document),
                ["provider"] = providerName,
                ["source"] = mode,
                ["cached_at"] = updated,

                ["pool_info"] = poolInfo?.DeepClone(),
                ["rerun_counts"] = rerunCounts?.DeepClone(),
            },
        };
    }

    public static Task<object> GachaStats(JsonObject p, CancellationToken ct)
    {
        if (p["ugf"] is not JsonObject ugf || ugf["accounts"] is not JsonArray accounts || accounts.Count == 0)
        {
            throw new InvalidOperationException(GachaData.T("p.err.noStats"));
        }
        string source = ProviderUtil.Param(p, "source");
        var model = GachaCalc.Analyze(ugf, p["pool_info"] as JsonObject, p["rerun_counts"] as JsonObject,
            source.Length > 0 ? source : "live");
        return Task.FromResult<object>(new JsonObject { ["model"] = model });
    }

    private static JsonObject GachaSync(string server)
    {
        string code = (server ?? "").Trim().ToUpperInvariant();
        if (code is "CN" or "BILI") return new JsonObject { ["log"] = false };
        return new JsonObject
        {
            ["log"] = true,
            ["paste"] = new JsonObject
            {
                ["label"] = ProviderData.T("p.gacha.pasteLabel"),
                ["help"] = ProviderData.T("p.gacha.pasteHelp"),
                ["placeholder"] = ProviderData.T("p.gacha.pastePlaceholder"),
            },
        };
    }

    private static async Task<Dictionary<string, Dictionary<string, string>>?> EnsureLiveNames(
        JsonObject ugf, JsonObject p, bool allowDownload, CancellationToken ct)
    {
        string packId = ProviderUtil.Param(p, "pack_id");
        if (packId.Length == 0) return null;
        try
        {
            var (_, rows) = GachaCalc.Normalize(ugf);
            var names = rows.Select(r => r.Name.Trim()).Where(n => n.Length > 0)
                .ToHashSet(StringComparer.Ordinal);
            var missing = names.Where(n => !GachaData.HasBakedName(n)).ToHashSet(StringComparer.Ordinal);
            return await GachaWiki.LiveIntlNames(packId, missing, allowDownload, ct).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    public static async Task<object> GachaModel(JsonObject p, CancellationToken ct)
    {
        string credential = ProviderUtil.Param(p, "credential", "token");
        string u8 = ProviderUtil.Param(p, "u8_token");
        string mode = ProviderUtil.Param(p, "mode").ToLowerInvariant();
        string lang = ProviderUtil.Param(p, "lang").Trim();
        if (lang.Length == 0) lang = "zh-cn";
        string dataDir = ProviderUtil.Param(p, "data_dir");
        var sync = GachaSync(ProviderUtil.Param(p, "server"));

        async Task<JsonObject> PayloadAsync(JsonObject fetched, string source, int channels, bool allowIcons)
        {
            var summary = fetched["summary"] as JsonObject ?? new JsonObject();
            var ugf = fetched["ugf"] as JsonObject ?? new JsonObject();
            var extraNames = await EnsureLiveNames(ugf, p, allowIcons, ct).ConfigureAwait(false);
            var icons = dataDir.Length == 0 ? null : new GachaIcons(dataDir, allowIcons);
            var model = await GachaCalc.WinUiModelAsync(
                ugf,
                summary["pool_info"] as JsonObject,
                false,
                GText(summary["uid"]),
                icons,
                lang,
                summary["rerun_counts"] as JsonObject,
                extraNames,
                ct).ConfigureAwait(false);
            model["source"] = source.Length > 0 ? source : GText(summary["source"]);
            model["cachedAt"] = GText(summary["cached_at"]);
            model["languages"] = GachaData.AvailableLanguages();
            model["sync"] = sync;
            if (channels > 1) model["channels"] = channels;
            return model;
        }

        if (mode == "cache")
        {
            JsonObject cached;
            try
            {
                cached = (JsonObject)await Fetch(p, ct).ConfigureAwait(false);
            }
            catch
            {
                cached = new JsonObject { ["needs_sync"] = true };
            }
            if (GBool(cached["needs_sync"]))
            {
                var hint = GachaData.HintsFor(lang);
                return new JsonObject
                {
                    ["needsSync"] = true,
                    ["syncHint"] = hint["needs_sync"],
                    ["sync"] = sync,
                    ["account"] = new JsonObject { ["uid"] = "", ["display"] = "", ["subtitle"] = "" },
                    ["pools"] = new JsonArray(),
                    ["items"] = new JsonArray(),
                };
            }
            return await PayloadAsync(cached, "", 0, false).ConfigureAwait(false);
        }

        if (credential.Length == 0 && u8.Length == 0)
        {
            string demo = ProviderUtil.Param(p, "demo").ToLowerInvariant();
            if (demo is "1" or "true" or "yes")
            {
                var model = await GachaCalc.WinUiModelAsync(GachaCalc.DemoUgf(), GachaCalc.DemoPoolInfo(),
                    true, "10000001", null, lang, null, null, ct).ConfigureAwait(false);
                model["languages"] = GachaData.AvailableLanguages();
                model["sync"] = sync;
                return model;
            }
            var hint = GachaData.HintsFor(lang);
            return new JsonObject
            {
                ["authRequired"] = true,
                ["authHint"] = hint["auth"],
                ["sync"] = sync,
                ["account"] = new JsonObject { ["uid"] = "", ["display"] = "", ["subtitle"] = "" },
                ["pools"] = new JsonArray(),
                ["items"] = new JsonArray(),
            };
        }

        var channels = new List<(string Key, string Label, JsonObject Params)>();
        if (credential.Length > 0)
        {
            var withoutU8 = new JsonObject();
            foreach (var (name, value) in p)
            {
                if (name != "u8_token") withoutU8[name] = value?.DeepClone();
            }
            channels.Add(("community", ProviderData.T("p.channel.community"), withoutU8));
        }
        if (u8.Length > 0)
        {
            var logParams = new JsonObject();
            foreach (var (name, value) in p) logParams[name] = value?.DeepClone();
            logParams["credential"] = "";
            logParams["token"] = "";
            channels.Add(("log", ProviderData.T("p.channel.log"), logParams));
        }

        JsonObject? fetched = null;
        string source = "";
        var reasons = new List<string>();
        foreach (var (key, label, channelParams) in channels)
        {
            JsonObject data;
            try
            {
                data = (JsonObject)await Fetch(channelParams, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                reasons.Add(ProviderData.T("p.reasonItem", label, ex.Message));
                continue;
            }
            bool hasRecords = data["ugf"] is JsonObject ugf && RecordCount(ugf) > 0;
            if (fetched is null || hasRecords)
            {
                fetched = data;
                source = key;
            }
            if (hasRecords) break;
        }

        if (fetched is null)
        {
            throw new InvalidOperationException(
                ProviderData.T("p.err.bothChannels", string.Join(ProviderData.T("p.joiner"), reasons)));
        }
        return await PayloadAsync(fetched, source, channels.Count, true).ConfigureAwait(false);
    }

    public static Task<object> GachaExport(JsonObject p, CancellationToken ct)
    {
        string packId = ProviderUtil.Param(p, "pack_id");
        var cache = LoadCache(packId, CacheKey(p)) ?? LoadOnlyCache(packId);
        if (cache is null) throw new InvalidOperationException(GachaData.T("p.err.gachaExportEmpty"));
        var credential = CacheCredential(cache);
        var ugf = BuildUgf(credential, cache["char"] as JsonObject, cache["weapon"] as JsonObject,
            cache["weapon_meta"] as JsonObject, FetchLang(p));
        return Task.FromResult<object>(new JsonObject
        {
            ["records"] = RecordCount(ugf),
            ["uid"] = GText(credential["uid"]),
            ["ugf"] = ugf,
        });
    }

    private static string IsoToMs(string text)
    {
        string value = (text ?? "").Trim().Replace("Z", "+00:00");
        if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsed))
        {
            return "";
        }
        return parsed.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
    }

    private static (JsonObject Char, JsonObject Weapon, JsonObject Meta) UgfToPools(List<JsonObject> records)
    {
        var charPools = new JsonObject();
        var weaponPools = new JsonObject();
        var meta = new JsonObject();
        foreach (var record in records)
        {
            var extra = record["x_endfield"] as JsonObject ?? new JsonObject();
            string poolType = GText(extra["pool_type"]).Trim();
            string itemType = GText(record["item_type"]);
            if (poolType.Length == 0)
            {
                poolType = itemType.Contains("角色", StringComparison.Ordinal)
                           || itemType.ToLowerInvariant().Contains("char", StringComparison.Ordinal)
                    ? "E_CharacterGachaPoolType_Basic" : "normal";
            }
            var entry = new JsonObject
            {
                ["seqId"] = GText(record["id"]).Trim(),
                ["poolId"] = GText(record["pool"]).Trim(),
                ["nameText"] = GText(record["name"]).Trim(),
                ["rarity"] = record["rarity"]?.DeepClone(),
                ["gachaTs"] = IsoToMs(GText(record["time"])),
                ["poolName"] = GText(extra["pool_name"]).Trim(),
                ["poolVersion"] = extra["pool_version"]?.DeepClone() ?? JsonValue.Create(""),
                ["isNew"] = GBool(extra["is_new"]),
                ["kind"] = "",
            };
            if (poolType.StartsWith("E_CharacterGachaPoolType", StringComparison.Ordinal))
            {
                entry["charId"] = GText(record["item_id"]).Trim();
                entry["isFree"] = GBool(extra["is_free"]);
                Bucket(charPools, poolType).Add(entry);
            }
            else
            {
                entry["weaponId"] = GText(record["item_id"]).Trim();
                entry["weaponType"] = GText(extra["weapon_type"]).Trim();
                string pid = GText(entry["poolId"]).Trim();
                if (pid.Length > 0)
                {
                    Bucket(weaponPools, pid).Add(entry);
                    meta[pid] = poolType.Length > 0 ? poolType : "normal";
                }
            }
        }
        return (charPools, weaponPools, meta);
    }

    private static int SumLengths(JsonObject? pools)
    {
        if (pools is null) return 0;
        int total = 0;
        foreach (var (_, items) in pools)
        {
            if (items is JsonArray array) total += array.Count;
        }
        return total;
    }

    public static Task<object> GachaImport(JsonObject p, CancellationToken ct)
    {
        string packId = ProviderUtil.Param(p, "pack_id");
        string key = CacheKey(p);
        if (key.Length == 0) throw new InvalidOperationException(GachaData.T("p.err.gachaNoKey"));

        JsonNode? raw = p["ugf"];
        if (raw is JsonValue value && value.GetValueKind() == JsonValueKind.String)
        {
            try
            {
                raw = JsonNode.Parse(value.GetValue<string>());
            }
            catch
            {
                throw new InvalidOperationException(GachaData.T("p.err.gachaImportBad"));
            }
        }
        var doc = raw as JsonObject;
        var account = doc?["accounts"] is JsonArray accounts
            ? accounts.OfType<JsonObject>().FirstOrDefault() : null;
        var records = account?["records"] is JsonArray rawRecords
            ? rawRecords.OfType<JsonObject>().ToList() : new List<JsonObject>();
        if (records.Count == 0) throw new InvalidOperationException(GachaData.T("p.err.gachaImportEmpty"));

        string uid = GText(account?["uid"]).Trim();
        var cache = LoadCache(packId, key) ?? new JsonObject();
        string cacheUid = GText(cache["uid"]);
        if (cacheUid.Length > 0 && uid.Length > 0 && cacheUid != uid)
        {
            throw new InvalidOperationException(GachaData.T("p.err.gachaUidMismatch", uid, cacheUid));
        }

        var (charPools, weaponPools, weaponMeta) = UgfToPools(records);
        var mergedChar = MergePools(cache["char"] as JsonObject, charPools);
        var mergedWeapon = MergePools(cache["weapon"] as JsonObject, weaponPools);
        int total = SumLengths(mergedChar) + SumLengths(mergedWeapon);
        int oldTotal = SumLengths(cache["char"] as JsonObject) + SumLengths(cache["weapon"] as JsonObject);

        var mergedMeta = new JsonObject();
        if (cache["weapon_meta"] is JsonObject cachedMeta)
        {
            foreach (var (name, node) in cachedMeta) mergedMeta[name] = node?.DeepClone();
        }
        foreach (var (name, node) in weaponMeta) mergedMeta[name] = node?.DeepClone();

        var saved = new JsonObject();
        foreach (var (name, node) in cache) saved[name] = node?.DeepClone();
        saved["version"] = CacheVersion;
        saved["uid"] = uid.Length > 0 ? uid : cacheUid;
        saved["server"] = GText(account?["server"]) is { Length: > 0 } server ? server : GText(cache["server"]) is { Length: > 0 } cachedServer ? cachedServer : "1";
        saved["updated"] = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
        saved["max_seq_char"] = MaxSeq(mergedChar);
        saved["max_seq_weapon"] = MaxSeq(mergedWeapon);
        saved["char"] = mergedChar;
        saved["weapon"] = mergedWeapon;
        saved["weapon_meta"] = mergedMeta;
        SaveCache(packId, key, saved);

        int added = total - oldTotal;
        return Task.FromResult<object>(new JsonObject
        {
            ["added"] = added,
            ["records"] = total,
            ["message"] = GachaData.T("p.ok.gachaImport", added, total),
        });
    }
}
