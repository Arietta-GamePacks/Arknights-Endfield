using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Arietta.PluginApi;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;

namespace Endfield.Plugin;

public sealed class SettingsPage : Page, IPluginPageInitialize
{
    private static ILogger Log => Arietta.AppConfig.GetLogger("GamePack");

    private sealed class RowModel
    {
        public string Key = "";
        public string Label = "";
        public string Control = "number";
        public long Value;
        public bool Found;
        public long On = 1;
        public long Off;
        public List<(long Value, string Label, Dictionary<string, long>? Writes)> Options = new();
        public double Min;
        public double Max = 100;
        public double Step = 0.1;
        public double Scale = 1;
        public Dictionary<string, long>? Writes;
        public List<(string Key, long Value)> VisibleWhen = new();
        public List<(string Key, long Value)> EnabledWhen = new();
        public string Hint = "";
        public string Join = "";
        public string ExclusiveGroup = "";
        public bool UiOnly;
        public List<string> MirrorTo = new();
    }

    private sealed class GroupModel
    {
        public string Label = "";
        public int Column;
        public string Style = "list";
        public string Description = "";
        public List<RowModel> Rows = new();
    }

    private readonly List<(RowModel Row, FrameworkElement Control)> _rows = new();
    private readonly Dictionary<string, long> _pending = new();
    private bool _loading;
    private bool _suppressExclusive;
    private string _storePath = "";

    private StackPanel _panelLeft = null!, _panelRight = null!;
    private ScrollViewer _scroll = null!;
    private Grid _bar = null!;
    private StackPanel _barInner = null!;
    private Button _applyButton = null!;
    private TextBlock _errorText = null!;

    public SettingsPage()
    {
        var root = (Grid)XamlReader.Load(ReadEmbeddedView("Endfield.Plugin.Settings.SettingsPage.xaml"));
        Content = root;
        _scroll = (ScrollViewer)root.FindName("Scroll_Content")!;
        _panelLeft = (StackPanel)root.FindName("Panel_Left")!;
        _panelRight = (StackPanel)root.FindName("Panel_Right")!;
        _bar = (Grid)root.FindName("Bar_Apply")!;
        _barInner = (StackPanel)root.FindName("Bar_Apply_Inner")!;

        if (Application.Current.Resources.TryGetValue("CustomOverlayAcrylicBrush", out object? acrylic)
            && acrylic is Brush brush)
        {
            _bar.Background = brush;
        }
        if (Application.Current.Resources.TryGetValue("PageContentScrollViewerStyle", out object? svStyle)
            && svStyle is Style sv)
        {
            _scroll.Style = sv;
        }
        BuildApplyBar();
    }

    public Task InitializeAsync()
    {
        Load();
        return Task.CompletedTask;
    }

    private static string ReadEmbeddedView(string resource)
    {
        using Stream? stream = typeof(SettingsPage).Assembly.GetManifestResourceStream(resource);
        if (stream is null)
        {
            throw new InvalidOperationException($"Embedded view not found: {resource}");
        }
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private void Load()
    {
        try
        {
            _panelLeft.Children.Clear();
            _panelRight.Children.Clear();
            _rows.Clear();
            _pending.Clear();

            string lang = Arietta.Localization.UiLanguage.Current is { } ui
                ? Arietta.Core.GamePack.LanguageTagFor(ui)
                : "zh-Hans";
            var model = SettingsModel.Build(lang);
            if (model.TryGetValue("store", out object? store) && store is string storeStr)
            {
                _storePath = NormalizeSubKey(storeStr);
            }
            var groups = ParseModel(model);

            _loading = true;
            try
            {
                foreach (GroupModel group in groups)
                {
                    StackPanel panel = group.Column == 1 ? _panelRight : _panelLeft;
                    panel.Children.Add(new TextBlock
                    {
                        Text = group.Label,
                        FontSize = 20,
                        FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                        Margin = new Thickness(0, 0, 0, 6),
                    });
                    panel.Children.Add(BuildGroupRows(group));
                }
                NormalizeExclusiveGroups();
                RefreshConditions();
            }
            finally
            {
                _loading = false;
            }
            UpdateApplyButton();
        }
        catch (Exception ex)
        {
            Log.LogError(ex, "Settings page failed to build model");
            _errorText.Text = ex.Message;
        }
    }

    private static IEnumerable<object?>? Enumerate(object? raw) => raw switch
    {
        null => null,
        IEnumerable<object?> seq => seq,
        System.Collections.IEnumerable seq => seq.Cast<object?>(),
        _ => null,
    };

    private static List<GroupModel> ParseModel(Dictionary<string, object?> model)
    {
        var groups = new List<GroupModel>();
        if (!model.TryGetValue("groups", out object? raw) || Enumerate(raw) is not { } array)
        {
            return groups;
        }
        foreach (object? g in array)
        {
            if (g is not Dictionary<string, object?> gd)
            {
                continue;
            }
            var group = new GroupModel
            {
                Label = Str(gd, "label"),
                Column = (int)Int(gd, "column"),
                Style = Str(gd, "style") is { Length: > 0 } s ? s : "list",
                Description = Str(gd, "description"),
            };
            if (gd.TryGetValue("rows", out object? rowsRaw) && Enumerate(rowsRaw) is { } rows)
            {
                foreach (object? r in rows)
                {
                    if (r is Dictionary<string, object?> rd)
                    {
                        group.Rows.Add(ParseRow(rd));
                    }
                }
            }
            groups.Add(group);
        }
        return groups;
    }

    private static RowModel ParseRow(Dictionary<string, object?> row)
    {
        var model = new RowModel
        {
            Key = Str(row, "key"),
            Label = Str(row, "label"),
            Control = Str(row, "control") is { Length: > 0 } c ? c : "number",
            Value = Int(row, "value"),
            Found = row.TryGetValue("exists", out object? ex) && ex is bool b && b,
            Hint = Str(row, "hint"),
            Join = Str(row, "join"),
            ExclusiveGroup = Str(row, "exclusiveGroup"),
            UiOnly = row.TryGetValue("uiOnly", out object? ui) && ui is bool ub && ub,
        };
        if (row.TryGetValue("on", out object? on)) model.On = Int(row, "on");
        if (row.TryGetValue("off", out object? off)) model.Off = Int(row, "off");
        if (row.TryGetValue("min", out object? min) && TryDouble(min, out double mn)) model.Min = mn;
        if (row.TryGetValue("max", out object? max) && TryDouble(max, out double mx)) model.Max = mx;
        if (row.TryGetValue("step", out object? step) && TryDouble(step, out double st)) model.Step = st;
        if (row.TryGetValue("scale", out object? scale) && TryDouble(scale, out double sc)) model.Scale = sc;
        if (row.TryGetValue("writes", out object? writes)) model.Writes = ParseWrites(writes);
        if (row.TryGetValue("mirrorTo", out object? mirror) && mirror is List<string> ml)
        {
            model.MirrorTo.AddRange(ml);
        }
        model.VisibleWhen = ParseConditions(row.TryGetValue("visibleWhen", out object? vis) ? vis : null);
        model.EnabledWhen = ParseConditions(row.TryGetValue("enabledWhen", out object? ena) ? ena : null);
        if (row.TryGetValue("options", out object? opts) && Enumerate(opts) is { } options)
        {
            foreach (object? o in options)
            {
                if (o is not Dictionary<string, object?> od) continue;
                model.Options.Add((
                    Int(od, "value"),
                    Str(od, "label"),
                    od.TryGetValue("writes", out object? ow) ? ParseWrites(ow) : null));
            }
        }
        return model;
    }

    private static List<(string Key, long Value)> ParseConditions(object? raw)
    {
        var result = new List<(string, long)>();
        if (raw is Dictionary<string, object?> one)
        {
            result.Add((Str(one, "key"), Int(one, "value")));
        }
        else if (Enumerate(raw) is { } many)
        {
            foreach (object? item in many)
            {
                if (item is Dictionary<string, object?> d)
                {
                    result.Add((Str(d, "key"), Int(d, "value")));
                }
            }
        }
        return result;
    }

    private static Dictionary<string, long>? ParseWrites(object? raw)
    {
        if (raw is not Dictionary<string, long> writes)
        {
            return null;
        }
        return writes;
    }

    private static string Str(Dictionary<string, object?> d, string key)
        => d.TryGetValue(key, out object? v) && v is string s ? s : "";

    private static long Int(Dictionary<string, object?> d, string key)
        => d.TryGetValue(key, out object? v) && v is long l ? l : v is int i ? i : 0;

    private static bool TryDouble(object? v, out double value)
    {
        if (v is double d) { value = d; return true; }
        if (v is int i) { value = i; return true; }
        if (v is long l) { value = l; return true; }
        value = 0;
        return false;
    }

    private FrameworkElement BuildGroupRows(GroupModel group)
    {
        string style = group.Style;
        int columns = style == "compact" ? 2 : style == "cards" ? 3 : 0;
        if (columns == 0)
        {
            var list = new StackPanel { Spacing = style == "stack" ? 12 : style == "flow" ? 10 : 8 };
            if (!string.IsNullOrWhiteSpace(group.Description))
            {
                list.Children.Add(new TextBlock
                {
                    Text = group.Description,
                    Foreground = SecondaryBrush(),
                    TextWrapping = TextWrapping.Wrap,
                });
            }
            for (int i = 0; i < group.Rows.Count; i++)
            {
                RowModel row = group.Rows[i];
                if (!string.IsNullOrEmpty(row.Join) && i + 1 < group.Rows.Count)
                {
                    RowModel next = group.Rows[++i];
                    var pair = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
                    pair.Children.Add(BuildControl(row, style));
                    pair.Children.Add(new TextBlock
                    {
                        Text = row.Join,
                        FontSize = 20,
                        Foreground = SecondaryBrush(),
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                    pair.Children.Add(BuildControl(next, style));
                    list.Children.Add(DecorateRow(pair, row));
                }
                else
                {
                    list.Children.Add(BuildRow(row, style));
                }
            }
            return list;
        }

        var grid = new Grid
        {
            ColumnSpacing = style == "compact" ? 26 : 14,
            RowSpacing = style == "compact" ? 4 : 12,
        };
        for (int c = 0; c < columns; c++)
        {

            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        var placements = new List<(FrameworkElement Item, int Row, int Column, int Span)>();
        int gridRow = 0, gridCol = 0;
        foreach (RowModel rowModel in group.Rows)
        {

            bool longChoice = rowModel.Control == "choice"
                && rowModel.Options.Any(o => o.Label.Length > 12);
            if (style == "compact" && (rowModel.Control == "slider" || longChoice))
            {
                if (gridCol != 0) { gridRow++; gridCol = 0; }
                placements.Add((BuildRow(rowModel, style, wide: true), gridRow, 0, columns));
                gridRow++;
                continue;
            }
            placements.Add((BuildRow(rowModel, style), gridRow, gridCol, 1));
            if (++gridCol >= columns) { gridCol = 0; gridRow++; }
        }
        int rowCount = gridRow + (gridCol > 0 ? 1 : 0);
        for (int r = 0; r < rowCount; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        foreach ((FrameworkElement item, int itemRow, int itemColumn, int span) in placements)
        {
            Grid.SetRow(item, itemRow);
            Grid.SetColumn(item, itemColumn);
            if (span > 1) Grid.SetColumnSpan(item, span);
            grid.Children.Add(item);
        }
        return grid;
    }

    private FrameworkElement BuildControl(RowModel row, string style)
    {
        FrameworkElement control = row.Control switch
        {
            "toggle" => BuildToggle(row, style),
            "check" => BuildCheck(row),
            "choice" => BuildChoice(row, style),
            "slider" => BuildSlider(row, style),
            _ => BuildNumber(row, style),
        };
        _rows.Add((row, control));
        return control;
    }

    private FrameworkElement BuildRow(RowModel row, string style = "list", bool wide = false)
    {
        bool compact = style == "compact";
        FrameworkElement control = BuildControl(row, style);
        bool vertical = style == "cards" || wide;
        var panel = new StackPanel
        {
            Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal,
            Spacing = vertical ? 6 : compact ? 8 : 12,
            Padding = style == "stack" ? new Thickness(0) : new Thickness(0, compact ? 2 : 4, 0, compact ? 2 : 4),
        };
        bool selfLabeled = row.Control == "check" || (style == "flow" && row.Control == "toggle");
        if (!selfLabeled && !string.IsNullOrEmpty(row.Label))
        {
            var label = new TextBlock
            {
                Text = row.Label,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                FontSize = compact ? 13 : 14,
            };
            if (!wide && (compact || style == "flow" || style == "list" || style == "stack"))
            {
                label.Width = 96;
            }
            panel.Children.Add(label);
        }
        if (compact && !wide) control.VerticalAlignment = VerticalAlignment.Center;
        if (wide) control.HorizontalAlignment = HorizontalAlignment.Stretch;
        panel.Children.Add(control);
        return DecorateRow(panel, row);
    }

    private FrameworkElement DecorateRow(FrameworkElement content, RowModel row)
    {
        if (!row.Found) content.Opacity = 0.55;
        if (!string.IsNullOrWhiteSpace(row.Hint)) ToolTipService.SetToolTip(content, row.Hint);
        return content;
    }

    private CheckBox BuildCheck(RowModel row)
    {
        var check = new CheckBox
        {
            Content = row.Label,
            IsChecked = (row.UiOnly || row.Found) && row.Value == row.On,
            MinWidth = 0,
        };
        void Changed()
        {
            if (_loading || _suppressExclusive) return;
            bool on = check.IsChecked == true;
            if (on && !string.IsNullOrEmpty(row.ExclusiveGroup))
            {
                _suppressExclusive = true;
                try
                {
                    foreach (var (other, otherControl) in _rows)
                    {
                        if (ReferenceEquals(other, row) || other.ExclusiveGroup != row.ExclusiveGroup) continue;
                        if (otherControl is CheckBox otherCheck) otherCheck.IsChecked = false;
                        _pending[other.Key] = other.Off;
                    }
                }
                finally { _suppressExclusive = false; }
            }
            Stage(row, check, on ? row.On : row.Off);
        }
        check.Checked += (_, _) => Changed();
        check.Unchecked += (_, _) => Changed();
        return check;
    }

    private ToggleSwitch BuildToggle(RowModel row, string style = "list")
    {
        var toggle = new ToggleSwitch
        {
            IsOn = row.Found && row.Value == row.On,
            OnContent = style == "flow" ? row.Label : "",
            OffContent = style == "flow" ? row.Label : "",
            MinWidth = 0,
        };
        toggle.Toggled += (_, _) =>
        {
            if (_loading) return;
            Stage(row, toggle, toggle.IsOn ? row.On : row.Off);
        };
        return toggle;
    }

    private static double MeasureText(string text, double fontSize = 14, FontFamily? fontFamily = null)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var tb = new TextBlock { Text = text, FontSize = fontSize };
        if (fontFamily is not null) tb.FontFamily = fontFamily;
        tb.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return tb.DesiredSize.Width;
    }

    private ComboBox BuildChoice(RowModel row, string style = "list")
    {
        bool compact = style == "compact";
        var combo = new ComboBox
        {

            MinWidth = compact ? 86 : 160,
            ItemsSource = row.Options.Select(o => o.Label).ToList(),
        };
        double widest = row.Options.Count == 0
            ? 0
            : row.Options.Max(o => MeasureText(o.Label));
        if (widest > 0)
        {

            combo.MinWidth = Math.Max(combo.MinWidth, widest * 1.1 + 72);
        }
        int index = row.Options.FindIndex(o => o.Value == row.Value);
        combo.SelectedIndex = index >= 0 ? index : -1;

        combo.Loaded += (sender, _) =>
        {
            var cb = (ComboBox)sender;
            double widest = row.Options.Count == 0
                ? 0
                : row.Options.Max(o => MeasureText(o.Label, cb.FontSize, cb.FontFamily));
            double need = widest + 72;
            if (cb.MinWidth < need) cb.MinWidth = need;
            Log.LogDebug("Choice {Key}: widest={Widest:F0} need={Need:F0} minWidth={MinWidth:F0}",
                row.Key, widest, need, cb.MinWidth);
        };
        combo.SelectionChanged += (_, _) =>
        {
            if (_loading || combo.SelectedIndex < 0 || combo.SelectedIndex >= row.Options.Count) return;
            (long value, _, Dictionary<string, long>? optionWrites) = row.Options[combo.SelectedIndex];
            Stage(row, combo, value);
            if (optionWrites is not null)
            {
                foreach (var (name, write) in optionWrites) _pending[name] = write;
                RefreshConditions();
            }
        };
        return combo;
    }

    private Slider BuildSlider(RowModel row, string style = "list")
    {
        bool compact = style == "compact";
        double scale = row.Scale <= 0 ? 1 : row.Scale;
        double step = row.Step <= 0 ? 0.1 : row.Step;
        double max = row.Max <= row.Min ? 1 : row.Max;
        var slider = new Slider
        {
            MinWidth = compact ? 120 : 180,
            Minimum = row.Min,
            Maximum = max,
            StepFrequency = step,
            TickFrequency = step,
            TickPlacement = Microsoft.UI.Xaml.Controls.Primitives.TickPlacement.Outside,
            Value = Math.Clamp(row.Value / scale, row.Min, max),
        };
        if (Application.Current.Resources.TryGetValue("FatSliderStyle", out object? styleRes)
            && styleRes is Style fatSlider)
        {
            slider.Style = fatSlider;
        }
        slider.ValueChanged += (_, args) =>
        {
            if (_loading || double.IsNaN(args.NewValue)) return;
            Stage(row, slider, (long)Math.Round(args.NewValue * scale));
        };
        return slider;
    }

    private NumberBox BuildNumber(RowModel row, string style = "list")
    {
        bool compact = style == "compact";
        var box = new NumberBox
        {
            Value = row.Value,
            Minimum = row.Min,
            Maximum = row.Max <= row.Min ? 1_000_000 : row.Max,
            SpinButtonPlacementMode = compact ? NumberBoxSpinButtonPlacementMode.Hidden : NumberBoxSpinButtonPlacementMode.Compact,
            MinWidth = compact ? 86 : style == "stack" ? 120 : 180,
        };
        box.ValueChanged += (_, args) =>
        {
            if (_loading || double.IsNaN(args.NewValue)) return;
            Stage(row, box, (long)args.NewValue);
        };
        return box;
    }

    private void Stage(RowModel row, FrameworkElement control, long value)
    {
        _pending[row.Key] = value;
        if (row.Writes is not null)
        {
            foreach (var (name, write) in row.Writes) _pending[name] = write;
        }
        if (row.MirrorTo.Count > 0)
        {
            foreach (string name in row.MirrorTo) _pending[name] = value;
        }
        if (!row.UiOnly) UpdateApplyButton();
        RefreshConditions();
    }

    private long Current(string key)
        => _pending.TryGetValue(key, out long staged) ? staged
           : _rows.FirstOrDefault(r => r.Row.Key == key).Row.Value;

    private void NormalizeExclusiveGroups()
    {
        foreach (IGrouping<string, (RowModel Row, FrameworkElement Control)> group in
                 _rows.Where(r => !string.IsNullOrEmpty(r.Row.ExclusiveGroup)).GroupBy(r => r.Row.ExclusiveGroup))
        {
            bool seen = false;
            foreach (var (_, control) in group)
            {
                if (control is not CheckBox check || check.IsChecked != true) continue;
                if (!seen) { seen = true; continue; }
                _suppressExclusive = true;
                try { check.IsChecked = false; } finally { _suppressExclusive = false; }
            }
        }
    }

    private void RefreshConditions()
    {
        foreach (var (row, control) in _rows)
        {
            FrameworkElement? panel = control.Parent as FrameworkElement;
            if (row.VisibleWhen.Count > 0 && panel is not null)
            {
                panel.Visibility = row.VisibleWhen.All(c => Current(c.Key) == c.Value)
                    ? Visibility.Visible : Visibility.Collapsed;
            }
            if (row.EnabledWhen.Count > 0 && control is Control target)
            {
                target.IsEnabled = row.EnabledWhen.All(c => Current(c.Key) == c.Value);
            }
        }
    }

    private void BuildApplyBar()
    {
        var applyStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        applyStack.Children.Add(new FontIcon
        {
            Glyph = "\uE8FB",
            FontSize = 16,
            IsTextScaleFactorEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
        });
        applyStack.Children.Add(new TextBlock
        {
            Text = Arietta.Localization.Lang.Instance.Common_Apply,
            VerticalAlignment = VerticalAlignment.Center,
        });
        _applyButton = new Button
        {
            Height = 36,
            CornerRadius = new CornerRadius(18),
            BorderThickness = new Thickness(0),
            Content = applyStack,
            IsEnabled = false,
        };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out object? accent)
            && accent is Style accentStyle)
        {
            _applyButton.Style = accentStyle;
        }
        _applyButton.Click += (_, _) => ApplySetting();
        _barInner.Children.Add(_applyButton);
        _errorText = new TextBlock
        {
            Margin = new Thickness(24, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = SecondaryBrush(),
            Text = Arietta.Localization.Lang.Instance.GameSettingPage_SettingNotEffect,
            TextTrimming = TextTrimming.WordEllipsis,
        };
        _barInner.Children.Add(_errorText);
    }

    private void UpdateApplyButton() => _applyButton.IsEnabled = _pending.Count > 0;

    private void ApplySetting()
    {
        try
        {

            var processes = Process.GetProcessesByName("Endfield");
            if (processes.Length > 0)
            {
                foreach (Process p in processes) p.Dispose();
                _errorText.Text = Arietta.Localization.Lang.Instance.GamePackPage_GameRunning;
                return;
            }
            if (_pending.Count == 0) return;
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(_storePath, writable: true);
            if (key is null)
            {
                throw new InvalidOperationException(Arietta.Localization.Lang.Instance.GamePackPage_SettingsEmpty);
            }
            var uiOnlyKeys = _rows.Where(r => r.Row.UiOnly).Select(r => r.Row.Key).ToHashSet();
            foreach (var (name, value) in _pending)
            {
                if (uiOnlyKeys.Contains(name) || name.StartsWith("ui:", StringComparison.Ordinal)) continue;
                key.SetValue(name,
                    value is >= int.MinValue and <= int.MaxValue ? (int)value : value,
                    value is >= int.MinValue and <= int.MaxValue ? RegistryValueKind.DWord : RegistryValueKind.QWord);
            }
            key.Flush();
            foreach (var (name, value) in _pending)
            {
                foreach (var (row, _) in _rows.Where(r => r.Row.Key == name))
                {
                    row.Value = value;
                    row.Found = true;
                }
            }
            _pending.Clear();
            _errorText.Text = Arietta.Localization.Lang.Instance.GameSettingPage_SettingNotEffect;
            UpdateApplyButton();
            ShowToast(success: true,
                Arietta.Localization.Lang.Instance.Common_Apply,
                Arietta.Localization.Lang.Instance.GameSettingPage_Applied);
        }
        catch (Exception ex)
        {
            Log.LogError(ex, "Settings apply failed");
            _errorText.Text = ex.Message;
            ShowToast(success: false,
                Arietta.Localization.Lang.Instance.GameSettingPage_ApplyFailed,
                ex.Message);
        }
    }

    private static void ShowToast(bool success, string title, string message)
    {
        try
        {
            Type? toastType = typeof(Arietta.AppConfig).Assembly.GetType("Arietta.Helpers.InAppToast");
            object? main = toastType?.GetProperty("MainWindow",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)?.GetValue(null);
            if (main is null || toastType is null) return;
            string methodName = success ? "Success" : "Error";
            var method = toastType.GetMethod(methodName, new[] { typeof(string), typeof(string) });
            method?.Invoke(main, new object?[] { title, message });
        }
        catch (Exception ex)
        {
            Log.LogWarning(ex, "Toast failed (non-fatal)");
        }
    }

    private static string NormalizeSubKey(string path)
    {
        string p = path.Trim();
        foreach (string prefix in new[] { "HKEY_CURRENT_USER\\", "HKCU\\" })
        {
            if (p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return p[prefix.Length..];
        }
        return p;
    }

    private static Brush SecondaryBrush()
        => Application.Current.Resources.TryGetValue("TextFillColorSecondaryBrush", out object? value)
           && value is Brush brush
            ? brush
            : new SolidColorBrush(Microsoft.UI.Colors.Gray);
}
