using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Arietta.PluginApi;
using Endfield.Plugin.Pages;

namespace Endfield.Plugin;

public sealed class EndfieldPackPlugin : IPackPlugin, IPackManifestProvider
{
    public string PackId => "arknights-endfield";

    public int ApiVersion => PluginApiVersion.Current;

    public string Version => "2.0.0";

    public PackManifestDraft? BuildManifestDraft() => PackManifest.Build();

    public IReadOnlySet<string>? HandledMethods => CSharpProvider.HandledMethods;

    public Task<string> InvokeAsync(string method, string paramsJson, CancellationToken ct)
        => CSharpProvider.InvokeAsync(method, paramsJson, ct);

    public Task InvokeStreamAsync(string method, string paramsJson, CancellationToken ct, Action<string> onLine)
        => UpdateMethods.InvokeUpdateStreamAsync(method, paramsJson, ct, onLine);

    public IReadOnlyDictionary<string, string> PageTypeNames =>
        new Dictionary<string, string>();

    public string? ResolveContentPage(string panelId) => panelId switch
    {
        "echoes" => typeof(EchoesPage).FullName!,
        "monument" => typeof(MonumentPage).FullName!,
        "sign" => typeof(PackSectionPage).FullName!,
        "crisis" => typeof(PackSectionPage).FullName!,
        "game-settings" => typeof(SettingsPage).FullName!,
        _ => null,
    };

    public IReadOnlyList<PluginMainNavItem>? GetMainNavItems() => new List<PluginMainNavItem>
    {
        new("game-settings", Arietta.Localization.Lang.Instance.LauncherPage_GameSetting, "\uE713"),
    };

    public IReadOnlyDictionary<string, string>? GetSettingSections() => new Dictionary<string, string>
    {
        ["download"] = typeof(DownloadSettingsSection).FullName!,
    };
}
