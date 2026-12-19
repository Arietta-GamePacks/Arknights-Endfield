using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Endfield.Plugin;

public static class SettingsModel
{

    private const string StorePath = @"HKCU\Software\Hypergryph\Endfield";
    private const string RegistryPath = @"Software\Hypergryph\Endfield";
    private const string CustomKey = "video_custom_quality_h2367254986";

    private static string _lang = "zh-Hans";

    public static Dictionary<string, object?> Build(string lang)
    {
        _lang = string.IsNullOrWhiteSpace(lang) ? "zh-Hans" : lang;
        return BuildModel();
    }

    private static string T(string sid, params object?[] args) => PackLang.Text(_lang, sid, args);

static Dictionary<string, object?> BuildModel()
{
    bool nvidia = HasNvidia();
    var customWriteOn = new Dictionary<string, long> { [CustomKey] = 1 };
    var customWriteOff = new Dictionary<string, long> { [CustomKey] = 0 };

    const string widthKey = "Screenmanager Resolution Width_h182942802";
    const string heightKey = "Screenmanager Resolution Height_h2627697771";

    const string videoWidthKey = "video_resolution_width_h583690364";
    const string videoHeightKey = "video_resolution_height_h2517654917";

    var presets = DisplayModes();
    if (presets.Count == 0)
    {

        presets = new List<(long W, long H)> { (3840, 2160), (2560, 1440), (1920, 1080), (1600, 900), (1280, 720) };
    }
    var presetOptions = presets.Select(p => Opt(Slot(p.W, p.H), $"{p.W}×{p.H}", new Dictionary<string, long>
    {
        [widthKey] = p.W,
        [heightKey] = p.H,
        [videoWidthKey] = p.W,
        [videoHeightKey] = p.H,
    })).ToList();

    var currentWidth = Read(widthKey).Value;
    var currentHeight = Read(heightKey).Value;

    var videoW = Read(videoWidthKey);
    var videoH = Read(videoHeightKey);
    if (videoW.Value > 0 && videoH.Value > 0)
    {
        currentWidth = videoW.Value;
        currentHeight = videoH.Value;
    }

    const string customUiKey = "ui:custom-resolution";
    var isCustom = !presets.Any(p => p.W == currentWidth && p.H == currentHeight);
    var customRow = new Dictionary<string, object?>
    {
        ["key"] = customUiKey,
        ["label"] = T("s.row.customRes"),
        ["control"] = "check",
        ["value"] = isCustom ? 1L : 0L,
        ["exists"] = true,
        ["on"] = 1L,
        ["off"] = 0L,
        ["uiOnly"] = true,
        ["exclusiveGroup"] = "display",
        ["hint"] = T(isCustom ? "s.hint.customOut" : "s.hint.customIn", currentWidth, currentHeight),
    };

    var presetRow = Choice(widthKey, "", presetOptions,
        enabledWhenAll: Conditions((customUiKey, 0L)));

    presetRow["value"] = Slot(currentWidth, currentHeight);
    presetRow["hint"] = T("s.hint.preset", currentWidth, currentHeight,
        widthKey, heightKey, videoWidthKey, videoHeightKey);

    var display = Group(0, T("s.grp.display"), new List<object?>
    {

        Check("video_full_screen_h1998742411", T("s.row.fullscreen"), on: 1, off: 0, exclusiveGroup: "display"),
        customRow,
        presetRow,

        Number(widthKey, "", 640, 7680,
            enabledWhenAll: Conditions((customUiKey, 1L)), join: "×", mirrorTo: new List<string> { videoWidthKey }),
        Number(heightKey, "", 480, 4320,
            enabledWhenAll: Conditions((customUiKey, 1L)), mirrorTo: new List<string> { videoHeightKey }),
    }, "stack");

    const string qualityKey = "video_quality_main_h2648490162";
    var (qualityValue, _) = Read(qualityKey);
    var (customValue, _) = Read(CustomKey);
    var qualityRow = Choice(qualityKey, T("s.row.qualityPreset"), new List<Dictionary<string, object?>>
    {
        Opt(0, T("s.opt.custom"), new Dictionary<string, long> { [qualityKey] = qualityValue, [CustomKey] = 1 }),
        Opt(1, T("s.opt.ultra"), customWriteOff), Opt(2, T("s.opt.high"), customWriteOff),
        Opt(3, T("s.opt.medium"), customWriteOff),
        Opt(4, T("s.opt.low"), customWriteOff), Opt(5, T("s.opt.ultraLow"), customWriteOff),
    });

    qualityRow["value"] = customValue == 1 ? 0 : qualityValue;

    var quality = Group(0, T("s.grp.quality"), new List<object?>
    {
        qualityRow,
        Choice("video_frame_rate_8_h697513772", T("s.row.fpsLimit"), new List<Dictionary<string, object?>>
        {
            Opt(1000, "120 FPS"), Opt(2000, "60 FPS"), Opt(3000, "30 FPS"),
        }),

        Choice("video_rendering_scale_pc_h1841363594", T("s.row.renderScale"), new List<Dictionary<string, object?>>
        {
            Opt(600, "60%"), Opt(700, "70%"), Opt(800, "80%"), Opt(900, "90%"), Opt(1000, "100%"),
        }, defaultValue: 1000, writes: customWriteOn),
    }, "stack");

    var language = Group(0, T("s.grp.language"), new List<object?>
    {
        Choice("language_text_change_h1448997164", T("s.row.textLang"), new List<Dictionary<string, object?>>
        {
            Opt(0, "简体中文"), Opt(4, "繁體中文"), Opt(8, "Deutsch"), Opt(12, "English"),
            Opt(16, "Español"), Opt(20, "Français"), Opt(24, "Bahasa Indonesia"), Opt(28, "Italiano"),
            Opt(32, "日本語"), Opt(36, "한국어"), Opt(40, "Português (Brasil)"), Opt(44, "Русский"),
            Opt(48, "ภาษาไทย"), Opt(52, "Tiếng Việt"),
        }),
        Choice("language_audio_h2756590110", T("s.row.audioLang"), new List<Dictionary<string, object?>>
        {
            Opt(1, "中文"), Opt(2, "English"), Opt(3, "日本語"), Opt(4, "한국어"),
        }),
    }, "stack", T("s.desc.langNote"));

    const string upscalerKey = "video_quality_upscaler_2_h1962157691";
    const string framegenKey = "video_quality_framegen_1_h428217478";

    var details = Group(1, T("s.grp.details"), new List<object?>
    {
        Choice("video_quality_anisoLevel_1_h3121203451", T("s.row.aniso"), new List<Dictionary<string, object?>>
        {
            Opt(1000, "1x"), Opt(2000, "2x"), Opt(3000, "4x"), Opt(4000, "8x"),
        }, writes: customWriteOn),
        Choice("video_quality_scene_detail_1_h1593605959", T("s.row.sceneDetail"), new List<Dictionary<string, object?>>
        {
            Opt(1000, T("s.opt.ultra")), Opt(2000, T("s.opt.high")),
            Opt(3000, T("s.opt.medium")), Opt(4000, T("s.opt.low")),
        }, writes: customWriteOn),
        Choice("video_quality_effect_1_h2848831456", T("s.row.effects"), new List<Dictionary<string, object?>>
        {
            Opt(1000, T("s.opt.ultra")), Opt(2000, T("s.opt.high")),
            Opt(3000, T("s.opt.medium")), Opt(4000, T("s.opt.low")),
        }, writes: customWriteOn),

        Choice("teammate_skill_effect_strength_h2714892057", T("s.row.teammateFx"), new List<Dictionary<string, object?>>
        {
            Opt(1, T("s.opt.high")), Opt(2, T("s.opt.medium")), Opt(3, T("s.opt.low")),
        }, writes: customWriteOn),
        Slider("teammate_skill_effect_opacity_h2087682085", T("s.row.teammateFxOpacity"), 0, 1, 0.1, 1000,
            defaultWhenMissing: 1000, writes: customWriteOn),
        Toggle("video_quality_vsync_v2_2_h1194426206", T("s.row.vsync"), on: 1, off: 0, writes: customWriteOn),
        Choice("video_quality_shadowmap_1_h128234669", T("s.row.shadows"), new List<Dictionary<string, object?>>
        {
            Opt(1000, T("s.opt.high")), Opt(2000, T("s.opt.medium")),
            Opt(3000, T("s.opt.low")), Opt(4000, T("s.opt.ultraLow")),
        }, writes: customWriteOn),
        Choice("video_texture_quality_1_h3061223496", T("s.row.textures"), new List<Dictionary<string, object?>>
        {
            Opt(2000, T("s.opt.medium")), Opt(3000, T("s.opt.low")),
        }, writes: customWriteOn),
        Choice("video_quality_volumetricfog_1_h4151020765", T("s.row.volFog"), new List<Dictionary<string, object?>>
        {
            Opt(1000, T("s.opt.ultra")), Opt(2000, T("s.opt.medium")), Opt(5000, T("s.opt.off")),
        }, writes: customWriteOn),
        Choice("video_quality_volumetriccloud_1_h4135137794", T("s.row.volCloud"), new List<Dictionary<string, object?>>
        {
            Opt(1000, T("s.opt.ultra")), Opt(3000, T("s.opt.medium")), Opt(5000, T("s.opt.ultraLow")),
        }, writes: customWriteOn),
        Choice("video_quality_ao_1_h2648627865", T("s.row.ao"), new List<Dictionary<string, object?>>
        {
            Opt(1000, T("s.opt.high")), Opt(3000, T("s.opt.low")), Opt(4000, T("s.opt.ultraLow")),
        }, writes: customWriteOn),
        Choice("video_quality_environment_renderfeature_1_h2552402819", T("s.row.envDetail"), new List<Dictionary<string, object?>>
        {
            Opt(1000, T("s.opt.high")), Opt(3000, T("s.opt.low")),
        }, writes: customWriteOn),
        Choice("video_quality_grass_sparsity_1_h587916507", T("s.row.grass"), new List<Dictionary<string, object?>>
        {
            Opt(1000, T("s.opt.high")), Opt(2000, T("s.opt.low")),
        }, writes: customWriteOn),
        Toggle("video_quality_chromatic_aberration_1_h1000454999", T("s.row.chroma"), on: 1000, off: 0, writes: customWriteOn),
        Choice("video_quality_screenspacereflection_1_h1017734168", T("s.row.ssr"), new List<Dictionary<string, object?>>
        {
            Opt(1000, T("s.opt.ultra")), Opt(4000, T("s.opt.low")), Opt(5000, T("s.opt.off")),
        }, writes: customWriteOn),
        Toggle("video_quality_contactshadow_1_h2952688721", T("s.row.contactShadow"), on: 1000, off: 0, writes: customWriteOn),
    }, "compact");

    var upscalerOptions = new List<Dictionary<string, object?>>();
    if (nvidia)
    {
        upscalerOptions.Add(Opt(1000, "DLSS"));
    }
    upscalerOptions.Add(Opt(2000, "TAAU"));
    upscalerOptions.Add(Opt(3000, "AMD FSR 3"));

    var framegenOptions = new List<Dictionary<string, object?>> { Opt(1000, T("s.opt.off")) };
    if (nvidia)
    {
        framegenOptions.Add(Opt(2000, "DLSS"));
    }

    framegenOptions.Add(Opt(3000, "FSR Frame Generation"));

    var upscalingRows = new List<object?>
    {
        Choice(upscalerKey, T("s.row.upscaler"), upscalerOptions, writes: customWriteOn),
        Choice("video_quality_fsr3_mode_1_h3089342015", T("s.row.fsrMode"), new List<Dictionary<string, object?>>
        {
            Opt(1000, T("s.opt.ultraPerf")), Opt(2000, T("s.opt.perf")), Opt(3000, T("s.opt.balanced")),
            Opt(4000, T("s.opt.quality")), Opt(5000, T("s.opt.nativeAA")),
        }, visibleWhen: (upscalerKey, 3000), writes: customWriteOn),
        Slider("video_quality_sharpness_1_h923865732", T("s.row.sharpness"), 0, 1, 0.1, 1000, writes: customWriteOn),
        Choice(framegenKey, T("s.row.framegen"), framegenOptions, writes: customWriteOn),
    };
    if (nvidia)
    {
        upscalingRows.Add(Choice("video_quality_dlss_mode_1_h833809667", T("s.row.dlssMode"), new List<Dictionary<string, object?>>
        {
            Opt(1000, T("s.opt.ultraPerfDLSS")), Opt(2000, T("s.opt.perf")), Opt(3000, T("s.opt.balanced")),
            Opt(4000, T("s.opt.quality")), Opt(5000, "DLAA"),
        }, visibleWhen: (upscalerKey, 1000), writes: customWriteOn, defaultValue: 4000));
        upscalingRows.Add(Choice("video_quality_dlssg_mode_1_h1229296740", T("s.row.dlssFgMode"), new List<Dictionary<string, object?>>
        {
            Opt(1000, T("s.opt.auto")), Opt(2000, "2×"), Opt(3000, "3×"), Opt(4000, "4×"),
        }, visibleWhen: (framegenKey, 2000), writes: customWriteOn));
        upscalingRows.Add(Choice("video_quality_reflex_1_h358679639", "NVIDIA Reflex", new List<Dictionary<string, object?>>
        {
            Opt(1000, T("s.opt.off")), Opt(2000, T("s.opt.on")), Opt(3000, T("s.opt.onBoost")),
        }, writes: customWriteOn));
    }
    var upscaling = Group(1, T("s.grp.upscaling"), upscalingRows, "compact");

    return new Dictionary<string, object?>
    {
        ["store"] = StorePath,
        ["groups"] = new List<object?> { display, quality, language, details, upscaling },
    };
}

static Dictionary<string, object?> Group(int column, string label, List<object?> rows, string style = "list",
    string description = "") => new()
{
    ["column"] = column,
    ["label"] = label,
    ["style"] = style,
    ["description"] = description,
    ["rows"] = rows,
};

static (long Value, bool Found) Read(string key)
{
    try
    {
        using var root = Registry.CurrentUser.OpenSubKey(RegistryPath);
        var raw = root?.GetValue(key);
        return raw switch
        {
            int i => (i, true),
            long l => (l, true),
            string s when long.TryParse(s, out var parsed) => (parsed, true),
            _ => (0, false),
        };
    }
    catch
    {
        return (0, false);
    }
}

static Dictionary<string, object?> Row(string key, string label, string control, bool found, long value) => new()
{
    ["key"] = key,
    ["label"] = label,
    ["control"] = control,
    ["value"] = value,
    ["exists"] = found,

    ["hint"] = found ? T("s.hint.found", key, value) : T("s.hint.missing", key),
};

static long Slot(long width, long height) => width * 10000 + height;

static List<(long W, long H)> DisplayModes()
{
    var seen = new HashSet<(long, long)>();
    var result = new List<(long W, long H)>();
    try
    {
        var mode = new DevMode { Size = (ushort)Marshal.SizeOf<DevMode>() };
        for (int i = 0; NativeDisplay.EnumDisplaySettings(null, i, ref mode); i++)
        {
            long w = mode.PelsWidth;
            long h = mode.PelsHeight;
            if (w < 640 || h < 400)
            {
                continue;
            }
            if (seen.Add((w, h)))
            {
                result.Add((w, h));
            }
        }
    }
    catch
    {

    }
    result.Sort((a, b) => a.W != b.W ? b.W.CompareTo(a.W) : b.H.CompareTo(a.H));
    return result;
}

static Dictionary<string, object?> Opt(long value, string label, Dictionary<string, long>? writes = null)
{
    var option = new Dictionary<string, object?> { ["value"] = value, ["label"] = label };
    if (writes is not null)
    {
        option["writes"] = writes;
    }
    return option;
}

static List<Dictionary<string, object?>> Conditions(params (string key, long value)[] items)
    => items.Select(i => new Dictionary<string, object?> { ["key"] = i.key, ["value"] = i.value }).ToList();

static Dictionary<string, object?> Toggle(string key, string label, long on, long off,
    Dictionary<string, long>? writes = null, (string key, long value)? enabledWhen = null)
{
    var (value, found) = Read(key);
    if (!found)
    {
        value = off;
    }
    var row = Row(key, label, "toggle", found, value);
    row["on"] = on;
    row["off"] = off;
    if (writes is not null)
    {
        row["writes"] = writes;
    }
    if (enabledWhen is not null)
    {
        row["enabledWhen"] = new Dictionary<string, object?> { ["key"] = enabledWhen.Value.key, ["value"] = enabledWhen.Value.value };
    }
    return row;
}

static Dictionary<string, object?> Check(string key, string label, long on, long off,
    Dictionary<string, long>? writes = null, string exclusiveGroup = "")
{
    var (value, found) = Read(key);
    if (!found)
    {
        value = off;
    }
    var row = Row(key, label, "check", found, value);
    row["on"] = on;
    row["off"] = off;
    if (writes is not null)
    {
        row["writes"] = writes;
    }
    if (!string.IsNullOrEmpty(exclusiveGroup))
    {
        row["exclusiveGroup"] = exclusiveGroup;
    }
    return row;
}

static Dictionary<string, object?> Choice(string key, string label, List<Dictionary<string, object?>> options,
    (string key, long value)? visibleWhen = null, (string key, long value)? enabledWhen = null,
    Dictionary<string, long>? writes = null, long? defaultValue = null,
    List<Dictionary<string, object?>>? enabledWhenAll = null)
{
    var (value, found) = Read(key);
    if (!found)
    {
        value = defaultValue ?? (options.Count > 0 ? (long)options[0]["value"]! : 0);
    }
    var row = Row(key, label, "choice", found, value);
    row["options"] = options;
    if (visibleWhen is not null)
    {
        row["visibleWhen"] = new Dictionary<string, object?> { ["key"] = visibleWhen.Value.key, ["value"] = visibleWhen.Value.value };
    }
    if (enabledWhen is not null)
    {
        row["enabledWhen"] = new Dictionary<string, object?> { ["key"] = enabledWhen.Value.key, ["value"] = enabledWhen.Value.value };
    }
    if (writes is not null)
    {
        row["writes"] = writes;
    }
    if (enabledWhenAll is not null)
    {
        row["enabledWhen"] = enabledWhenAll;
    }
    return row;
}

static Dictionary<string, object?> Number(string key, string label, long min, long max,
    (string key, long value)? enabledWhen = null, string? join = null,
    List<Dictionary<string, object?>>? enabledWhenAll = null, List<string>? mirrorTo = null)
{
    var (value, found) = Read(key);
    if (!found)
    {
        value = 0;
    }
    var row = Row(key, label, "number", found, value);
    row["min"] = min;
    row["max"] = max;

    if (mirrorTo is { Count: > 0 })
    {
        row["mirrorTo"] = mirrorTo;
    }
    if (enabledWhenAll is not null)
    {
        row["enabledWhen"] = enabledWhenAll;
    }
    if (join is not null)
    {
        row["join"] = join;
    }
    if (enabledWhen is not null)
    {
        row["enabledWhen"] = new Dictionary<string, object?> { ["key"] = enabledWhen.Value.key, ["value"] = enabledWhen.Value.value };
    }
    return row;
}

static Dictionary<string, object?> Slider(string key, string label, double min, double max, double step, double scale,
    Dictionary<string, long>? writes = null, long? defaultWhenMissing = null)
{
    var (value, found) = Read(key);
    if (!found)
    {
        value = defaultWhenMissing ?? (long)(min * scale);
    }
    var row = Row(key, label, "slider", found, value);
    row["min"] = min;
    row["max"] = max;
    row["step"] = step;
    row["scale"] = scale;
    if (writes is not null)
    {
        row["writes"] = writes;
    }
    return row;
}

static bool HasNvidia()
{
    try
    {
        const string classKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        using var baseKey = Registry.LocalMachine.OpenSubKey(classKey);
        if (baseKey is null)
        {
            return true;
        }
        foreach (var sub in baseKey.GetSubKeyNames())
        {
            if (!int.TryParse(sub, out _))
            {
                continue;
            }
            using var key = baseKey.OpenSubKey(sub);
            if (key?.GetValue("DriverDesc") is string desc && desc.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }
    catch
    {
        return true;
    }
}
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
struct DevMode
{
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
    public ushort SpecVersion, DriverVersion, Size, DriverExtra;
    public uint Fields;
    public int PositionX, PositionY;
    public uint DisplayOrientation, DisplayFixedOutput;
    public short Color, Duplex, YResolution, TTOption, Collate;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
    public ushort LogPixels;
    public uint BitsPerPel, PelsWidth, PelsHeight, DisplayFlags, DisplayFrequency;
    public uint IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
}

static class NativeDisplay
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplaySettingsW")]
    internal static extern bool EnumDisplaySettings(string? deviceName, int modeNum, ref DevMode devMode);
}
