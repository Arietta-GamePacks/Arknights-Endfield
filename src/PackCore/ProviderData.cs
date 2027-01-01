using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace Endfield.Plugin;

public static class ProviderData
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    public static string Language { get; set; } = "zh-Hans";

    public static void SetLanguage(string? tag)
    {
        Language = string.IsNullOrWhiteSpace(tag) ? "zh-Hans" : tag.Trim();
    }

    public static string T(string sid, params object[] args)
        => PackLang.Text(Language, sid, args);

    public static Dictionary<string, JsonElement> ReadJsonResource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream($"Endfield.Plugin.Data.{name}")
            ?? throw new InvalidOperationException($"Embedded resource {name} is missing.");
        using var doc = JsonDocument.Parse(stream);
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var item in doc.RootElement.EnumerateObject())
        {
            result[item.Name] = item.Value.Clone();
        }
        return result;
    }

    public sealed record Channel(string Url, string AppCode, string ChannelCode, string SubChannel, string Seq, string? FixedLanguage);

    public static readonly Dictionary<string, Channel> LauncherChannels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["CN"] = new("https://launcher.hypergryph.com/api/proxy/web/batch_proxy",
            "6LL0KJuqHBVz33WK", "1", "1", "5", "zh-cn"),
        ["BILI"] = new("https://launcher.hypergryph.com/api/proxy/web/batch_proxy",
            "6LL0KJuqHBVz33WK", "2", "2", "5", "zh-cn"),
        ["GL"] = new("https://launcher.gryphline.com/api/proxy/web/batch_proxy",
            "YDUTE5gscDZ229CW", "6", "6", "3", null),
    };

    public static readonly Dictionary<string, string> NoticeLang = new(StringComparer.OrdinalIgnoreCase)
    {
        ["zh-hans"] = "zh-cn", ["zh-hant"] = "zh-tw", ["en"] = "en-us", ["ja"] = "ja-jp",
        ["ko"] = "ko-kr", ["fr"] = "fr-fr", ["de"] = "de-de", ["es"] = "es-mx",
        ["th"] = "th-th", ["pt-br"] = "pt-br",
    };

    public static Channel ResolveChannel(string? server)
        => LauncherChannels.TryGetValue((server ?? "").Trim().ToUpperInvariant(), out var channel)
            ? channel : LauncherChannels["CN"];

    public static string ResolveNoticeLanguage(Channel channel, string? lang)
        => channel.FixedLanguage
           ?? (NoticeLang.TryGetValue((lang ?? "").Trim().ToLowerInvariant(), out var code) ? code : "en-us");
}
