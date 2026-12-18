using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;

namespace Endfield.Plugin;

public static partial class SklandMethods
{
    private const string IndieHardPath = "/web/v1/game/endfield/card/indie-hard";
    private static readonly string[] RomanNumerals =
        ["I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X", "XI", "XII"];

    private static (string ItemId, string Url) ManifestEntry(string charId)
    {
        CatalogEntry? entry = WikiCatalog.Operators.TryGetValue(charId, out var found) ? found : null;
        return entry is null ? ("", "") : (entry.ItemId, entry.Url);
    }

    private static async Task<string> DownloadImage(string url, string dest, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(url)) return "";
        try
        {
            if (File.Exists(dest) && new FileInfo(dest).Length > 0) return dest;
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");
            using var rsp = await HttpJsonClient.Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!rsp.IsSuccessStatusCode) return "";
            byte[] bytes = await rsp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (bytes.Length == 0) return "";
            string? dir = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            await File.WriteAllBytesAsync(dest, bytes, ct).ConfigureAwait(false);
            return dest;
        }
        catch { return ""; }
    }

    private static async Task EncodePng(string dest, uint width, uint height, byte[] pixels)
    {
        string? dir = Path.GetDirectoryName(dest);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var buffer = new MemoryStream();
        using (var stream = buffer.AsRandomAccessStream())
        {
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
                width, height, 96, 96, pixels);
            await encoder.FlushAsync();
        }
        await File.WriteAllBytesAsync(dest, buffer.ToArray());
    }

    private static async Task<string> KeyBlack(string src, string dst, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(src)) return "";
        if (File.Exists(dst) && new FileInfo(dst).Length > 0) return dst;
        try
        {
            byte[] bytes = await File.ReadAllBytesAsync(src, ct).ConfigureAwait(false);
            using var stream = new MemoryStream(bytes).AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
                new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation,
                ColorManagementMode.DoNotColorManage);
            byte[] px = data.DetachPixelData();
            for (int i = 0; i < px.Length; i += 4)
            {
                int lum = Math.Max(px[i + 2], Math.Max(px[i + 1], px[i]));
                if (lum <= 10) px[i + 3] = 0;
                else if (lum < 30) px[i + 3] = (byte)(px[i + 3] * (lum - 10) / 20);
            }
            await EncodePng(dst, decoder.PixelWidth, decoder.PixelHeight, px);
            return dst;
        }
        catch { return src; }
    }

    private static async Task<string> CropPortrait(string src, string dst, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(src)) return "";
        if (File.Exists(dst) && new FileInfo(dst).Length > 0) return dst;
        try
        {
            byte[] bytes = await File.ReadAllBytesAsync(src, ct).ConfigureAwait(false);
            using var stream = new MemoryStream(bytes).AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(stream);
            uint w = decoder.PixelWidth, h = decoder.PixelHeight;
            uint tw = Math.Min(w, (uint)Math.Max(1, Math.Round(h * 72.0 / 160.0)));
            uint left = (uint)Math.Round((w - tw) * 0.5);
            long longest = Math.Max(tw, h);
            double scale = longest > 360 ? 360.0 / longest : 1.0;
            uint sw = (uint)Math.Max(1, Math.Round(tw * scale));
            uint sh = (uint)Math.Max(1, Math.Round(h * scale));
            var transform = new BitmapTransform
            {
                Bounds = new BitmapBounds { X = left, Y = 0, Width = tw, Height = h },
                ScaledWidth = sw,
                ScaledHeight = sh,
                InterpolationMode = BitmapInterpolationMode.Fant,
            };
            var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
                transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            await EncodePng(dst, sw, sh, data.DetachPixelData());
            return dst;
        }
        catch { return src; }
    }

    private static string FmtTime(JsonElement sec)
    {
        long n = LongOf(sec);
        return n <= 0 ? "" : $"{n / 60}:{n % 60:00}";
    }

    private static string Roman(int n) => n >= 1 && n <= RomanNumerals.Length ? RomanNumerals[n - 1] : n.ToString();

    private static async Task<JsonObject?> MonumentRecord(JsonElement d, string baseName,
        string imgDir, CancellationToken ct)
    {
        if (!Bool(SkProp(d, "isPass"))) return null;
        JsonElement best = SkProp(d, "bestRecord");
        if (!HasObject(best)) return null;

        var units = new JsonArray();
        foreach (JsonElement c in AsArray(SkProp(best, "chars")))
        {
            string cid = Scalar(SkProp(c, "charId"));
            (string manifestItemId, string url) = ManifestEntry(cid);
            string itemId = manifestItemId.Length > 0 ? manifestItemId : cid;
            string portrait = "";
            if (url.Length > 0)
            {
                string raw = await DownloadImage(url, Path.Combine(imgDir, "covers", itemId + ".png"), ct).ConfigureAwait(false);
                portrait = await CropPortrait(raw, Path.Combine(imgDir, "portraits", itemId + ".png"), ct).ConfigureAwait(false);
            }
            int p = Num(SkProp(c, "potentialLevel"));
            units.Add(new JsonObject
            {
                ["portrait"] = portrait,
                ["url"] = ProviderUtil.GetString(c, "avatarUrl"),
                ["level"] = Num(SkProp(c, "level")),
                ["badge"] = p > 0 && p <= 5 ? $"assets/crisis/potential_{p}.png" : "",
            });
        }

        JsonElement enemy = AsArray(SkProp(d, "enemies")).FirstOrDefault();
        string eurl = ProviderUtil.GetString(enemy, "imageUrl");
        string rawBoard = eurl.Length > 0
            ? await DownloadImage(eurl, Path.Combine(imgDir, "enemies", baseName + ".raw.png"), ct).ConfigureAwait(false) : "";
        string board = rawBoard.Length > 0
            ? await KeyBlack(rawBoard, Path.Combine(imgDir, "enemies", baseName + ".png"), ct).ConfigureAwait(false) : "";

        return new JsonObject
        {
            ["time"] = FmtTime(SkProp(best, "passTs")),
            ["units"] = units,
            ["board"] = new JsonObject
            {
                ["img"] = board,
                ["url"] = eurl,
                ["level"] = Num(SkProp(enemy, "level")),
            },
            ["traits"] = new JsonObject
            {
                ["name"] = ProviderUtil.GetString(d, "name"),
                ["recLevel"] = Num(SkProp(d, "recommendLevel")),
                ["desc"] = ProviderUtil.GetString(d, "desc"),
                ["runs"] = FeatureRuns(ProviderUtil.GetString(d, "feature")),
            },
        };
    }

    private static async Task<JsonObject> LadderPreview(JsonElement dg, string stageName,
        string imgDir, CancellationToken ct)
    {
        JsonElement first = AsArray(SkProp(dg, "dungeons")).FirstOrDefault();
        JsonElement enemy = AsArray(SkProp(first, "enemies")).FirstOrDefault();
        string eurl = ProviderUtil.GetString(enemy, "imageUrl");
        string raw = eurl.Length > 0
            ? await DownloadImage(eurl, Path.Combine(imgDir, "enemies", stageName + "_P.raw.png"), ct).ConfigureAwait(false) : "";
        string board = raw.Length > 0
            ? await KeyBlack(raw, Path.Combine(imgDir, "enemies", stageName + "_P.png"), ct).ConfigureAwait(false) : "";
        return new JsonObject
        {
            ["board"] = new JsonObject
            {
                ["img"] = board,
                ["url"] = eurl,
                ["level"] = Num(SkProp(enemy, "level")),
            },
            ["traits"] = new JsonObject
            {
                ["name"] = ProviderUtil.GetString(enemy, "name"),
                ["recLevel"] = Num(SkProp(first, "recommendLevel")),
                ["desc"] = ProviderUtil.GetString(first, "desc"),
                ["runs"] = FeatureRuns(ProviderUtil.GetString(first, "feature")),
            },
        };
    }

    private static async Task<JsonObject> LadderStage(JsonElement dg, string stageName,
        string imgDir, CancellationToken ct)
    {
        var keySet = new HashSet<int>(AsArray(SkProp(dg, "keyDifficultyLevels")).Select(x => Num(x)));
        var levels = new List<JsonObject>();
        foreach (JsonElement dn in AsArray(SkProp(dg, "dungeons")))
        {
            int lv = Num(SkProp(dn, "difficultyLevel"));
            if (lv == 0) lv = levels.Count + 1;
            levels.Add(new JsonObject
            {
                ["lv"] = lv,
                ["label"] = Roman(lv),
                ["key"] = keySet.Contains(lv),
                ["pass"] = Bool(SkProp(dn, "isPass")),
                ["locked"] = !Bool(SkProp(dn, "isUnlocked")),
                ["record"] = await MonumentRecord(dn, $"{stageName}_L{lv}", imgDir, ct).ConfigureAwait(false),
            });
        }
        levels = levels.OrderBy(x => x["lv"]!.GetValue<int>()).ToList();
        foreach (var level in levels) level.Remove("lv");

        JsonObject? pick = levels.LastOrDefault(x => x["pass"]!.GetValue<bool>())
            ?? levels.FirstOrDefault(x => !x["locked"]!.GetValue<bool>())
            ?? levels.FirstOrDefault();
        if (pick is not null) pick["default"] = true;

        return new JsonObject
        {
            ["name"] = stageName,
            ["levels"] = new JsonArray(levels.Cast<JsonNode?>().ToArray()),
            ["preview"] = await LadderPreview(dg, stageName, imgDir, ct).ConfigureAwait(false),
        };
    }

    private static async Task<(bool Plated, string Name, string Icon, string Url)> Medal(
        JsonElement group, string imgDir, string seriesName, string credFp, CancellationToken ct)
    {
        JsonElement ach = SkProp(group, "achieve");
        JsonElement data = SkProp(ach, "achievementData");
        bool plated = Bool(SkProp(ach, "isPlated"));
        int level = Num(SkProp(ach, "level"));
        string url = plated ? ProviderUtil.GetString(data, "platedIcon")
            : level >= 3 ? ProviderUtil.GetString(data, "reforge3Icon")
            : level >= 2 ? ProviderUtil.GetString(data, "reforge2Icon") : "";
        if (url.Length == 0) url = ProviderUtil.GetString(data, "initIcon");
        string dest = Path.Combine(imgDir, "medals", credFp.Length > 0 ? credFp : "shared", seriesName + ".png");
        string icon = await DownloadImage(url, dest, ct).ConfigureAwait(false);
        if (icon.Length == 0) icon = "assets/monument/hex.png";
        return (plated, ProviderUtil.GetString(data, "name"), icon, url);
    }

    private static async Task<JsonObject> BuildMonumentModel(string token, string dataDir, CancellationToken ct)
    {
        var client = new SklandClient(HttpJsonClient.Http, token);
        var (cred, secret) = await client.Login(token, ct).ConfigureAwait(false);
        var (query, _, _) = await client.BindingQuery(cred, secret, ct).ConfigureAwait(false);
        JsonElement resp = await client.SignedGet(IndieHardPath, query, cred, secret, ct).ConfigureAwait(false);
        JsonElement ih = SkProp(resp, "indieHard");
        JsonElement groups = SkProp(ih, "indieHardGroups");
        string imgDir = Path.Combine(dataDir, "monument");
        string credFp = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant()[..8];

        var series = new JsonArray();
        foreach (JsonElement g in AsArray(groups))
        {
            string name = ProviderUtil.GetString(g, "name");
            string poster = await DownloadImage(ProviderUtil.GetString(g, "pic"),
                Path.Combine(imgDir, "posters", name + ".png"), ct).ConfigureAwait(false);
            JsonElement pairs = SkProp(g, "dungeonGroups");
            bool ladder = ProviderUtil.GetString(g, "seriesType").EndsWith("STAGE_LADDER", StringComparison.Ordinal);
            var segments = new JsonArray();
            var stages = new JsonArray();

            if (ladder)
            {
                foreach (JsonElement dg in AsArray(pairs))
                {
                    JsonObject stage = await LadderStage(dg, ProviderUtil.GetString(dg, "name"), imgDir, ct).ConfigureAwait(false);
                    stages.Add(stage);
                    var levels = (JsonArray)stage["levels"]!;
                    var passes = new JsonArray();
                    foreach (JsonNode? lv in levels)
                    {
                        passes.Add(((JsonObject)lv!)["pass"]!.GetValue<bool>());
                    }
                    bool any = passes.Any(x => x!.GetValue<bool>());
                    bool all = passes.Count > 0 && passes.All(x => x!.GetValue<bool>());

                    string top = "";
                    for (int li = levels.Count - 1; li >= 0; li--)
                    {
                        if (((JsonObject)levels[li]!)["pass"]!.GetValue<bool>())
                        {
                            top = ((JsonObject)levels[li]!)["label"]?.GetValue<string>() ?? "";
                            break;
                        }
                    }
                    segments.Add(all ? new JsonObject { ["mark"] = "check", ["tone"] = "accent", ["label"] = top }
                        : any ? new JsonObject { ["mark"] = "checkDim", ["tone"] = "dim", ["label"] = top }
                        : new JsonObject { ["mark"] = "none", ["tone"] = "track", ["label"] = "" });
                }
            }
            else
            {
                foreach (JsonElement dg in AsArray(pairs))
                {
                    JsonElement normal = SkProp(dg, "normalDungeon"), hard = SkProp(dg, "hardDungeon");
                    bool npass = Bool(SkProp(normal, "isPass")), hpass = Bool(SkProp(hard, "isPass"));
                    segments.Add(hpass ? new JsonObject { ["mark"] = "check", ["tone"] = "accent" }
                        : npass ? new JsonObject { ["mark"] = "checkDim", ["tone"] = "dim" }
                        : new JsonObject { ["mark"] = "none", ["tone"] = "track" });
                    string stageName = ProviderUtil.GetString(normal, "name");
                    if (stageName.Length == 0) stageName = ProviderUtil.GetString(hard, "name");
                    stages.Add(new JsonObject
                    {
                        ["name"] = stageName,
                        ["records"] = new JsonObject
                        {
                            ["off"] = await MonumentRecord(normal, stageName + "_N", imgDir, ct).ConfigureAwait(false),
                            ["on"] = await MonumentRecord(hard, stageName + "_H", imgDir, ct).ConfigureAwait(false),
                        },
                    });
                }
            }

            var (plated, medalName, medalIcon, medalUrl) = await Medal(g, imgDir, name, credFp, ct).ConfigureAwait(false);
            if (medalName.Length == 0 && !ladder)
            {
                plated = AsArray(pairs).Any() && AsArray(pairs).All(dg =>
                    Bool(SkProp(SkProp(dg, "normalDungeon"), "isPass")) && Bool(SkProp(SkProp(dg, "hardDungeon"), "isPass")));
            }
            series.Add(new JsonObject
            {
                ["name"] = name,
                ["poster"] = poster,
                ["posterUrl"] = ProviderUtil.GetString(g, "pic"),
                ["type"] = ladder ? "ladder" : "pair",
                ["plating"] = new JsonObject
                {
                    ["plated"] = plated,
                    ["label"] = ProviderData.T("k.mon.plateName") + ProviderData.T(plated ? "k.mon.plated" : "k.mon.unplated"),
                    ["name"] = medalName,
                    ["icon"] = medalIcon,
                    ["iconUrl"] = medalUrl,
                },
                ["segments"] = segments,
                ["stages"] = stages,
            });
        }

        return new JsonObject
        {
            ["title"] = ProviderData.T("k.mon.title"),
            ["modes"] = new JsonArray
            {
                new JsonObject { ["key"] = "on", ["label"] = "On" },
                new JsonObject { ["key"] = "off", ["label"] = "Off", ["default"] = true },
            },
            ["modeIcon"] = "assets/monument/crest-Nl.png",
            ["series"] = series,
            ["strings"] = new JsonObject
            {
                ["back"] = ProviderData.T("k.mon.back"),
                ["time"] = ProviderData.T("k.mon.time"),
                ["bestRecord"] = ProviderData.T("k.mon.bestRecord"),
                ["desc"] = ProviderData.T("k.mon.desc"),
                ["traits"] = ProviderData.T("k.mon.traits"),
                ["recLevel"] = ProviderData.T("k.mon.recLevel"),
                ["noRecord"] = ProviderData.T("k.mon.noRecord"),

                ["noInfo"] = "NO INFO",
            },
        };
    }

    public static async Task<JsonObject> MonumentModel(JsonObject p, CancellationToken ct)
    {
        string token = ProviderUtil.Param(p, "credential", "token");
        if (token.Length == 0) return new JsonObject { ["error"] = ProviderData.T("p.err.modelNoCred") };
        if (CommunityIsWip(p)) return new JsonObject { ["error"] = ProviderData.T("p.panel.wipGl") };
        try
        {
            JsonObject model = await BuildMonumentModel(token, ProviderUtil.Param(p, "data_dir"), ct).ConfigureAwait(false);
            model["error"] = null;
            return model;
        }
        catch (SklandClient.SklandException ex)
        {
            return new JsonObject { ["error"] = ex.Message, ["modes"] = new JsonArray(), ["series"] = new JsonArray() };
        }
        catch (Exception ex)
        {
            return new JsonObject
            {
                ["error"] = $"{ex.GetType().Name}: {ex.Message}",
                ["modes"] = new JsonArray(),
                ["series"] = new JsonArray(),
            };
        }
    }

    private static string EchoRating(JsonElement stars, bool allPlus)
    {
        int n = Math.Clamp(Num(stars), 0, 9);
        string tier = n == 9 && allPlus ? "sPlus" : n switch
        {
            >= 9 => "s", >= 7 => "a", >= 5 => "b", >= 3 => "c", >= 1 => "d", _ => "empty",
        };
        return $"assets/echoes/rating/{tier}.png";
    }

    private static string EchoTime(JsonElement sec)
    {
        long n = LongOf(sec);
        if (n <= 0) return "";
        return n >= 60 ? ProviderData.T("p.time.minSec", n / 60, n % 60) : ProviderData.T("p.time.sec", n);
    }

    private static string EchoDate(JsonElement ts)
    {
        string s = Ts(ts);
        if (s.Length == 0) return "";
        string[] parts = s.Split(' ', 2);
        return parts.Length == 2 ? parts[0].Replace('-', '/') + "-" + parts[1] : s;
    }

    private static string EchoShort(JsonElement ts)
    {
        string s = Ts(ts);
        if (s.Length == 0) return "—";
        return s.Length >= 5 ? s[5..] : s;
    }

    private static async Task<JsonObject?> EchoRecord(JsonElement d, string imgDir, CancellationToken ct)
    {
        if (!Bool(SkProp(d, "isPass"))) return null;
        JsonElement best = SkProp(d, "bestRecord");
        if (!HasObject(best)) return null;

        var units = new JsonArray();
        foreach (JsonElement c in AsArray(SkProp(best, "chars")))
        {
            string cid = Scalar(SkProp(c, "charId"));
            (string manifestItemId, string url) = ManifestEntry(cid);
            string itemId = manifestItemId.Length > 0 ? manifestItemId : cid;
            string portrait = url.Length > 0
                ? await DownloadImage(url, Path.Combine(imgDir, "avatars", itemId + ".png"), ct).ConfigureAwait(false) : "";
            int pot = Num(SkProp(c, "potentialLevel"));
            units.Add(new JsonObject
            {
                ["portrait"] = portrait,
                ["url"] = url,
                ["level"] = Num(SkProp(c, "level")),
                ["badge"] = pot > 0 && pot <= 5 ? $"assets/crisis/potential_{pot}.png" : "",
            });
        }

        JsonElement ts = SkProp(best, "ts");
        if (ts.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) ts = SkProp(d, "firstPassTs");
        return new JsonObject
        {
            ["date"] = EchoDate(ts),
            ["time"] = EchoTime(SkProp(best, "passTs")),
            ["units"] = units,
        };
    }

    private static async Task<JsonObject> BuildEchoesModel(string token, string dataDir, CancellationToken ct)
    {
        var client = new SklandClient(HttpJsonClient.Http, token);
        var (cred, secret) = await client.Login(token, ct).ConfigureAwait(false);
        var (query, _, _) = await client.BindingQuery(cred, secret, ct).ConfigureAwait(false);
        JsonElement resp = await client.SignedGet("/api/v1/game/endfield/card/war-echoes", query, cred, secret, ct)
            .ConfigureAwait(false);
        JsonElement war = SkProp(resp, "warEchoes");
        JsonElement seasons = SkProp(war, "seasons");
        string imgDir = Path.Combine(dataDir, "echoes");
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        bool InPeriod(JsonElement item)
        {
            string start = Scalar(SkProp(item, "startTs")), end = Scalar(SkProp(item, "endTs"));
            return long.TryParse(start, out long s) && long.TryParse(end, out long e) && s <= now && now <= e;
        }

        string PickCurrent(IEnumerable<JsonElement> items)
        {
            var list = items.ToList();
            foreach (JsonElement it in list)
            {
                if (InPeriod(it))
                {
                    string id = ProviderUtil.GetString(it, "id");
                    if (id.Length > 0) return id;
                }
            }
            if (list.Count == 0) return "";
            long firstStart = LongOf(SkProp(list[0], "startTs"));
            JsonElement chosen = now < firstStart ? list[0] : list[^1];
            return ProviderUtil.GetString(chosen, "id");
        }

        string curSeason = PickCurrent(AsArray(seasons));
        string curWeek = "";
        foreach (JsonElement s in AsArray(seasons))
        {
            if (ProviderUtil.GetString(s, "id") == curSeason) curWeek = PickCurrent(AsArray(SkProp(s, "weeks")));
        }

        var tabs = new JsonArray();
        foreach (JsonElement s in AsArray(seasons))
        {
            string skey = ProviderUtil.GetString(s, "id");
            if (skey.Length == 0) skey = tabs.Count.ToString(CultureInfo.InvariantCulture);
            var groups = new JsonArray();
            foreach (JsonElement w in AsArray(SkProp(s, "weeks")))
            {
                var rows = new JsonArray();
                JsonElement dungeonGroups = SkProp(w, "dungeonGroups");
                foreach (JsonElement dg in AsArray(dungeonGroups))
                {
                    var trio = new[]
                    {
                        SkProp(dg, "normalDungeon"), SkProp(dg, "hardDungeon"), SkProp(dg, "cruelDungeon"),
                    };
                    string[] labels = ["k.echo.normal", "k.echo.hard", "k.echo.cruel"];
                    var diffs = new JsonArray();
                    for (int i = 0; i < trio.Length; i++)
                    {
                        diffs.Add(new JsonObject
                        {
                            ["label"] = ProviderData.T(labels[i]),
                            ["record"] = await EchoRecord(trio[i], imgDir, ct).ConfigureAwait(false),
                        });
                    }
                    var stars = new JsonArray();
                    for (int i = 0; i < trio.Length; i++)
                    {
                        stars.Add(Bool(SkProp(trio[i], "isPass"))
                            ? new JsonObject { ["tone"] = i == 2 && Bool(SkProp(dg, "plusTask")) ? "gold" : "white" }
                            : new JsonObject { ["tone"] = "off" });
                    }
                    string name = ProviderUtil.GetString(trio[0], "name");
                    if (name.Length == 0) name = ProviderUtil.GetString(trio[1], "name");
                    if (name.Length == 0) name = ProviderUtil.GetString(trio[2], "name");
                    rows.Add(new JsonObject { ["name"] = name, ["stars"] = stars, ["diffs"] = diffs });
                }
                string wkey = ProviderUtil.GetString(w, "id");
                if (wkey.Length == 0) wkey = groups.Count.ToString(CultureInfo.InvariantCulture);
                string label = ProviderUtil.GetString(w, "name");
                if (label.Length == 0) label = ProviderData.T("k.echo.rotation");
                groups.Add(new JsonObject
                {
                    ["key"] = wkey,
                    ["label"] = label,
                    ["period"] = $"{EchoShort(SkProp(w, "startTs"))} ~ {EchoShort(SkProp(w, "endTs"))}",
                    ["icon"] = EchoRating(SkProp(w, "stars"), Bool(SkProp(w, "allPlusTasks"))),
                    ["current"] = skey == curSeason && ProviderUtil.GetString(w, "id") == curWeek,
                    ["rows"] = rows,
                });
            }
            string seasonLabel = ProviderUtil.GetString(s, "name");
            if (seasonLabel.Length == 0) seasonLabel = ProviderData.T("k.echo.season");
            tabs.Add(new JsonObject
            {
                ["key"] = skey,
                ["label"] = seasonLabel,
                ["icon"] = EchoRating(SkProp(s, "stars"), Bool(SkProp(s, "allPlusTasks"))),
                ["current"] = skey == curSeason,
                ["groups"] = groups,
            });
        }

        return new JsonObject
        {
            ["error"] = null,
            ["tabs"] = tabs,
            ["strings"] = new JsonObject { ["noInfo"] = "NO INFO" },
        };
    }

    public static async Task<JsonObject> EchoesModel(JsonObject p, CancellationToken ct)
    {
        string token = ProviderUtil.Param(p, "credential", "token");
        if (token.Length == 0) return new JsonObject { ["error"] = ProviderData.T("p.err.modelNoCred") };
        if (CommunityIsWip(p)) return new JsonObject { ["error"] = ProviderData.T("p.panel.wipGl") };
        try
        {
            return await BuildEchoesModel(token, ProviderUtil.Param(p, "data_dir"), ct).ConfigureAwait(false);
        }
        catch (SklandClient.SklandException ex)
        {
            return new JsonObject { ["error"] = ex.Message, ["tabs"] = new JsonArray() };
        }
        catch (Exception ex)
        {
            return new JsonObject
            {
                ["error"] = $"{ex.GetType().Name}: {ex.Message}",
                ["tabs"] = new JsonArray(),
            };
        }
    }
}
