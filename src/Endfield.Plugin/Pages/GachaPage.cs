using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Arietta.Core;
using Arietta.PluginApi;
using CommunityToolkit.WinUI.Controls;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.UI;

namespace Endfield.Plugin;

public sealed class GachaPage : Page, IPluginPageInitialize
{
    private const string PackId = "arknights-endfield";

    public const string LangConfigPrefix = "PackGachaLang_";

    public const string VisiblePoolsConfigPrefix = "PackGachaVisiblePools_";

    private const double EntranceDelayMs = 45;

    private static ILogger Log => AppConfig.GetLogger("PluginHost");

    private GamePack? _pack;
    private string? _u8Token;
    private string? _serverId;
    private string? _provider;

    private string _pasteLabel = "";
    private string _pasteHelp = "";
    private string _pastePlaceholder = "";
    private bool _logProbed;
    private bool _suppressAccountChange;
    private bool _suppressLangChange;
    private bool _restoringPools;
    private bool _authRequired;
    private string _authHint = "";
    private string _errorText = "";

    private readonly List<string> _langCodes = [];
    private readonly ObservableCollection<string> _langLabels = [];
    private readonly ObservableCollection<string> _players = [];

    private readonly Dictionary<string, string> _uidToCredential = [];
    private readonly List<PoolCard> _poolCards = [];
    private readonly List<ItemCard> _itemCards = [];
    private readonly Stopwatch _clock = new();
    private DispatcherTimer? _timer;

    private TextBlock _textTitle = null!, _textElapsed = null!, _textErrorEmpty = null!, _textAuthHint = null!;
    private TextBlock _textEmptyTitle = null!, _textDeletePlayer = null!;
    private Button _buttonDeletePlayer = null!, _buttonLegend = null!;
    private FontIcon _iconDeletePlayer = null!, _iconLegend = null!;
    private TextBlock _textRefresh = null!, _textSettings = null!, _textSettingsTitle = null!,
        _textLinkHelp = null!, _textLinkHelpDesc = null!, _textClearCache = null!, _textLanguage = null!,
        _textImportExport = null!, _textExportAs = null!, _textImportRecords = null!, _textHidePools = null!;
    private ComboBox _comboAccount = null!, _comboLang = null!;
    private SplitButton _buttonUpdate = null!;
    private MenuFlyout _menuUpdate = null!;
    private MenuFlyoutItem _menuFullRefresh = null!, _menuLog = null!, _menuPaste = null!, _menuExport = null!;
    private Button _buttonSettings = null!, _buttonClearCache = null!, _buttonImport = null!,
        _buttonPane = null!, _buttonLogin = null!;
    private InfoBar _infoBar = null!;
    private ProgressRing _ringLoad = null!;
    private SplitView _split = null!;
    private ScrollViewer _scrollPools = null!;
    private StackPanel _stackPools = null!, _panelEmpty = null!;
    private ListView _listPoolsSelect = null!;
    private GridView _listItems = null!;

    public GachaPage()
    {

        ProviderData.SetLanguage(GamePack.LanguageTagFor(Arietta.Localization.UiLanguage.Current));
        var root = (Grid)XamlReader.Load(ReadEmbeddedView("Endfield.Plugin.Pages.GachaPage.xaml"));

        root.Opacity = 0;
        Content = root;

        PackNavigationEntrance.ClipToBounds(this);
        var entranceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(EntranceDelayMs) };
        entranceTimer.Tick += (_, _) =>
        {
            entranceTimer.Stop();
            root.Opacity = 1;
            PackNavigationEntrance.PlaySlideUp(root);
        };
        entranceTimer.Start();
        _textTitle = (TextBlock)root.FindName("Text_Title")!;
        _buttonLegend = (Button)root.FindName("Button_Legend")!;
        _iconLegend = (FontIcon)root.FindName("Icon_Legend")!;
        _textElapsed = (TextBlock)root.FindName("Text_Elapsed")!;
        _comboAccount = (ComboBox)root.FindName("Combo_Account")!;
        _buttonUpdate = (SplitButton)root.FindName("Button_Update")!;
        _ringLoad = (ProgressRing)root.FindName("Ring_Load")!;
        _textErrorEmpty = (TextBlock)root.FindName("Text_ErrorEmpty")!;
        _textAuthHint = (TextBlock)root.FindName("Text_AuthHint")!;
        _menuUpdate = (MenuFlyout)root.FindName("Menu_Update")!;
        _menuFullRefresh = (MenuFlyoutItem)root.FindName("Menu_FullRefresh")!;
        _menuLog = (MenuFlyoutItem)root.FindName("Menu_Log")!;
        _menuPaste = (MenuFlyoutItem)root.FindName("Menu_Paste")!;
        _buttonSettings = (Button)root.FindName("Button_Settings")!;
        _buttonClearCache = (Button)root.FindName("Button_ClearCache")!;
        _comboLang = (ComboBox)root.FindName("Combo_GachaLanguage")!;
        _buttonImport = (Button)root.FindName("Button_Import")!;
        _menuExport = (MenuFlyoutItem)root.FindName("Menu_Export")!;
        _listPoolsSelect = (ListView)root.FindName("List_PoolsSelect")!;
        _buttonPane = (Button)root.FindName("Button_Pane")!;
        _infoBar = (InfoBar)root.FindName("InfoBar_Bar")!;
        _split = (SplitView)root.FindName("Split_Items")!;
        _scrollPools = (ScrollViewer)root.FindName("Scroll_Pools")!;
        _stackPools = (StackPanel)root.FindName("Stack_Pools")!;
        _panelEmpty = (StackPanel)root.FindName("Panel_Empty")!;
        _listItems = (GridView)root.FindName("List_Items")!;
        _buttonLogin = (Button)root.FindName("Button_Login")!;
        _textRefresh = (TextBlock)root.FindName("Text_Refresh")!;
        _textSettings = (TextBlock)root.FindName("Text_Settings")!;
        _textSettingsTitle = (TextBlock)root.FindName("Text_SettingsTitle")!;
        _textLinkHelp = (TextBlock)root.FindName("Text_LinkHelp")!;
        _textLinkHelpDesc = (TextBlock)root.FindName("Text_LinkHelpDesc")!;
        _textClearCache = (TextBlock)root.FindName("Text_ClearCache")!;
        _textLanguage = (TextBlock)root.FindName("Text_Language")!;
        _textImportExport = (TextBlock)root.FindName("Text_ImportExport")!;
        _textExportAs = (TextBlock)root.FindName("Text_ExportAs")!;
        _textImportRecords = (TextBlock)root.FindName("Text_ImportRecords")!;
        _textHidePools = (TextBlock)root.FindName("Text_HidePools")!;
        _textDeletePlayer = (TextBlock)root.FindName("Text_DeletePlayer")!;
        _textEmptyTitle = (TextBlock)root.FindName("Text_EmptyTitle")!;
        _buttonDeletePlayer = (Button)root.FindName("Button_DeletePlayer")!;
        _iconDeletePlayer = (FontIcon)root.FindName("Icon_DeletePlayer")!;

        _comboAccount.ItemsSource = _players;
        _comboLang.ItemsSource = _langLabels;
        _split.PaneBackground = ThemeBrush("CustomOverlayAcrylicBrush");
        _textElapsed.Foreground = ThemeBrush("TextFillColorSecondaryBrush");
        _textAuthHint.Foreground = ThemeBrush("TextFillColorTertiaryBrush");
        _textErrorEmpty.Foreground = ThemeBrush("TextFillColorTertiaryBrush");
        ApplyAccentStyle(_buttonPane);
        ApplyAccentStyle(_buttonLogin);

        _buttonLegend.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Brush? legendIcon = ThemeBrush("TextFillColorSecondaryBrush");
        if (legendIcon is not null)
        {
            _iconLegend.Foreground = legendIcon;
        }
        _buttonLegend.Flyout = BuildLegendFlyout();

        Brush? critical = ThemeBrush("SystemFillColorCriticalBrush");
        if (critical is not null)
        {
            _iconDeletePlayer.Foreground = critical;
            _textDeletePlayer.Foreground = critical;
        }
        ApplyTexts();

        _comboAccount.SelectionChanged += Account_SelectionChanged;
        _comboLang.SelectionChanged += Lang_SelectionChanged;
        _buttonUpdate.Click += (_, _) => _ = LoadAsync("incremental");
        _menuFullRefresh.Click += (_, _) => _ = LoadAsync("full");
        _menuLog.Click += Menu_Log_Click;
        _menuPaste.Click += Menu_Paste_Click;
        _menuUpdate.Opening += UpdateMenu_Opening;
        _buttonClearCache.Click += Menu_ClearCache_Click;
        _buttonDeletePlayer.Click += DeletePlayer_Click;
        _menuExport.Click += Menu_Export_Click;
        _buttonImport.Click += Menu_Import_Click;
        _listPoolsSelect.SelectionChanged += PoolsSelect_SelectionChanged;
        _buttonPane.Click += (_, _) => _split.IsPaneOpen = !_split.IsPaneOpen;
        _buttonLogin.Click += (_, _) => _ = LoginAsync();
        _scrollPools.SizeChanged += (_, _) => UpdatePoolColumnWidth();
    }

    public Task InitializeAsync() => LoadAsync();

    private void ApplyTexts()
    {
        var lang = Arietta.Localization.Lang.Instance;
        _textTitle.Text = lang.GachaLogPage_ConveneRecords;
        _textRefresh.Text = lang.GachaLogPage_Refresh;
        _textSettings.Text = lang.SettingPage_AppSettings;
        _comboAccount.PlaceholderText = lang.GachaLogPage_SelectPlayer;
        _menuFullRefresh.Text = lang.GachaLogPage_UpdateAll;
        _menuLog.Text = lang.GachaLogPage_ReadFromLog;
        _textSettingsTitle.Text = lang.GachaLogPage_OtherSettings;
        _textLinkHelp.Text = lang.GachaLogPage_LinkHelp;
        _textLinkHelpDesc.Text = lang.GachaLogPage_LinkHelpDesc;
        _textLinkHelp.Foreground = ThemeBrush("TextFillColorSecondaryBrush");
        _textLinkHelpDesc.Foreground = ThemeBrush("TextFillColorSecondaryBrush");
        _textClearCache.Text = lang.GachaLogPage_ClearLocalCache;
        _textLanguage.Text = lang.GachaLogPage_Language;
        _textImportExport.Text = lang.GachaLogPage_ImportExport;
        _textExportAs.Text = lang.GachaLogPage_ExportAs;
        _menuExport.Text = lang.GachaLogPage_ExportFormatUgf;
        _textImportRecords.Text = lang.GachaLogPage_ImportRecords;
        _textHidePools.Text = lang.GachaLogPage_HidePools;
        _textDeletePlayer.Text = lang.GachaLogPage_DeletePlayer;
        _textEmptyTitle.Text = lang.GachaLogPage_EmptyTitle;
        _buttonLogin.Content = lang.GachaLogPage_LoginCommunity;
        ToolTipService.SetToolTip(_buttonPane, lang.GachaLogPage_ItemStats);
    }

    private Flyout BuildLegendFlyout()
    {
        string lang = ProviderData.Language;
        var panel = new StackPanel { MinWidth = 250, MaxWidth = 320, Spacing = 10 };
        panel.Children.Add(new TextBlock
        {
            Text = PackLang.Text(lang, "gacha.legend.title"),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            IsTextScaleFactorEnabled = false,
        });

        void AddRow(FrameworkElement swatch, string sid)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            swatch.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(swatch, 0);
            row.Children.Add(swatch);
            var desc = new TextBlock
            {
                Text = PackLang.Text(lang, sid),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = ThemeBrush("TextFillColorSecondaryBrush") ?? Res(PackTextSecondary),
                VerticalAlignment = VerticalAlignment.Center,
                IsTextScaleFactorEnabled = false,
            };
            Grid.SetColumn(desc, 1);
            row.Children.Add(desc);
            panel.Children.Add(row);
        }

        TextBlock MarkSwatch(string colorHex) => new()
        {
            Text = "up!",
            FontSize = 12,
            FontStyle = Windows.UI.Text.FontStyle.Italic,
            Foreground = ParseHexBrush(colorHex) ?? Res(PackStar6),
            IsTextScaleFactorEnabled = false,
        };

        AddRow(MarkSwatch(""), "gacha.legend.currentUp");
        AddRow(MarkSwatch("#3BA272"), "gacha.legend.formerUp");
        AddRow(new Image
        {
            Source = PackAsset("assets/gacha/gift.svg"),
            Width = 16,
            Height = 16,
        }, "gacha.legend.free");

        return new Flyout
        {
            Content = panel,
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
        };
    }

    private ImageSource? PackAsset(string packPath)
    {
        if (Pack?.ResolveAssetPath(packPath) is not string file)
        {
            return null;
        }
        return packPath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)
            ? new SvgImageSource(new Uri(file))
            : new BitmapImage(new Uri(file));
    }

    private static string ReadEmbeddedView(string resource)
    {
        using Stream? stream = typeof(GachaPage).Assembly.GetManifestResourceStream(resource);
        if (stream is null)
        {
            throw new InvalidOperationException($"Missing embedded view: {resource}");
        }
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static Brush? ThemeBrush(string key)
        => Application.Current.Resources.TryGetValue(key, out object? value) && value is Brush brush ? brush : null;

    private static void ApplyAccentStyle(Button button)
        => button.Style = Application.Current.Resources.TryGetValue("AccentButtonStyle", out object? style) && style is Style s
            ? s : button.Style;

    private GamePack? Pack => _pack ??= GamePackService.Packs.FirstOrDefault(p => p.Id == PackInfo.Id);

    private async Task LoadAsync(string mode = "cache")
    {
        GamePack? pack = Pack;
        if (pack is null)
        {
            SetError("当前没有选中的游戏包。");
            return;
        }
        SetLoading(true);
        SetError("");
        ReloadAccounts();
        StartClock();
        try
        {
            ProviderData.SetLanguage(GamePack.LanguageTagFor(Arietta.Localization.UiLanguage.Current));

            string credential = PackCredentialStore.ReadCredential(pack);
            if (mode != "cache")
            {
                await EnsureLogTokenAsync();
            }
            var p = new JsonObject
            {

                ["pack_id"] = PackId,
                ["data_dir"] = PackCredentialStore.DataDir(pack),
                ["mode"] = mode,
                ["server"] = pack.ServerCode,

                ["lang"] = SelectedLangCode(),
            };
            if (!string.IsNullOrWhiteSpace(credential))
            {
                p["credential"] = credential;
            }
            if (!string.IsNullOrWhiteSpace(_u8Token))
            {
                p["u8_token"] = _u8Token;
                p["server_id"] = _serverId ?? "1";
                p["provider"] = _provider ?? "hypergryph";
            }
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(180));
            JsonElement model = ParseNode(await GachaMethods.GachaModel(p, cts.Token));
            ApplyModel(model);
        }
        catch (Exception ex)
        {
            Log.LogError(ex, "Pack gacha model failed");

            if (_poolCards.Count == 0)
            {
                _poolCards.Clear();
                _stackPools.Children.Clear();
            }
            SetError(ex.Message);
        }
        finally
        {
            SetLoading(false);
            StopClock();
        }
    }

    private void StartClock()
    {
        _clock.Restart();
        _textElapsed.Text = "同步中… 0s";
        if (_timer is null)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (_, _) => _textElapsed.Text = $"同步中… {_clock.Elapsed.TotalSeconds:F0}s";
        }
        _timer.Start();
    }

    private void StopClock()
    {
        _timer?.Stop();
        _clock.Stop();
        _textElapsed.Text = "";
    }

    private void ReloadAccounts()
    {
        GamePack? pack = Pack;
        if (pack is null)
        {
            return;
        }
        string current = PackCredentialStore.ReadCredential(pack);
        _uidToCredential.Clear();
        _suppressAccountChange = true;
        try
        {
            _players.Clear();
            _comboAccount.SelectedItem = null;
            foreach (PackAccountEntry entry in PackCredentialStore.ReadAccounts(pack))
            {

                if (string.IsNullOrWhiteSpace(entry.Uid) || _uidToCredential.ContainsKey(entry.Uid))
                {
                    continue;
                }
                _uidToCredential[entry.Uid] = entry.Credential;
                _players.Add(entry.Uid);
                if (entry.Credential == current)
                {
                    _comboAccount.SelectedItem = entry.Uid;
                }
            }
        }
        finally
        {
            _suppressAccountChange = false;
        }
    }

    private void Account_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        GamePack? pack = Pack;
        if (_suppressAccountChange || pack is null)
        {
            return;
        }
        if (_comboAccount.SelectedItem is not string uid
            || !_uidToCredential.TryGetValue(uid, out string? credential))
        {
            return;
        }
        if (credential == PackCredentialStore.ReadCredential(pack))
        {
            return;
        }
        PackCredentialStore.SetCredential(pack, credential);
        _ = LoadAsync("cache");
    }

    private string SelectedLangCode()
    {
        GamePack? pack = Pack;
        string? explicitChoice = pack is null ? null : AppConfig.GetConfig(LangConfigPrefix + pack.Id);
        return string.IsNullOrWhiteSpace(explicitChoice)
            ? AnnouncementLanguageSettings.Selected
            : explicitChoice;
    }

    private void Lang_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        GamePack? pack = Pack;
        int index = _comboLang.SelectedIndex;
        if (_suppressLangChange || pack is null || index < 0 || index >= _langCodes.Count)
        {
            return;
        }
        string code = _langCodes[index];

        AppConfig.SetConfig(LangConfigPrefix + pack.Id, code);
        _ = LoadAsync("cache");
    }

    private HashSet<string>? GetVisiblePools()
    {
        GamePack? pack = Pack;
        string? saved = pack is null ? null : AppConfig.GetConfig(VisiblePoolsConfigPrefix + pack.Id);
        if (string.IsNullOrWhiteSpace(saved))
        {
            return null;
        }
        var set = saved.Split(',').ToHashSet();
        return set.Count == 0 ? null : set;
    }

    private void ApplyVisiblePools()
    {
        HashSet<string>? visible = GetVisiblePools();
        _stackPools.Children.Clear();
        foreach (PoolCard card in _poolCards)
        {

            if (visible is null || card.PoolId.Length == 0 || visible.Contains(card.PoolId))
            {
                _stackPools.Children.Add(card.Card);
            }
        }
        UpdatePoolColumnWidth();
    }

    private void InitializePoolVisibility()
    {
        _restoringPools = true;
        try
        {
            _listPoolsSelect.Items.Clear();
            HashSet<string>? visible = GetVisiblePools();
            foreach (PoolCard card in _poolCards)
            {
                var item = new ListViewItem
                {
                    Tag = card,
                    Content = new TextBlock
                    {
                        Text = card.Name,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    },
                };
                item.IsSelected = visible is null || card.PoolId.Length == 0 || visible.Contains(card.PoolId);
                _listPoolsSelect.Items.Add(item);
            }
        }
        finally
        {
            _restoringPools = false;
        }
    }

    private void PoolsSelect_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        GamePack? pack = Pack;
        if (_restoringPools || pack is null)
        {
            return;
        }

        string ids = string.Join(',', _listPoolsSelect.Items.OfType<ListViewItem>()
            .Where(i => i.IsSelected).Select(i => ((PoolCard)i.Tag!).PoolId));
        AppConfig.SetConfig(VisiblePoolsConfigPrefix + pack.Id, ids);
        ApplyVisiblePools();
    }

    private void ApplyModel(JsonElement model)
    {
        _poolCards.Clear();
        _itemCards.Clear();
        _stackPools.Children.Clear();
        _listItems.Items.Clear();

        _authRequired = model.TryGetProperty("authRequired", out JsonElement authEl)
            && authEl.ValueKind == JsonValueKind.True;

        bool needsSync = model.TryGetProperty("needsSync", out JsonElement syncEl)
            && syncEl.ValueKind == JsonValueKind.True;
        _authHint = needsSync ? Str(model, "syncHint") : Str(model, "authHint");

        if (model.TryGetProperty("sync", out JsonElement syncDecl))
        {
            bool canLog = syncDecl.TryGetProperty("log", out JsonElement logEl)
                && logEl.ValueKind == JsonValueKind.True;
            _menuLog.Visibility = canLog ? Visibility.Visible : Visibility.Collapsed;
            if (syncDecl.TryGetProperty("paste", out JsonElement pasteEl)
                && pasteEl.ValueKind == JsonValueKind.Object)
            {
                _pasteLabel = Str(pasteEl, "label");
                _pasteHelp = Str(pasteEl, "help");
                _pastePlaceholder = Str(pasteEl, "placeholder");
                _menuPaste.Text = _pasteLabel;
                _menuPaste.Visibility = Visibility.Visible;
            }
            else
            {
                _menuPaste.Visibility = Visibility.Collapsed;
            }
        }

        if (model.TryGetProperty("languages", out JsonElement langs)
            && langs.ValueKind == JsonValueKind.Array)
        {
            _suppressLangChange = true;
            _langCodes.Clear();
            _langLabels.Clear();
            string current = Str(model, "language");
            if (string.IsNullOrWhiteSpace(current))
            {
                current = SelectedLangCode();
            }
            int selectedIndex = 0;
            foreach (JsonElement lang in langs.EnumerateArray())
            {
                string code = Str(lang, "code");
                string label = Str(lang, "label");
                if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(label))
                {
                    continue;
                }
                if (string.Equals(code, current, StringComparison.OrdinalIgnoreCase))
                {
                    selectedIndex = _langLabels.Count;
                }
                _langCodes.Add(code);
                _langLabels.Add(label);
            }
            if (_comboLang.SelectedIndex != selectedIndex)
            {
                _comboLang.SelectedIndex = selectedIndex;
            }
            _suppressLangChange = false;
        }

        if (!_authRequired && model.TryGetProperty("account", out JsonElement accountInfo))
        {
            GamePack? pack = Pack;
            string uid = Str(accountInfo, "uid");
            string credential = pack is null ? "" : PackCredentialStore.ReadCredential(pack);

            if (pack is not null && !string.IsNullOrWhiteSpace(uid) && !string.IsNullOrWhiteSpace(credential)
                && !PackCredentialStore.ReadAccounts(pack).Any(a => a.Credential != credential && a.Uid == uid))
            {
                PackCredentialStore.UpdateAccountInfo(pack, credential, "", "", 0, uid);
            }
        }

        if (model.TryGetProperty("pools", out JsonElement pools))
        {
            foreach (JsonElement p in pools.EnumerateArray())
            {
                _poolCards.Add(BuildPoolCard(p));
            }
        }
        if (model.TryGetProperty("items", out JsonElement cards))
        {
            foreach (JsonElement c in cards.EnumerateArray())
            {
                _itemCards.Add(BuildItemCard(c));
            }
        }

        ApplyVisiblePools();
        InitializePoolVisibility();
        foreach (ItemCard card in _itemCards)
        {
            _listItems.Items.Add(card.View);
        }
        ReloadAccounts();
        UpdateChrome();
    }

    private void UpdatePoolColumnWidth()
    {
        double viewport = _scrollPools.ViewportWidth;
        if (viewport <= 0)
        {
            viewport = _scrollPools.ActualWidth;
        }
        if (viewport <= 0 || _poolCards.Count == 0)
        {
            return;
        }
        const int visibleColumns = 4;
        const double sideMargin = 48;
        const double gap = 12;
        double width = (viewport - sideMargin - gap * (visibleColumns - 1)) / visibleColumns;
        width = Math.Clamp(Math.Floor(width), 240, 360);
        foreach (PoolCard card in _poolCards)
        {
            card.Card.Width = width;
        }
    }

    private PoolCard BuildPoolCard(JsonElement p)
    {
        var card = new PoolCard
        {
            PoolId = Str(p, "id"),
            Name = Str(p, "name"),
            Total = Str(p, "total"),
        };

        Border root = new()
        {
            CornerRadius = new CornerRadius(8),
            BorderBrush = Res(PackDivider),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10),
            RequestedTheme = ElementTheme.Dark,
            Background = ThemeBrush("CustomOverlayAcrylicBrush") ?? CacheBrush(ref _cardBg, a: 0x28),
        };
        var body = new StackPanel();

        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock
        {
            Text = card.Name,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = Res(PackTextPrimary),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        TextBlock total = new()
        {
            Text = card.Total,
            FontSize = 16,
            Foreground = Res(PackTextPrimary),
        };
        Grid.SetColumn(total, 1);
        head.Children.Add(total);
        body.Children.Add(head);

        body.Children.Add(new TextBlock
        {
            Text = Str(p, "range"),
            MinHeight = 14,
            FontSize = 12,
            Foreground = Res(PackTextSecondary),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        body.Children.Add(new Border
        {
            Height = 1,
            Margin = new Thickness(0, 6, 0, 4),
            Background = Res(PackDivider),
        });

        if (p.TryGetProperty("rows", out JsonElement rows))
        {
            foreach (JsonElement r in rows.EnumerateArray())
            {
                string color = Str(r, "color");
                var fg = color switch
                {
                    "avg" => Res(PackStarAvg),
                    "s6" => Res(PackStar6),
                    "s5" => Res(PackStar5),
                    "s4" => Res(PackStar4),
                    _ => Res(PackTextPrimary),
                };
                var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new TextBlock { Text = Str(r, "label"), FontSize = 12, Foreground = fg });
                TextBlock value = new()
                {
                    Text = Str(r, "value"),
                    FontSize = 12,
                    Foreground = fg,
                };
                Grid.SetColumn(value, 1);
                row.Children.Add(value);
                body.Children.Add(row);
            }
        }

        int point = Int(p, "pityPoint", 66);
        int guarantee = Int(p, "pityGuarantee", 80);
        var seg = new Segmented { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Top };
        seg.Items.Add(new SegmentedItem
        {
            Content = new TextBlock
            {
                Text = "6★",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = Res(PackStar6),
            },
        });
        seg.Items.Add(new SegmentedItem
        {
            Content = new TextBlock
            {
                Text = "5★",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = Res(PackStar5),
            },
        });

        card.List6 = new StackPanel { Margin = new Thickness(0, 2, 0, 0) };
        card.List5 = new StackPanel { Margin = new Thickness(0, 2, 0, 0) };

        var pivot = new Pivot { SelectedIndex = 0 };
        pivot.Resources["PivotItemMargin"] = new Thickness(0);
        pivot.Resources["PivotHeaderItemMargin"] = new Thickness(12, 0, 12, 0);
        var headerStyle = new Style(typeof(PivotHeaderItem));
        if (Application.Current?.Resources.TryGetValue("DefaultPivotHeaderItemStyle", out object? baseStyle) == true
            && baseStyle is Style inherited)
        {
            headerStyle.BasedOn = inherited;
        }
        headerStyle.Setters.Add(new Setter(FrameworkElement.HeightProperty, 36d));
        pivot.Resources[typeof(PivotHeaderItem)] = headerStyle;

        pivot.Items.Add(new PivotItem { Content = card.List6 });
        pivot.Items.Add(new PivotItem { Content = card.List5 });

        seg.SelectedIndex = 0;
        seg.SelectionChanged += (_, _) =>
        {
            int index = Math.Clamp(seg.SelectedIndex, 0, 1);
            if (pivot.SelectedIndex != index) pivot.SelectedIndex = index;
        };
        pivot.SelectionChanged += (_, _) =>
        {
            int index = Math.Clamp(pivot.SelectedIndex, 0, 1);
            if (seg.SelectedIndex != index) seg.SelectedIndex = index;
        };

        if (p.TryGetProperty("tabs", out JsonElement tabs))
        {
            int index = 0;
            foreach (JsonElement tab in tabs.EnumerateArray())
            {
                StackPanel target = index++ == 0 ? card.List6 : card.List5;
                if (!tab.TryGetProperty("items", out JsonElement items))
                {
                    continue;
                }
                foreach (JsonElement it in items.EnumerateArray())
                {
                    target.Children.Add(BuildBarRow(it, point, guarantee));
                }
            }
        }

        var rarityGrid = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        rarityGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rarityGrid.Children.Add(pivot);
        rarityGrid.Children.Add(seg);
        body.Children.Add(rarityGrid);
        root.Child = body;
        card.Card = root;
        return card;
    }

    private Grid BuildBarRow(JsonElement it, int point, int guarantee)
    {
        int pity = Int(it, "pity", 0);
        bool up = it.TryGetProperty("up", out JsonElement upEl) && upEl.ValueKind == JsonValueKind.True;
        bool current = it.TryGetProperty("current", out JsonElement curEl) && curEl.ValueKind == JsonValueKind.True;

        string markColor = Str(it, "markColor");
        string mark = Str(it, "mark");
        if (mark.Length == 0 && up)
        {
            mark = "up!";
        }
        Brush markBrush = ParseHexBrush(markColor) ?? Res(PackStar6);
        ImageSource? icon = string.IsNullOrEmpty(Str(it, "icon")) ? null : IconImage(Str(it, "icon"));

        var row = new Grid { Height = 30 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        var auto = new ColumnDefinition { Width = GridLength.Auto, MinWidth = 24 };
        row.ColumnDefinitions.Add(auto);

        var avatar = new Border
        {
            Width = 28,
            Height = 28,
            Margin = new Thickness(0, 0, 4, 0),
            CornerRadius = new CornerRadius(4),
            Visibility = current ? Visibility.Collapsed : Visibility.Visible,
        };
        if (icon is not null)
        {
            avatar.Child = new Image { Source = icon, Stretch = Stretch.UniformToFill };
        }
        row.Children.Add(avatar);

        var barWrap = new Grid { Margin = new Thickness(-4, 0, -4, 0) };
        barWrap.Children.Add(new Border
        {
            Height = 22,
            VerticalAlignment = VerticalAlignment.Center,
            Background = CreateBarBrush(pity, Int(it, "pityPoint", point), Int(it, "pityGuarantee", guarantee)),
            CornerRadius = new CornerRadius(2),
        });
        barWrap.Children.Add(new TextBlock
        {
            Text = Str(it, "name"),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13,
            Foreground = Res(PackTextPrimary),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        var col1 = (FrameworkElement)barWrap;
        Grid.SetColumn(col1, 1);
        row.Children.Add(col1);

        if (mark.Length > 0)
        {
            TextBlock markText = new()
            {
                Text = mark,
                FontSize = 12,
                FontStyle = Windows.UI.Text.FontStyle.Italic,
                Foreground = markBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(markText, 2);
            row.Children.Add(markText);
        }
        else if (markColor.Length > 0)
        {
            var giftIcon = new Image
            {
                Source = PackAsset("assets/gacha/gift.svg"),
                Width = 16,
                Height = 16,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(giftIcon, 2);
            row.Children.Add(giftIcon);
        }

        TextBlock pityText = new()
        {
            Text = pity.ToString(),
            FontSize = 13,
            Foreground = Res(PackTextPrimary),
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(pityText, 3);
        row.Children.Add(pityText);

        ToolTipService.SetToolTip(row, Str(it, "time"));
        return row;
    }

    private ItemCard BuildItemCard(JsonElement c)
    {
        int quality = Int(c, "quality", 5);
        string iconPath = Str(c, "icon");
        ImageSource? icon = string.IsNullOrEmpty(iconPath) ? null : IconImage(iconPath);
        Brush qualityBrush = quality >= 6
            ? Res(PackStar6)
            : quality >= 5
                ? Res(PackStar5)
                : Res(PackStar4);

        var view = new StackPanel { Width = 80, Margin = new Thickness(4, 2, 4, 2), Spacing = 3 };
        var grid = new Grid { Height = 80, CornerRadius = new CornerRadius(8) };
        grid.Children.Add(new Border
        {
            Background = ThemeBrush("CardStrokeColorDefaultBrush") ?? CacheBrush(ref _cardStroke, a: 0x14),
            BorderBrush = ThemeBrush("CardStrokeColorDefaultBrush") ?? CacheBrush(ref _cardStroke, a: 0x14),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
        });
        if (icon is not null)
        {
            grid.Children.Add(new Image { Source = icon, Stretch = Stretch.UniformToFill });
        }
        else
        {
            grid.Children.Add(new TextBlock
            {
                Text = Str(c, "name"),
                Margin = new Thickness(4, 0, 4, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12,
                Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            });
        }
        grid.Children.Add(new Border
        {
            Height = 3,
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = qualityBrush,
            CornerRadius = new CornerRadius(0, 0, 8, 8),
        });
        view.Children.Add(grid);
        view.Children.Add(new TextBlock
        {
            Text = Str(c, "count"),
            HorizontalAlignment = HorizontalAlignment.Center,
            FontSize = 11,
            Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
        });
        return new ItemCard { View = view };
    }

    private bool HasData => _poolCards.Count > 0;

    private void SetLoading(bool loading)
    {

        _ringLoad.IsActive = loading;
        _ringLoad.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        _buttonUpdate.IsEnabled = !loading;
    }

    private void SetError(string message)
    {
        _errorText = message;
        UpdateChrome();
    }

    private void UpdateChrome()
    {
        bool hasData = HasData;
        bool hasError = !string.IsNullOrWhiteSpace(_errorText);
        _scrollPools.Visibility = hasData ? Visibility.Visible : Visibility.Collapsed;
        _panelEmpty.Visibility = hasData ? Visibility.Collapsed : Visibility.Visible;
        _buttonPane.IsEnabled = _itemCards.Count > 0;

        _infoBar.IsOpen = hasError && hasData;
        _infoBar.Message = _errorText;

        TextBlock hint = _textAuthHint;
        hint.Text = _authHint;
        hint.Visibility = hasData || string.IsNullOrWhiteSpace(_authHint) ? Visibility.Collapsed : Visibility.Visible;
        _textErrorEmpty.Text = _errorText;
        _textErrorEmpty.Visibility = hasData || !hasError ? Visibility.Collapsed : Visibility.Visible;
        _buttonLogin.Visibility = hasData || !_authRequired ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ClearContent()
    {
        _poolCards.Clear();
        _itemCards.Clear();
        _stackPools.Children.Clear();
        _listItems.Items.Clear();
    }

    private void UpdateMenu_Opening(object? sender, object e)
    {
        double width = _buttonUpdate.ActualWidth;
        if (width <= 0)
        {
            return;
        }
        _menuFullRefresh.MinWidth = width;
        _menuLog.MinWidth = width;
        _menuPaste.MinWidth = width;
    }

    private async Task EnsureLogTokenAsync()
    {
        if (_logProbed || _pack is null)
        {
            return;
        }
        _logProbed = true;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            JsonElement auth = ParseNode(await LauncherMethods.GachaUrl(new JsonObject(), cts.Token));
            _u8Token = Str(auth, "u8_token");
            _serverId = Str(auth, "server_id");
            _provider = Str(auth, "provider");
        }
        catch (Exception ex)
        {
            Log.LogDebug(ex, "Gacha log token probe skipped");
        }
    }

    private async void Menu_Log_Click(object sender, RoutedEventArgs e)
    {
        if (_pack is null)
        {
            return;
        }
        try
        {
            _logProbed = false;
            await EnsureLogTokenAsync();
            if (string.IsNullOrWhiteSpace(_u8Token))
            {
                SetError("没有从本地日志拿到可用的凭证。");
                return;
            }
            await LoadAsync("incremental");
        }
        catch (Exception ex)
        {
            SetError(ex.Message);
        }
    }

    private async void Menu_Paste_Click(object sender, RoutedEventArgs e)
    {
        if (_pack is null)
        {
            return;
        }
        try
        {
            var input = new TextBox
            {
                PlaceholderText = _pastePlaceholder,
                TextWrapping = TextWrapping.Wrap,
                AcceptsReturn = false,
            };
            var lang = Arietta.Localization.Lang.Instance;
            var dialog = new ContentDialog
            {
                Title = _pasteLabel,

                Content = new StackPanel
                {
                    MaxWidth = 360,
                    Spacing = 10,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = _pasteHelp,
                            FontSize = 12,
                            Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray),
                            TextWrapping = TextWrapping.Wrap,
                        },
                        input,
                    },
                },
                PrimaryButtonText = lang.Common_Confirm,
                CloseButtonText = lang.Common_Cancel,
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = XamlRoot,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary
                || input.Text.Trim() is not { Length: > 0 } url)
            {
                return;
            }
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            JsonElement auth = ParseNode(await LauncherMethods.GachaUrl(
                new JsonObject { ["url"] = url.Trim() }, cts.Token));
            _u8Token = Str(auth, "u8_token");
            _serverId = Str(auth, "server_id");
            _provider = Str(auth, "provider");
            _logProbed = true;
            await LoadAsync("incremental");
        }
        catch (Exception ex)
        {
            SetError(ex.Message);
        }
    }

    private async void Menu_ClearCache_Click(object sender, RoutedEventArgs e)
    {
        GamePack? pack = Pack;
        if (pack is null)
        {
            return;
        }
        try
        {

            foreach (string name in Arietta.Features.GamePacks.PackDataStore.List(PackId, "gacha-"))
            {
                if (name == "gacha-names-live.json") continue;
                Arietta.Features.GamePacks.PackDataStore.Delete(PackId, name);
            }

            string dir = PackCredentialStore.DataDir(pack);
            if (Directory.Exists(dir))
            {
                foreach (string file in Directory.GetFiles(dir, "gacha-*.json"))
                {
                    File.Delete(file);
                }
            }
            await LoadAsync("full");
        }
        catch (Exception ex)
        {
            Log.LogError(ex, "Clear gacha cache failed");
            SetError(ex.Message);
        }
    }

    private JsonObject GachaParams()
    {
        var p = new JsonObject
        {
            ["pack_id"] = PackId,
            ["data_dir"] = PackCredentialStore.DataDir(_pack!),
            ["lang"] = SelectedLangCode(),
        };
        string credential = PackCredentialStore.ReadCredential(_pack!);
        if (!string.IsNullOrWhiteSpace(credential))
        {
            p["credential"] = credential;
        }
        if (!string.IsNullOrWhiteSpace(_u8Token))
        {
            p["u8_token"] = _u8Token;
            p["server_id"] = _serverId ?? "1";
            p["provider"] = _provider ?? "hypergryph";
        }
        return p;
    }

    private async void Menu_Export_Click(object sender, RoutedEventArgs e)
    {
        if (_pack is null)
        {
            return;
        }
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            JsonElement result = ParseNode(await GachaMethods.GachaExport(GachaParams(), cts.Token));
            var picker = new Windows.Storage.Pickers.FileSavePicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, MainWindowHandle());
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary;
            string uid = Str(result, "uid");
            picker.SuggestedFileName = string.IsNullOrWhiteSpace(uid)
                ? $"GachaLog_{DateTime.Now:yyyyMMdd_HHmm}"
                : $"GachaLog_{uid}_{DateTime.Now:yyyyMMdd_HHmm}";
            picker.FileTypeChoices.Add("JSON", [".json"]);
            var file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            await Windows.Storage.FileIO.WriteTextAsync(file, JsonSerializer.Serialize(
                result.GetProperty("ugf"), new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                }));
        }
        catch (Exception ex)
        {
            SetError(ex.Message);
        }
    }

    private async void Menu_Import_Click(object sender, RoutedEventArgs e)
    {
        if (_pack is null)
        {
            return;
        }
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, MainWindowHandle());
            picker.FileTypeFilter.Add(".json");
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary;
            var file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }
            string json = await Windows.Storage.FileIO.ReadTextAsync(file);
            JsonObject req = GachaParams();
            req["ugf"] = json;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            JsonElement result = ParseNode(await GachaMethods.GachaImport(req, cts.Token));
            await LoadAsync("cache");
            SetError(Str(result, "message"));
        }
        catch (Exception ex)
        {
            SetError(ex.Message);
        }
    }

    private void DeletePlayer_Click(object sender, RoutedEventArgs e) => _ = DeletePlayerAsync();

    private async Task DeletePlayerAsync()
    {
        GamePack? pack = Pack;
        if (pack is null || _comboAccount.SelectedItem is not string uid
            || !_uidToCredential.TryGetValue(uid, out string? credential))
        {
            return;
        }
        var lang = Arietta.Localization.Lang.Instance;
        var dialog = new ContentDialog
        {
            Title = lang.GachaLogPage_DeletePlayer,
            Content = string.Format(lang.GachaDeleteWindow_DeleteConfirmText, uid),
            PrimaryButtonText = lang.GachaLogPage_Delete,
            CloseButtonText = lang.Common_Cancel,
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }
        try
        {

            string seed = string.IsNullOrWhiteSpace(credential) ? _u8Token ?? "" : credential;
            if (string.IsNullOrWhiteSpace(seed))
            {
                return;
            }
            GachaMethods.DeleteRecords(PackId, seed);
            await LoadAsync("cache");
        }
        catch (Exception ex)
        {
            Log.LogError(ex, "Delete gacha records failed");
            SetError(ex.Message);
        }
    }

    private async Task LoginAsync()
    {
        GamePack? pack = Pack;
        if (pack is null)
        {
            return;
        }
        try
        {

            string label = "";
            string help = "";
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                JsonElement community = ParseNode(await SklandMethods.CommunityModel(
                    new JsonObject { ["pack_id"] = PackId }, cts.Token));
                if (community.TryGetProperty("credential", out JsonElement cred)
                    && cred.ValueKind == JsonValueKind.Object)
                {
                    label = Str(cred, "label");
                    help = Str(cred, "help");
                }
            }
            catch (Exception ex)
            {
                Log.LogDebug(ex, "Read credential labels failed");
            }
            var dialog = new PackCommunityLoginDialog(XamlRoot, pack, label, help);
            string? credential = await dialog.ShowAsync();
            if (string.IsNullOrEmpty(credential))
            {
                return;
            }
            PackCredentialStore.SetCredential(pack, credential);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            Log.LogError(ex, "Pack gacha login failed");
            SetError(ex.Message);
        }
    }

    private static IntPtr MainWindowHandle()
    {
        try
        {
            Type? winType = typeof(AppConfig).Assembly.GetType("Arietta.Features.ViewHost.MainWindow");
            object? main = winType?.GetProperty("Current",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)?.GetValue(null);
            if (main is Microsoft.UI.Xaml.Window window)
            {
                IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
                if (hwnd != IntPtr.Zero)
                {
                    return hwnd;
                }
            }
        }
        catch { }

        IntPtr best = IntPtr.Zero;
        long bestArea = 0;
        uint pid = (uint)Environment.ProcessId;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out uint wpid);
            if (wpid != pid || !IsWindowVisible(h))
            {
                return true;
            }
            if (!GetWindowRect(h, out RECT rc))
            {
                return true;
            }
            long area = (long)(rc.Right - rc.Left) * (rc.Bottom - rc.Top);
            if (area > bestArea)
            {
                bestArea = area;
                best = h;
            }
            return true;
        }, IntPtr.Zero);
        return best;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    private static JsonElement ParseNode(object result)
    {
        JsonObject node = (JsonObject)result;
        return JsonDocument.Parse(node.ToJsonString()).RootElement.Clone();
    }

    private static string Str(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out JsonElement v))
        {
            return "";
        }
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? "",
            JsonValueKind.Number => v.ToString(),
            _ => "",
        };
    }

    private static int Int(JsonElement e, string name, int fallback) =>
        e.TryGetProperty(name, out JsonElement v) && v.TryGetInt32(out int n) ? n : fallback;

    private static ImageSource? IconImage(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }
        try
        {
            return GachaIcon.FromFile(path);
        }
        catch
        {
            return null;
        }
    }

    private static Brush CreateBarBrush(int pity, int point, int guarantee)
    {
        double offset = Math.Clamp((double)pity / Math.Max(1, guarantee), 0, 1);
        Color color = pity < point
            ? Color.FromArgb(0xFF, 0x00, 0xE0, 0x79)
            : Color.FromArgb(0xFF, 0xC8, 0x3C, 0x23);
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0),
            Opacity = 0.4,
        };
        brush.GradientStops.Add(new GradientStop { Color = color, Offset = 0 });
        brush.GradientStops.Add(new GradientStop { Color = color, Offset = offset });
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0, 0, 0, 0), Offset = offset });
        return brush;
    }

    private static Brush? ParseHexBrush(string hex)
    {
        if (hex.Length == 7 && hex[0] == '#'
            && byte.TryParse(hex.AsSpan(1, 2), System.Globalization.NumberStyles.HexNumber, null, out var r)
            && byte.TryParse(hex.AsSpan(3, 2), System.Globalization.NumberStyles.HexNumber, null, out var g)
            && byte.TryParse(hex.AsSpan(5, 2), System.Globalization.NumberStyles.HexNumber, null, out var b))
        {
            return new SolidColorBrush(Color.FromArgb(0xFF, r, g, b));
        }
        return null;
    }

    private const string PackDivider = "PackDivider";
    private const string PackTextPrimary = "PackTextPrimary";
    private const string PackTextSecondary = "PackTextSecondary";
    private const string PackStar6 = "PackStar6";
    private const string PackStar5 = "PackStar5";
    private const string PackStar4 = "PackStar4";
    private const string PackStarAvg = "PackStarAvg";

    private Brush? _packDivider, _packTextPrimary, _packTextSecondary,
        _packStar6, _packStar5, _packStar4, _packStarAvg, _cardBg, _cardStroke;

    private Brush Res(string key) => key switch
    {
        PackDivider => CacheBrush(ref _packDivider, a: 0x26),
        PackTextPrimary => CacheBrush(ref _packTextPrimary, 0xF2, 0xF2, 0xF2),
        PackTextSecondary => CacheBrush(ref _packTextSecondary, 0xA6, 0xA6, 0xA6),
        PackStar6 => CacheBrush(ref _packStar6, 0xFF, 0x5C, 0x5C),
        PackStar5 => CacheBrush(ref _packStar5, 0xFF, 0xD7, 0x51),
        PackStar4 => CacheBrush(ref _packStar4, 0xA9, 0x7E, 0xE3),
        PackStarAvg => CacheBrush(ref _packStarAvg, 0x3B, 0xA2, 0x72),
        _ => new SolidColorBrush(Microsoft.UI.Colors.Transparent),
    };

    private Brush CacheBrush(ref Brush? field, byte r = 0xFF, byte g = 0xFF, byte b = 0xFF, byte a = 0xFF)
        => field ??= new SolidColorBrush(Color.FromArgb(a, r, g, b));

    private sealed class PoolCard
    {
        public string PoolId = "";
        public string Name = "";
        public string Total = "";
        public Border Card = null!;
        public StackPanel List6 = null!;
        public StackPanel List5 = null!;
    }

    private sealed class ItemCard
    {
        public StackPanel View = null!;
    }
}
