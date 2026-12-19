using System;
using System.Collections.Generic;
using System.Linq;

namespace Endfield.Plugin;

public static partial class PackLang
{

    public sealed record LangEntry(
        string Code,
        string NameKey,
        Dictionary<string, string> Strings,
        Dictionary<string, string> Host,
        Dictionary<string, string>? Names);

    private static readonly LangEntry[] Entries =
    [
        ZhHans, ZhHant, En, Ja, Ko, Fr, De, Es, PtBR, Ru, Th,
    ];

    public static readonly Dictionary<string, string> PackStrings = Entries
        .SelectMany(e => e.Host)
        .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

    private static LangEntry? Find(string? tag)
        => tag is null ? null
           : Entries.FirstOrDefault(e => string.Equals(e.Code, tag.Trim(), StringComparison.OrdinalIgnoreCase));

    public static string Text(string? lang, string sid, params object?[] args)
    {
        var entry = Find(lang) ?? ZhHans;
        string text = sid;
        if (entry.Strings.TryGetValue(sid, out var value) && !string.IsNullOrEmpty(value))
        {
            text = value;
        }
        else if (!ReferenceEquals(entry, ZhHans)
                 && ZhHans.Strings.TryGetValue(sid, out var zh) && !string.IsNullOrEmpty(zh))
        {
            text = zh;
        }
        return args.Length == 0 ? text : string.Format(text, args);
    }

    public static Dictionary<string, string> ByLang(string sid) => Entries
        .Where(e => e.Strings.TryGetValue(sid, out var v) && !string.IsNullOrWhiteSpace(v))
        .ToDictionary(e => e.Code, e => e.Strings[sid], StringComparer.OrdinalIgnoreCase);

    public static Dictionary<string, string> Intro() => ByLang("pack.intro");

    public static Dictionary<string, string> Developer() => ByLang("pack.developer");

    public static bool HasName(string zhName)
        => Entries.Any(e => e.Names is not null && e.Names.ContainsKey(zhName));

    public static bool HasAnyName => Entries.Any(e => e.Names is { Count: > 0 });

    public static string? Name(string nameKey, string zhName)
    {
        if (string.IsNullOrEmpty(nameKey))
        {
            return null;
        }
        var entry = Entries.FirstOrDefault(e => e.NameKey == nameKey);
        return entry is not null && entry.Names is not null
            && entry.Names.TryGetValue(zhName, out var value) && !string.IsNullOrEmpty(value)
            ? value : null;
    }
}
