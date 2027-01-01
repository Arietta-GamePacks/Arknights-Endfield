using System;
using System.Collections.Generic;
using System.Collections.Generic;

namespace Endfield.Plugin;

public static partial class PackLang
{

    private static readonly LangEntry En = new(
        "en", "en",
        Strings: new(StringComparer.Ordinal)
        {
            ["common.error.network"] = "Network request failed: {0}",
            ["common.yes"] = "Yes",
            ["common.no"] = "No",
            ["common.none"] = "None",
            ["common.stage"] = "Stage",
            ["common.error.unknownMethod"] = "Unknown method: {0}",
            ["common.error.failed"] = "Provider failed.",
            ["common.error.noCredential"] = "No SKLAND credential yet. Fill in your Hypergryph account token under \"Credential Settings\": log in to user.hypergryph.com, then open web-api.hypergryph.com/account/info/hg and copy the content field.",
            ["common.error.credentialInvalid"] = "User credential is invalid, please log in again",
            ["pack.intro"] = "Arknights: Endfield is a 3D real-time strategy RPG by Hypergryph. As the administrator of Endfield Industries, explore Talos-II, defend and expand the frontier of human civilization.",
            ["pack.developer"] = "Hypergryph",
            ["pack.name"] = "Arknights: Endfield",

            ["pack.server.global"] = "Global",

            ["pack.server.cn"] = "Mainland China",

            ["pack.server.bili"] = "Bilibili",
        },
        Host: new(StringComparer.Ordinal)
        {
        },
        Names: null);
}
