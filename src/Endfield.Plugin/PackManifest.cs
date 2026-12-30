using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using Arietta.PluginApi;

namespace Endfield.Plugin;

internal static class PackManifest
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public static PackManifestDraft Build() => new()
    {

        Id = "arknights-endfield",

        Names = PackLang.ByLang("pack.name"),

        Intro = PackLang.Intro(),
        Vendor = "PaperKito",

        Developer = PackLang.Developer(),
        Version = "1.0.0",
        Order = 100,
        ServerCode = "CN",
        Icon = "icon.png",
        Icons = "icons",
        Assets = new PackAssetsDraft
        {
            Background = "assets/launcher/endfield/background.webp",
            Switcher = new PackSwitcherAssetsDraft
            {
                Panorama = "assets/launcher/endfield/background.webp",

                PreferProviderPoster = true,

                ShowTopLeftLogo = false,
                ShowCardLogo = true,
                ShowCardsLogo = true,
            },
            AccentColor = "#E6D800",
            Poster = null,
            Logo = new Dictionary<string, string>
            {
                ["zh-Hans"] = "assets/launcher/endfield/logo/zh-hans.png",
                ["zh-Hant"] = "assets/launcher/endfield/logo/zh-hant.png",
                ["en"] = "assets/launcher/endfield/logo/en-us.png",
                ["ja"] = "assets/launcher/endfield/logo/ja-jp.png",
                ["ko"] = "assets/launcher/endfield/logo/ko-kr.png",
            },
        },

        Launch = new PackLaunchDraft
        {
            Exe = "Endfield.exe",
            Args = "",

            DecoyParent = "PlatformProcess.exe",
            RequireAdmin = true,
        },
        ExeNames = ["Endfield.exe"],
        MarkerDirs = ["Arknights Endfield"],

        Capabilities = new PackCapabilitiesDraft
        {
            Launch = true,
            Gacha = true,
            Settings = true,
            Update = false,
            Accounts = true,
            Community = true,
            CommunityAutoSign = true,

            DataStore = true,
            Screenshots = ["ENDFIELD"],
        },

        UpdateProvider = new PackProviderDraft
        {
            Command = "bin/update-provider.exe",
            Protocol = 1,
        },

        Servers =
        [
            new PackServerDraft
            {
                Code = "GL",
                Id = "global",
                Names = PackLang.ByLang("pack.server.global"),

                ServerIcon = "assets/launcher/endfield/server-skport.png",
                MarkerDirs = ["Arknights Endfield Global", "Endfield Global"],
            },
            new PackServerDraft
            {
                Code = "CN",
                Primary = true,
                Names = PackLang.ByLang("pack.server.cn"),

                ServerIcon = "assets/launcher/endfield/server-skland.png",

                CloudGame = new PackCloudGameDraft
                {
                    Url = "https://endfield.hypergryph.com/cloud",

                    Icon = "assets/launcher/endfield/cloud_icon_white.ico",

                    ButtonIcon = "assets/launcher/endfield/cloud_icon_white.png",
                },
            },
            new PackServerDraft
            {
                Code = "BILI",
                Id = "bilibili",
                Names = PackLang.ByLang("pack.server.bili"),
                ServerIcon = "assets/launcher/endfield/server-bilibili.png",
                MarkerDirs = ["Arknights Endfield bilibili", "Endfield bilibili"],
            },
        ],

        Strings = PackLang.PackStrings,

        Sync = ["gacha-*.json"],

    };
}
