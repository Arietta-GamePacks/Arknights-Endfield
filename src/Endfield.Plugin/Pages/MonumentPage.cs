using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Arietta.Core;
using Arietta.PluginApi;
using CommunityToolkit.WinUI.Controls;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Endfield.Plugin;

public sealed class MonumentPage : Page, IPluginPageInitialize, IPluginPanelContent
{
    private static ILogger Log => Arietta.AppConfig.GetLogger("PluginHost");

    private Dictionary<string, string> _strings = new();
    private SeriesVm? _current;
    private string _modeKey = "";
    private bool _suppressSeg;
    private Button _capsule = null!;
    private Segmented _segMode = null!;
    private bool _isLevel2;

    private StackPanel _stackActions = null!, _stackContent = null!, _listSeries = null!, _listStages = null!;
    private ScrollViewer _scrollContent = null!;
    private TextBlock _textTitle = null!, _textError = null!;
    private StackPanel _panelMode = null!;
    private Image _imgMode = null!;
    private ProgressRing _ringLoad = null!;

    public MonumentPage()
    {

        ProviderData.SetLanguage(GamePack.LanguageTagFor(Arietta.Localization.UiLanguage.Current));
        var root = (Grid)XamlReader.Load(ReadEmbeddedView("Endfield.Plugin.Pages.MonumentPage.xaml"));
        Content = root;
        _stackActions = (StackPanel)root.FindName("Stack_Actions")!;
        _textTitle = (TextBlock)root.FindName("Text_Title")!;
        _panelMode = (StackPanel)root.FindName("Panel_Mode")!;
        _imgMode = (Image)root.FindName("Img_Mode")!;
        _stackContent = (StackPanel)root.FindName("Stack_Content")!;
        _scrollContent = (ScrollViewer)root.FindName("Scroll_Content")!;
        _textError = (TextBlock)root.FindName("Text_Error")!;
        _listSeries = (StackPanel)root.FindName("List_Series")!;
        _listStages = (StackPanel)root.FindName("List_Stages")!;
        _ringLoad = (ProgressRing)root.FindName("Ring_Load")!;

        _segMode = new Segmented();
        _segMode.SelectionChanged += Seg_Mode_SelectionChanged;
        _panelMode.Children.Add(_segMode);

        _capsule = BuildCapsuleButton();
        _stackActions.Children.Add(_capsule);

    }

    public string PanelId { get; set; } = "";
    public string PanelJson { get; set; } = "";
    public string Error { get; set; } = "";
    private string _placeholder = "";

    public Task InitializeAsync()
    {

        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(PanelJson) ? "{}" : PanelJson);
            _textTitle.Text = ProviderUtil.GetString(doc.RootElement, "title");
            _placeholder = ProviderUtil.GetString(doc.RootElement, "placeholder");
        }
        catch { }
        return LoadAsync();
    }

    private static string ReadEmbeddedView(string resource)
    {
        using Stream? stream = typeof(MonumentPage).Assembly.GetManifestResourceStream(resource);
        if (stream is null)
        {
            throw new InvalidOperationException($"Missing embedded view: {resource}");
        }
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private GamePack? Pack => GamePackService.Packs.FirstOrDefault(p => p.Id == PackInfo.Id);

    private async Task LoadAsync()
    {
        GamePack? pack = Pack;
        if (pack is null)
        {
            return;
        }
        if (_placeholder.Length > 0)
        {

            ShowPlaceholder(_placeholder);
            return;
        }
        string credential = PackCredentialStore.ReadCredential(pack);
        if (credential.Length == 0)
        {

            ShowPlaceholder(ProviderData.T("provider.panel.loginRequired"));
            return;
        }
        string? cacheName = CacheName(credential);
        bool painted = TryPaintModelCache(cacheName);
        string? modeBeforeRefresh = painted ? _modeKey : null;

        _ringLoad.IsActive = true;
        _textError.Visibility = Visibility.Collapsed;
        _scrollContent.Visibility = Visibility.Visible;
        try
        {
            var req = new JsonObject
            {
                ["credential"] = credential,
                ["server"] = pack.ServerCode,
                ["data_dir"] = PackCredentialStore.DataDir(pack),
            };
            JsonObject model = await SklandMethods.MonumentModel(req, CancellationToken.None);
            JsonElement root = JsonDocument.Parse(model.ToJsonString()).RootElement.Clone();
            if (!string.IsNullOrEmpty(S(root, "error")))
            {
                if (!painted)
                {
                    ApplyModel(root);
                }
                return;
            }
            if (_current is null)
            {
                ApplyModel(root);
                RestoreMode(modeBeforeRefresh);
            }
            WriteModelCache(cacheName, root);
        }
        catch (Exception ex)
        {
            if (painted)
            {
                Log.LogWarning(ex, "Monument model refresh failed");
            }
            else
            {
                ShowError(ex.Message);
            }
        }
        finally
        {
            _ringLoad.IsActive = false;
        }
    }

    private string? CacheName(string credential)
    {
        GamePack? pack = Pack;
        if (pack is null)
        {
            return null;
        }
        return $"monument-v2-{CredentialFingerprint(credential)}.json";
    }

    private static string CredentialFingerprint(string credential)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(credential ?? "")))[..8].ToLowerInvariant();

    private bool TryPaintModelCache(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }
        try
        {
            string? text = Arietta.Features.GamePacks.PackDataStore.GetText(PackInfo.Id, name);
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }
            using JsonDocument doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }
            ApplyModel(doc.RootElement);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void WriteModelCache(string? name, JsonElement model)
    {
        if (string.IsNullOrEmpty(name))
        {
            return;
        }
        try
        {
            Arietta.Features.GamePacks.PackDataStore.SetText(PackInfo.Id, name, JsonSerializer.Serialize(model));
        }
        catch (Exception ex)
        {
            Log.LogWarning(ex, "Monument model cache write failed");
        }
    }

    private void RestoreMode(string? key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return;
        }
        for (int i = 0; i < _segMode.Items.Count; i++)
        {
            if (_segMode.Items[i] is SegmentedItem { Tag: string tag } && tag == key)
            {
                _segMode.SelectedIndex = i;
                return;
            }
        }
    }

    private void ApplyModel(JsonElement model)
    {
        string? error = S(model, "error");
        if (!string.IsNullOrEmpty(error))
        {
            ShowError(error);
            return;
        }
        _strings = new Dictionary<string, string>();
        if (model.TryGetProperty("strings", out JsonElement st) && st.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty p in st.EnumerateObject())
            {
                _strings[p.Name] = p.Value.GetString() ?? "";
            }
        }
        _suppressSeg = true;
        _segMode.Items.Clear();
        int defaultIdx = 0;
        if (model.TryGetProperty("modes", out JsonElement modes) && modes.ValueKind == JsonValueKind.Array)
        {
            int idx = 0;
            foreach (JsonElement m in modes.EnumerateArray())
            {
                string key = S(m, "key");
                _segMode.Items.Add(new SegmentedItem { Content = S(m, "label"), Tag = key });
                if (m.TryGetProperty("default", out JsonElement dv) && dv.ValueKind == JsonValueKind.True)
                {
                    defaultIdx = idx;
                }
                idx++;
            }
        }
        _modeKey = _segMode.Items.Count > 0
            ? (string)((SegmentedItem)_segMode.Items[defaultIdx]).Tag! : "";
        _segMode.SelectedIndex = _segMode.Items.Count > 0 ? defaultIdx : -1;
        _suppressSeg = false;
        if (model.TryGetProperty("modeIcon", out JsonElement mi) && mi.ValueKind == JsonValueKind.String)
        {
            _imgMode.Source = PackImage(mi.GetString()!);
        }

        _listSeries.Children.Clear();
        var built = new List<SeriesVm>();
        if (model.TryGetProperty("series", out JsonElement series) && series.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement g in series.EnumerateArray())
            {
                built.Add(BuildSeries(g));
            }
        }
        _panelMode.Visibility = built.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _listSeries.Visibility = built.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (built.Count == 0)
        {
            ShowError(S("noInfo"));
        }
    }

    private SeriesVm BuildSeries(JsonElement g)
    {
        var vm = new SeriesVm { Name = S(g, "name"), Poster = AbsImage(S(g, "poster")) };
        vm.IsLadder = S(g, "type") == "ladder";
        if (g.TryGetProperty("plating", out JsonElement pl) && pl.ValueKind == JsonValueKind.Object)
        {
            vm.PlatingLabel = S(pl, "label");
            vm.PlatingIcon = PackImage(S(pl, "icon"));
        }

        Grid bar = new() { ColumnSpacing = 6 };
        if (g.TryGetProperty("segments", out JsonElement segs) && segs.ValueKind == JsonValueKind.Array)
        {
            int col = 0;
            foreach (JsonElement s in segs.EnumerateArray())
            {
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                string mark = S(s, "mark");
                string tone = S(s, "tone");

                string ladderLabel = vm.IsLadder ? S(s, "label") : "";
                Border cell = new()
                {
                    Width = 68,
                    Height = 30,
                    CornerRadius = new CornerRadius(5),
                    Background = vm.IsLadder || tone == "accent" ? Accent() : Res("PsTrackFill"),
                    BorderBrush = Res("PsTrackStroke"),
                    BorderThickness = new Thickness(1),
                };
                if (vm.IsLadder)
                {

                    cell.Child = new TextBlock
                    {
                        Text = ladderLabel.Length > 0 ? ladderLabel : "No INFO",
                        FontSize = ladderLabel.Length > 0 ? 14 : 9,
                        FontWeight = ladderLabel.Length > 0 ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = Res("PsGlyphOnAccent"),
                    };
                }
                else if (mark != "common.none")
                {
                    TextBlock glyph = new()
                    {
                        Text = "\uE73E",
                        FontFamily = new FontFamily("Segoe Fluent Icons"),
                        FontSize = 14,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    if (tone == "accent")
                    {
                        glyph.Foreground = Res("PsGlyphOnAccent");
                    }
                    else
                    {
                        glyph.Foreground = Accent();
                        glyph.Opacity = 0.6;
                    }
                    cell.Child = glyph;
                }
                Grid.SetColumn(cell, col++);
                bar.Children.Add(cell);
            }
        }
        vm.SegmentsBar = bar;

        if (g.TryGetProperty("stages", out JsonElement stages) && stages.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement st in stages.EnumerateArray())
            {
                var stage = new StageVm { Name = S(st, "name") };
                if (st.TryGetProperty("levels", out JsonElement levels) && levels.ValueKind == JsonValueKind.Array)
                {

                    stage.IsLadder = true;
                    foreach (JsonElement lv in levels.EnumerateArray())
                    {
                        var level = new LevelVm
                        {
                            Label = S(lv, "label"),
                            Key = B(lv, "key"),
                            Pass = B(lv, "pass"),
                            Locked = B(lv, "locked"),
                            Default = B(lv, "default"),
                            Record = lv.TryGetProperty("record", out JsonElement lr) && lr.ValueKind == JsonValueKind.Object
                                ? lr.Clone() : default,
                        };
                        stage.Levels.Add(level);
                    }
                    if (st.TryGetProperty("preview", out JsonElement pv) && pv.ValueKind == JsonValueKind.Object)
                    {
                        stage.Preview = pv.Clone();
                    }
                    int pick = stage.Levels.FindIndex(l => l.Default);
                    if (pick < 0)
                    {
                        pick = stage.Levels.FindLastIndex(l => l.Pass);
                        if (pick < 0) pick = stage.Levels.FindIndex(l => !l.Locked);
                        if (pick < 0) pick = 0;
                    }
                    stage.CurrentLevel = pick;
                }
                if (st.TryGetProperty("records", out JsonElement recs) && recs.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty rp in recs.EnumerateObject())
                    {
                        stage.RawRecords[rp.Name] = rp.Value.Clone();
                    }
                }
                vm.Stages.Add(stage);
            }
        }

        vm.Card = BuildSeriesCard(vm);
        _listSeries.Children.Add(vm.Card);
        return vm;
    }

    private Border BuildSeriesCard(SeriesVm vm)
    {
        var nameText = new TextBlock
        {
            FontSize = 19,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            Foreground = Res("PsTextPrimary"),
            Text = vm.Name,
        };
        var platingText = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12,
            Foreground = Res("PsTextSecondary"),
            Text = vm.PlatingLabel,
        };
        var platingIcon = new Image
        {
            Width = 34,
            Height = 34,
            Margin = new Thickness(0, 0, -2, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Source = vm.PlatingIcon,
        };

        var segmentsHost = new ContentControl
        {
            Margin = new Thickness(0, 10, 0, 10),
            Content = vm.SegmentsBar,
        };
        var platingBar = new Border
        {
            Padding = new Thickness(12, 5, 12, 5),
            Background = new SolidColorBrush(AriettaColor(0x33, 0x00, 0x00, 0x00)),
            BorderBrush = Res("PsCardStroke"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Child = new Grid { Children = { platingText, platingIcon } },
        };
        var body = new Grid
        {
            Margin = new Thickness(14, 12, 14, 10),
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
            Children = { nameText, segmentsHost, platingBar },
        };
        Grid.SetRow(nameText, 0);
        Grid.SetRow(segmentsHost, 1);
        Grid.SetRow(platingBar, 2);

        Border card = new()
        {
            Margin = new Thickness(0, 0, 0, 12),
            Background = Res("PsTileBg"),
            BorderBrush = Res("PsCardStroke"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = new GridLength(150) },
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                },
                Children =
                {
                    new Image
                    {
                        Height = 150,
                        Source = vm.Poster,
                        Stretch = Stretch.UniformToFill,
                        VerticalAlignment = VerticalAlignment.Top,
                    },
                    body,
                },
            },
        };
        Grid.SetColumn(body, 1);
        card.Tapped += (_, _) => OpenSeries(vm);
        return card;
    }

    private void OpenSeries(SeriesVm vm)
    {
        _current = vm;
        _listStages.Children.Clear();
        foreach (StageVm stage in vm.Stages)
        {
            _listStages.Children.Add(BuildStageCard(stage));
        }
        foreach (StageVm stage in vm.Stages)
        {
            ApplyStageMode(stage);
        }
        _listSeries.Visibility = Visibility.Collapsed;
        _listStages.Visibility = Visibility.Visible;

        _panelMode.Visibility = vm.IsLadder ? Visibility.Collapsed : Visibility.Visible;
        SetCapsule(true);
    }

    private StackPanel BuildStageCard(StageVm stage)
    {
        var timePanel = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Visibility = Visibility.Collapsed,
        };
        timePanel.Children.Add(new FontIcon
        {
            FontSize = 13,
            Foreground = Res("PsTextSecondary"),
            Glyph = "\uE823",
        });
        var timeLabel = new TextBlock { FontSize = 12, Foreground = Res("PsTextSecondary") };
        var timeText = new TextBlock
        {
            FontSize = 13.5,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            Foreground = Res("PsTextPrimary"),
        };
        timePanel.Children.Add(timeLabel);
        timePanel.Children.Add(timeText);

        var unitsPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 0, 0, 20), VerticalAlignment = VerticalAlignment.Bottom };
        var unitsScroll = new ScrollViewer
        {
            HorizontalScrollMode = ScrollMode.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = unitsPanel,
        };

        var boardImage = new Image
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Stretch = Stretch.Uniform,
            Visibility = Visibility.Collapsed,
        };
        var boardLevel = new Border
        {
            Padding = new Thickness(9, 2, 9, 2),
            CornerRadius = new CornerRadius(4),
            Visibility = Visibility.Collapsed,
            Child = new TextBlock { FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = new SolidColorBrush(AriettaColor(0xFF, 0xFF, 0xFF, 0xFF)) },
        };
        var traitsButton = new Button
        {
            Padding = new Thickness(6),
            Background = new SolidColorBrush(AriettaColor(0x00, 0x00, 0x00, 0x00)),
            BorderThickness = new Thickness(0),
            Content = new FontIcon { FontSize = 13, Glyph = "\uE71E" },
        };
        traitsButton.Click += Traits_Click;
        var boardPanel = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 4),
            Orientation = Orientation.Horizontal,
            Spacing = 8,
        };
        boardPanel.Children.Add(boardLevel);
        boardPanel.Children.Add(traitsButton);
        var boardGrid = new Grid
        {
            Width = 250,
            Height = 176,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        boardGrid.Children.Add(boardImage);
        boardGrid.Children.Add(boardPanel);

        var recordGrid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            Children = { unitsScroll, boardGrid },
        };
        Grid.SetColumn(boardGrid, 1);

        var emptyText = new TextBlock
        {
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            Foreground = Res("PsTextSecondary"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var emptyPanel = new Grid
        {
            MinHeight = 130,
            Visibility = Visibility.Collapsed,
            Children = { emptyText },
        };
        var recordHost = new Grid { Children = { recordGrid, emptyPanel } };
        var bodyHost = new StackPanel();
        if (stage.IsLadder)
        {
            Border? levelBar = BuildLevelBar(stage);
            if (levelBar is not null)
            {
                bodyHost.Children.Add(levelBar);
            }
        }
        bodyHost.Children.Add(recordHost);

        var card = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        card.Children.Add(new Border
        {
            Padding = new Thickness(12, 8, 12, 8),
            Background = Res("PsStageHead"),
            CornerRadius = new CornerRadius(8, 8, 0, 0),
            Child = new Grid
            {
                Children =
                {
                    new TextBlock
                    {
                        FontSize = 14.5,
                        FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                        Foreground = Res("PsTextPrimary"),
                        Text = stage.Name,
                    },
                    timePanel,
                },
            },
        });
        card.Children.Add(new Border
        {
            MinHeight = 150,
            Padding = new Thickness(12, 14, 12, 14),
            Background = Res("PsStageBody"),
            CornerRadius = new CornerRadius(0, 0, 8, 8),
            Child = bodyHost,
        });

        stage.Card = card;
        stage.UnitsPanel = unitsPanel;
        stage.BoardImage = boardImage;
        stage.BoardLevel = boardLevel;
        stage.TraitsButton = traitsButton;
        stage.RecordGrid = recordGrid;
        stage.EmptyTextEl = emptyText;
        stage.EmptyPanel = emptyPanel;
        stage.TimePanel = timePanel;
        stage.TimeLabelEl = timeLabel;
        stage.TimeTextEl = timeText;
        return card;
    }

    private Border? BuildLevelBar(StageVm stage)
    {
        if (stage.Levels.Count == 0)
        {
            return null;
        }
        var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        for (int i = 0; i < stage.Levels.Count; i++)
        {
            LevelVm level = stage.Levels[i];

            var chip = new TextBlock
            {
                Text = level.Label,
                FontSize = 15,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Padding = new Thickness(8, 4, 8, 4),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            int index = i;
            chip.Tapped += (_, _) => SelectLevel(stage, index);
            level.Chip = chip;
            chips.Children.Add(chip);
        }
        return new Border
        {
            Padding = new Thickness(10, 12, 12, 2),
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = S("bestRecord"), FontSize = 12, Foreground = Res("PsTextSecondary") },
                    chips,
                },
            },
        };
    }

    private void SelectLevel(StageVm stage, int index)
    {
        if (stage.CurrentLevel == index)
        {
            return;
        }
        stage.CurrentLevel = index;
        ApplyLadderLevel(stage);
    }

    private static void PaintChip(LevelVm level, int index, int selected)
    {
        TextBlock? chip = level.Chip;
        if (chip is null)
        {
            return;
        }
        bool sel = index == selected;

        chip.Foreground = new SolidColorBrush(sel ? AriettaColor(0xFF, 0xFF, 0xFF, 0xFF)
            : level.Pass ? AriettaColor(0xFF, 0xE6, 0xD8, 0x00)
            : level.Key ? AriettaColor(0xFF, 0xE0, 0x93, 0x93)
            : AriettaColor(0xFF, 0x9C, 0x9C, 0x9C));
        chip.Opacity = level.Locked && !sel ? 0.45 : 1.0;
    }

    private void ApplyLadderLevel(StageVm stage)
    {
        for (int i = 0; i < stage.Levels.Count; i++)
        {
            PaintChip(stage.Levels[i], i, stage.CurrentLevel);
        }
        JsonElement rec = stage.Levels[stage.CurrentLevel].Record;
        if (rec.ValueKind == JsonValueKind.Object && rec.EnumerateObject().Any())
        {
            ShowRecord(stage, rec);
            return;
        }

        stage.RecordGrid.Visibility = Visibility.Collapsed;
        stage.EmptyPanel!.Visibility = Visibility.Visible;
        stage.TimePanel.Visibility = Visibility.Collapsed;
        stage.TimeTextEl.Text = "";
        stage.EmptyTextEl.Text = S("noInfo");
        stage.BoardImage.Visibility = Visibility.Collapsed;
        stage.BoardLevel.Visibility = Visibility.Collapsed;
        stage.TraitsButton.Tag = null;
    }

    private void ApplyStageMode(StageVm stage)
    {
        if (stage.IsLadder)
        {
            ApplyLadderLevel(stage);
            return;
        }
        stage.RawRecords.TryGetValue(_modeKey, out JsonElement rec);
        if (rec.ValueKind != JsonValueKind.Object || !rec.EnumerateObject().Any())
        {

            stage.RecordGrid.Visibility = Visibility.Collapsed;
            stage.EmptyPanel!.Visibility = Visibility.Visible;
            stage.TimePanel.Visibility = Visibility.Collapsed;
            stage.BoardImage.Visibility = Visibility.Collapsed;
            stage.BoardLevel.Visibility = Visibility.Collapsed;
            stage.TimeTextEl.Text = "";
            stage.TraitsButton.Tag = null;
            stage.EmptyTextEl.Text = S("noInfo");
            return;
        }
        ShowRecord(stage, rec);
    }

    private void ShowRecord(StageVm stage, JsonElement rec)
    {
        stage.RecordGrid.Visibility = Visibility.Visible;
        stage.EmptyPanel!.Visibility = Visibility.Collapsed;

        string time = S(rec, "time");
        stage.TimeTextEl.Text = time;
        stage.TimeLabelEl.Text = S("time");
        stage.TimePanel.Visibility = string.IsNullOrEmpty(time) ? Visibility.Collapsed : Visibility.Visible;

        stage.UnitsPanel.Children.Clear();
        if (rec.TryGetProperty("units", out JsonElement units) && units.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement u in units.EnumerateArray())
            {
                string badge = S(u, "badge");

                var lvPanel = new StackPanel
                {
                    Margin = new Thickness(7, 0, 0, 10),
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Spacing = 0,
                };
                lvPanel.Children.Add(new TextBlock { FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = new SolidColorBrush(AriettaColor(0xEE, 0xEE, 0xEB, 0xEB)), Text = "LV" });
                lvPanel.Children.Add(new TextBlock { FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = new SolidColorBrush(AriettaColor(0xEE, 0xEE, 0xEB, 0xEB)), Text = N(u, "level") });
                stage.UnitsPanel.Children.Add(new Grid
                {
                    Width = 72,
                    Height = 160,
                    Children =
                    {
                        new Image { Height = 160, Width = 72, Source = AbsImage(S(u, "portrait")), Stretch = Stretch.UniformToFill },
                        new Border
                        {
                            Height = 72,
                            VerticalAlignment = VerticalAlignment.Bottom,
                            Background = new LinearGradientBrush
                            {
                                StartPoint = new Windows.Foundation.Point(0.5, 0),
                                EndPoint = new Windows.Foundation.Point(0.5, 1),
                                GradientStops =
                                {
                                    new GradientStop { Offset = 0, Color = Microsoft.UI.Colors.Transparent },
                                    new GradientStop { Offset = 0.54, Color = AriettaColor(0xE6, 0x23, 0x23, 0x22) },
                                    new GradientStop { Offset = 1, Color = AriettaColor(0xFF, 0x23, 0x23, 0x22) },
                                },
                            },
                        },
                        lvPanel,
                        new Image
                        {
                            Width = 19,
                            Height = 19,
                            Margin = new Thickness(0, 0, 5, 10),
                            HorizontalAlignment = HorizontalAlignment.Right,
                            VerticalAlignment = VerticalAlignment.Bottom,
                            Source = PackImage(badge),
                            Visibility = string.IsNullOrEmpty(badge) ? Visibility.Collapsed : Visibility.Visible,
                        },
                    },
                });
            }
        }
        if (rec.TryGetProperty("board", out JsonElement board) && board.ValueKind == JsonValueKind.Object)
        {
            string img = S(board, "img");
            stage.BoardImage.Source = AbsImage(img);
            stage.BoardImage.Visibility = string.IsNullOrEmpty(img) ? Visibility.Collapsed : Visibility.Visible;
            string lv = N(board, "level");
            if (string.IsNullOrEmpty(lv))
            {
                stage.BoardLevel.Visibility = Visibility.Collapsed;
                stage.BoardLevel.Child = null;
            }
            else
            {
                stage.BoardLevel.Visibility = Visibility.Visible;
                stage.BoardLevel.Child = new TextBlock { FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = new SolidColorBrush(AriettaColor(0xFF, 0xFF, 0xFF, 0xFF)), Text = $"Lv.{lv}" };
            }
        }

        stage.TraitsButton.Tag = rec.TryGetProperty("traits", out JsonElement tr) && tr.ValueKind == JsonValueKind.Object ? tr.Clone() : rec.Clone();
    }

    private void BackToLevel1()
    {
        _current = null;
        _listStages.Visibility = Visibility.Collapsed;
        _listSeries.Visibility = Visibility.Visible;
        _panelMode.Visibility = Visibility.Visible;
        SetCapsule(false);
    }

    private Button BuildCapsuleButton()
    {
        var refresh = new Button
        {
            Style = (Style)Application.Current.Resources["KuroBbsEdgeButtonStyle"],
            Content = CapsuleContent(false),
        };
        refresh.Click += (_, _) => Capsule_Click();
        return refresh;
    }

    private static UIElement CapsuleContent(bool back)
        => new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                new FontIcon { FontSize = 14, Glyph = back ? "\uE76B" : "\uE72C" },
                new TextBlock { Text = back ? ProviderData.T("provider.page.back") : ProviderData.T("provider.page.refresh"), VerticalAlignment = VerticalAlignment.Center },
            },
        };

    private void SetCapsule(bool back) => _capsule.Content = CapsuleContent(back);

    private void Capsule_Click()
    {
        if (_current is not null)
        {
            BackToLevel1();
            return;
        }
        if (_ringLoad.IsActive)
        {
            return;
        }
        _ = LoadAsync();
    }

    private void Seg_Mode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSeg)
        {
            return;
        }
        if (_segMode.SelectedItem is SegmentedItem { Tag: string key } && key != _modeKey)
        {
            _modeKey = key;
            if (_current is not null)
            {
                foreach (StageVm stage in _current.Stages)
                {
                    ApplyStageMode(stage);
                }
            }
        }
    }

    private void Traits_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: JsonElement } || ((Button)sender).Tag is not JsonElement t
            || t.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        StackPanel rootPanel = new() { Spacing = 2, MaxWidth = 460 };
        string name = S(t, "name");
        string desc = S(t, "desc");
        bool hasRuns = t.TryGetProperty("runs", out JsonElement runs) && runs.ValueKind == JsonValueKind.Array;
        if (name.Length == 0 && desc.Length == 0 && !hasRuns)
        {
            rootPanel.Children.Add(new TextBlock
            {
                Text = S("traits"),
                FontSize = 13,
                Foreground = Res("PsTextSecondary"),
            });
        }
        else
        {
            if (name.Length > 0)
            {
                rootPanel.Children.Add(new TextBlock
                {
                    Text = name,
                    FontSize = 17,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                });
            }
            if (t.TryGetProperty("recLevel", out JsonElement lvl) && _strings.TryGetValue("recLevel", out string? recLabel))
            {
                rootPanel.Children.Add(new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 6, 0, 2),
                    Padding = new Thickness(10, 3, 10, 3),
                    CornerRadius = new CornerRadius(4),
                    Background = new SolidColorBrush(AriettaColor(0x18, 0xFF, 0xFF, 0xFF)),
                    Child = new TextBlock
                    {
                        FontSize = 12,
                        Foreground = Res("PsTextSecondary"),
                        Text = $"{recLabel} Lv.{lvl.GetRawText()}",
                    },
                });
            }
            if (desc.Length > 0)
            {
                AddTextSection(rootPanel, S("desc"), desc);
            }
            if (hasRuns)
            {
                AddRunsSection(rootPanel, S("traits"), runs);
            }
        }

        Flyout fly = new()
        {
            Placement = FlyoutPlacementMode.Top,
            Content = new ScrollViewer
            {
                Width = 440,
                MaxHeight = 420,
                HorizontalScrollMode = ScrollMode.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = rootPanel,
            },
        };
        fly.ShowAt((FrameworkElement)sender);
    }

    private void AddTextSection(StackPanel rootPanel, string header, string text)
    {
        rootPanel.Children.Add(new TextBlock
        {
            Text = header,
            FontSize = 12.5,
            Foreground = Res("PsTextSecondary"),
            Margin = new Thickness(0, 12, 0, 0),
        });
        rootPanel.Children.Add(new TextBlock
        {
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 23,
            Foreground = Res("PsTextPrimary"),
            Text = text,
        });
    }

    private void AddRunsSection(StackPanel rootPanel, string header, JsonElement runs)
    {
        rootPanel.Children.Add(new TextBlock
        {
            Text = header,
            FontSize = 12.5,
            Foreground = Res("PsTextSecondary"),
            Margin = new Thickness(0, 12, 0, 0),
        });
        TextBlock body = new()
        {
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 23,
            Foreground = Res("PsTextPrimary"),
        };
        foreach (JsonElement run in runs.EnumerateArray())
        {
            string tone = S(run, "tone");
            string[] lines = (S(run, "text")).Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0)
                {
                    body.Inlines.Add(new LineBreak());
                }
                if (lines[i].Length == 0)
                {
                    continue;
                }
                Run r = new() { Text = lines[i] };
                if (tone == "key")
                {
                    r.Foreground = Accent();
                    r.FontWeight = Microsoft.UI.Text.FontWeights.Bold;
                }
                else if (tone == "info")
                {
                    r.Foreground = Res("PsTextSecondary");
                }
                body.Inlines.Add(r);
            }
        }
        rootPanel.Children.Add(body);
    }

    private void ShowPlaceholder(string message)
    {
        _ringLoad.IsActive = false;
        _textError.Text = message;
        _textError.Visibility = Visibility.Visible;
        _scrollContent.Visibility = Visibility.Collapsed;
        _stackActions.Visibility = Visibility.Collapsed;
        _textTitle.Visibility = Visibility.Collapsed;
        _listSeries.Visibility = Visibility.Collapsed;
        _listStages.Visibility = Visibility.Collapsed;
        _panelMode.Visibility = Visibility.Collapsed;
    }

    private void ShowError(string message)
    {
        _textError.Text = message;
        _textError.Visibility = Visibility.Visible;
        _scrollContent.Visibility = Visibility.Collapsed;
        _listSeries.Visibility = Visibility.Collapsed;
        _listStages.Visibility = Visibility.Collapsed;
        _panelMode.Visibility = Visibility.Collapsed;
    }

    private string S(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object
            && e.TryGetProperty(name, out JsonElement v)
            && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static bool B(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object
            && e.TryGetProperty(name, out JsonElement v)
            && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False)
            && v.GetBoolean();

    private string N(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out JsonElement v))
        {
            return "";
        }
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? "",
            JsonValueKind.Number => v.GetRawText(),
            _ => "",
        };
    }

    private string S(string key) => _strings.TryGetValue(key, out string? v) ? v : key;

    private Brush? _accentBrush;

    private Brush Accent()
    {
        if (_accentBrush is not null)
        {
            return _accentBrush;
        }
        if (Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out object? ab) && ab is Brush accentFill)
        {
            return _accentBrush = accentFill;
        }
        if (Application.Current.Resources.TryGetValue("SystemAccentColor", out object? sc) && sc is Windows.UI.Color color)
        {
            return _accentBrush = new SolidColorBrush(color);
        }
        return _accentBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xE6, 0xD8, 0x00));
    }

    private Brush Res(string key) => key switch
    {
        "PsTextPrimary" => CacheBrush(ref _psTextPrimary, 0xF2, 0xF2, 0xF2),
        "PsTextSecondary" => CacheBrush(ref _psTextSecondary, 0xA6, 0xA6, 0xA6),
        "PsTrackFill" => CacheBrush(ref _psTrackFill, 0x15, 0x19, 0x22),
        "PsTrackStroke" => CacheBrush(ref _psTrackStroke, a: 0x2E),
        "PsGlyphOnAccent" => CacheBrush(ref _psGlyphOnAccent, 0x19, 0x17, 0x00),

        "PsTileBg" => ThemeOr("CardBackgroundFillColorDefaultBrush", CacheBrush(ref _psTileBg, a: 0x14)),
        "PsCardStroke" => ThemeOr("CardStrokeColorDefaultBrush", CacheBrush(ref _psCardStroke, a: 0x23)),
        "PsStageHead" => CacheBrush(ref _psStageHead, a: 0x0B),
        "PsStageBody" => CacheBrush(ref _psStageBody, a: 0x14),
        _ => new SolidColorBrush(Microsoft.UI.Colors.Transparent),
    };

    private Brush? _psTextPrimary, _psTextSecondary, _psTrackFill, _psTrackStroke,
        _psGlyphOnAccent, _psTileBg, _psCardStroke, _psStageHead, _psStageBody;

    private static Brush ThemeOr(string key, Brush fallback)
        => Application.Current.Resources.TryGetValue(key, out object? value) && value is Brush brush
            ? brush
            : fallback;

    private Brush CacheBrush(ref Brush? field, byte r = 0xFF, byte g = 0xFF, byte b = 0xFF, byte a = 0xFF)
        => field ??= new SolidColorBrush(AriettaColor(a, r, g, b));

    private static Windows.UI.Color AriettaColor(byte a, byte r, byte g, byte b) => Windows.UI.Color.FromArgb(a, r, g, b);

    private static ImageSource? AbsImage(string path)
        => string.IsNullOrEmpty(path) ? null : new BitmapImage(new Uri(path));

    private ImageSource? PackImage(string packPath)
    {
        if (string.IsNullOrEmpty(packPath))
        {
            return null;
        }
        string resolved = Pack?.ResolveAssetPath(packPath) ?? packPath;
        return new BitmapImage(new Uri(resolved));
    }

    private sealed class SeriesVm
    {
        public string Name { get; set; } = "";
        public bool IsLadder { get; set; }
        public ImageSource? Poster { get; set; }
        public FrameworkElement? SegmentsBar { get; set; }
        public string PlatingLabel { get; set; } = "";
        public ImageSource? PlatingIcon { get; set; }
        public List<StageVm> Stages { get; } = new();
        public Border? Card { get; set; }
    }

    private sealed class LevelVm
    {
        public string Label { get; set; } = "";
        public bool Key { get; set; }
        public bool Pass { get; set; }
        public bool Locked { get; set; }
        public bool Default { get; set; }
        public JsonElement Record { get; set; }
        public TextBlock? Chip { get; set; }
    }

    private sealed class StageVm
    {
        public string Name { get; set; } = "";
        public bool IsLadder { get; set; }
        public List<LevelVm> Levels { get; } = new();
        public JsonElement Preview { get; set; }
        public int CurrentLevel { get; set; }
        public Dictionary<string, JsonElement> RawRecords { get; } = new();
        public StackPanel? Card { get; set; }
        public StackPanel? UnitsPanel { get; set; }
        public Image? BoardImage { get; set; }
        public Border? BoardLevel { get; set; }
        public Button? TraitsButton { get; set; }
        public Grid? RecordGrid { get; set; }
        public TextBlock? EmptyTextEl { get; set; }
        public FrameworkElement? EmptyPanel { get; set; }
        public StackPanel? TimePanel { get; set; }
        public TextBlock? TimeLabelEl { get; set; }
        public TextBlock? TimeTextEl { get; set; }
    }
}
