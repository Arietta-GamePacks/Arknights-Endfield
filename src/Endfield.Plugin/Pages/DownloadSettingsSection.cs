using Arietta.PluginApi;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using System;
using System.Threading.Tasks;

namespace Endfield.Plugin.Pages;

public sealed class DownloadSettingsSection : UserControl, IPluginPageInitialize, IPackSettingSection
{
    private readonly ToggleSwitch _toggleSystemUnzip = new();
    private readonly Slider _sliderExtractCores = new();
    private readonly StackPanel _panelExtractCores = new();
    private bool _restoring;

    private string _packId = "";
    public string PackId { set => _packId = value ?? ""; }

    private string UseSystemUnzipKey => $"PackUseSystemUnzip_{_packId}";
    private string ExtractCoresKey => $"PackExtractCores_{_packId}";

    public DownloadSettingsSection()
    {

        ProviderData.SetLanguage(Arietta.Core.GamePack.LanguageTagFor(Arietta.Localization.UiLanguage.Current));
        BuildUi();
    }

    private void BuildUi()
    {

        var left = new StackPanel { Spacing = 8 };
        left.Children.Add(BuildTitleWithInfo(Lang.Instance.FilePage_SystemUnzip));
        left.Children.Add(new TextBlock
        {
            MaxWidth = 680,
            HorizontalAlignment = HorizontalAlignment.Left,
            FontSize = 12,
            Foreground = SecondaryBrush(),
            IsTextScaleFactorEnabled = false,
            Text = Lang.Instance.FilePage_SystemUnzipDesc,
            TextWrapping = TextWrapping.Wrap,
        });
        _toggleSystemUnzip.Margin = new Thickness(0, 4, 0, -6);
        _toggleSystemUnzip.OffContent = Lang.Instance.FilePage_Disabled;
        _toggleSystemUnzip.OnContent = Lang.Instance.FilePage_Enabled;
        _toggleSystemUnzip.Toggled += ToggleSystemUnzip_Toggled;
        left.Children.Add(_toggleSystemUnzip);

        _panelExtractCores.Spacing = 8;
        _panelExtractCores.Margin = new Thickness(0, 0, 24, 0);
        _panelExtractCores.Children.Add(BuildTitleWithInfo(Lang.Instance.FilePage_ExtractThreads));
        _panelExtractCores.Children.Add(new TextBlock
        {
            FontSize = 12,
            Foreground = SecondaryBrush(),
            IsTextScaleFactorEnabled = false,
            Text = Lang.Instance.FilePage_ExtractThreadsDesc,
            TextWrapping = TextWrapping.Wrap,
        });
        _sliderExtractCores.MinWidth = 0;
        _sliderExtractCores.Margin = new Thickness(0, 4, 0, -6);
        _sliderExtractCores.StepFrequency = 1;
        _sliderExtractCores.TickPlacement = TickPlacement.Outside;
        if (Application.Current.Resources.TryGetValue("FatSliderStyle", out object? styleRes)
            && styleRes is Style fatSlider)
        {
            _sliderExtractCores.Style = fatSlider;
        }
        _sliderExtractCores.ValueChanged += SliderExtractCores_ValueChanged;
        _panelExtractCores.Children.Add(_sliderExtractCores);

        var grid = new Grid { ColumnSpacing = 48 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(left);
        Grid.SetColumn(_panelExtractCores, 1);
        grid.Children.Add(_panelExtractCores);
        Content = grid;
    }

    private static FrameworkElement BuildTitleWithInfo(string title)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 18,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            IsTextScaleFactorEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var infoButton = new Button
        {
            Padding = new Thickness(6, 2, 6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Content = new FontIcon
            {
                Glyph = "\uE946",
                FontSize = 14,
                Foreground = SecondaryBrush(),
            },
        };
        var flyout = new Flyout
        {
            Content = BuildSourceTip(),
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
        };
        infoButton.Flyout = flyout;
        row.Children.Add(infoButton);
        return row;
    }

    private static TextBlock BuildSourceTip()
    {
        bool zh = ProviderData.Language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        var text = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 260,
            IsTextScaleFactorEnabled = false,
        };
        text.Inlines.Add(new Run { Text = zh ? "该选项由 " : "This option is provided by " });
        text.Inlines.Add(new Run
        {
            Text = zh ? "明日方舟：终末地" : "Arknights: Endfield",
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = AccentBrush(),
        });
        text.Inlines.Add(new Run { Text = zh ? " 提供" : "" });
        return text;
    }

    private static Brush AccentBrush()
    {
        if (Application.Current.Resources.TryGetValue("AccentTextFillColorPrimaryBrush", out object? value)
            && value is Brush brush)
        {
            return brush;
        }
        return new SolidColorBrush(
            (Windows.UI.Color)Application.Current.Resources["SystemAccentColor"]);
    }

    public Task InitializeAsync()
    {
        RefreshSystemUnzip();
        RefreshExtractCores();
        return Task.CompletedTask;
    }

    private void RefreshSystemUnzip()
    {
        _restoring = true;
        _toggleSystemUnzip.IsOn = AppConfig.GetConfig(UseSystemUnzipKey) == "1";
        _restoring = false;
        UpdateExtractCoresVisibility();
    }

    private void RefreshExtractCores()
    {
        _restoring = true;
        int cores = Environment.ProcessorCount;
        _sliderExtractCores.Minimum = 1;
        _sliderExtractCores.Maximum = cores;
        _sliderExtractCores.TickFrequency = Math.Max(1, (int)Math.Ceiling(cores / 16.0));
        _sliderExtractCores.Value = int.TryParse(AppConfig.GetConfig(ExtractCoresKey), out int saved)
            ? Math.Clamp(saved, 1, cores)
            : cores;
        _restoring = false;
    }

    private void ToggleSystemUnzip_Toggled(object sender, RoutedEventArgs e)
    {
        if (_restoring)
        {
            return;
        }
        AppConfig.SetConfig(UseSystemUnzipKey, _toggleSystemUnzip.IsOn ? "1" : "0");
        UpdateExtractCoresVisibility();
    }

    private void SliderExtractCores_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_restoring || double.IsNaN(e.NewValue))
        {
            return;
        }
        AppConfig.SetConfig(ExtractCoresKey, ((int)Math.Round(e.NewValue)).ToString());
    }

    private void UpdateExtractCoresVisibility()
        => _panelExtractCores.Visibility = _toggleSystemUnzip.IsOn ? Visibility.Collapsed : Visibility.Visible;

    private static Microsoft.UI.Xaml.Media.Brush SecondaryBrush()
        => Application.Current.Resources.TryGetValue("TextFillColorSecondaryBrush", out object? value)
            && value is Brush brush
                ? brush
                : new SolidColorBrush(Microsoft.UI.Colors.Gray);
}
