using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls.Primitives;
using Arietta.Core;
using Arietta.PluginApi;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Markup;

namespace Endfield.Plugin;

public sealed class EchoesPage : Page, IPluginPageInitialize, IPluginPanelContent
{
    private static ILogger Log => Arietta.AppConfig.GetLogger("PluginHost");

    private GamePack? _pack;
    private Dictionary<string, string> _strings = new();
    private List<TabVm> _tabs = new();
    private TabVm? _tab;
    private GroupVm? _group;
    private Button _capsule = null!;

    private StackPanel _stackActions = null!, _stackTabs = null!, _stackRows = null!, _stackContent = null!;
    private TextBlock _textTitle = null!, _textError = null!;
    private ScrollViewer _scrollTabs = null!, _scrollContent = null!;
    private Grid _gridGroups = null!;
    private ProgressRing _ringLoad = null!;

    public EchoesPage()
    {

        ProviderData.SetLanguage(GamePack.LanguageTagFor(Arietta.Localization.UiLanguage.Current));
        var root = (Grid)XamlReader.Load(ReadEmbeddedView("Endfield.Plugin.Pages.EchoesPage.xaml"));
        Content = root;
        _stackActions = (StackPanel)root.FindName("Stack_Actions")!;
        _textTitle = (TextBlock)root.FindName("Text_Title")!;
        _scrollContent = (ScrollViewer)root.FindName("Scroll_Content")!;
        _textError = (TextBlock)root.FindName("Text_Error")!;
        _scrollTabs = (ScrollViewer)root.FindName("Scroll_Tabs")!;
        _stackTabs = (StackPanel)root.FindName("Stack_Tabs")!;
        _gridGroups = (Grid)root.FindName("Grid_Groups")!;
        _stackRows = (StackPanel)root.FindName("Stack_Rows")!;
        _stackContent = (StackPanel)root.FindName("Stack_Content")!;
        _ringLoad = (ProgressRing)root.FindName("Ring_Load")!;

        _scrollTabs.PointerWheelChanged += Tabs_PointerWheelChanged;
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
        using Stream? stream = typeof(EchoesPage).Assembly.GetManifestResourceStream(resource);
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
        string? cacheName = CacheName(credential, "echoes-v1");
        bool painted = TryPaintModelCache(cacheName);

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
            JsonObject model = await SklandMethods.EchoesModel(req, CancellationToken.None);
            JsonElement root = JsonDocument.Parse(model.ToJsonString()).RootElement.Clone();
            if (!string.IsNullOrEmpty(S(root, "error")))
            {

                if (!painted)
                {
                    Render(root);
                }
                return;
            }
            WriteModelCache(cacheName, root);
            Render(root);
        }
        catch (Exception ex)
        {
            if (painted)
            {
                Log.LogWarning(ex, "Echoes model refresh failed");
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

    private string? CacheName(string credential, string prefix)
    {
        GamePack? pack = Pack;
        if (pack is null)
        {
            return null;
        }
        return $"{prefix}-{CredentialFingerprint(credential)}.json";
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
            Render(doc.RootElement);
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
            Log.LogWarning(ex, "Echoes model cache write failed");
        }
    }

    private void Render(JsonElement model)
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
        _tabs = new List<TabVm>();
        if (model.TryGetProperty("tabs", out JsonElement tabs) && tabs.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement t in tabs.EnumerateArray())
            {
                var tab = new TabVm
                {
                    Key = S(t, "key"),
                    Label = S(t, "label"),
                    Icon = PackImage(S(t, "icon")),
                    Current = t.TryGetProperty("current", out JsonElement cur) && cur.ValueKind == JsonValueKind.True,
                };
                if (t.TryGetProperty("groups", out JsonElement groups) && groups.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement g in groups.EnumerateArray())
                    {
                        var group = new GroupVm
                        {
                            Key = S(g, "key"),
                            Label = S(g, "label"),
                            Period = S(g, "period"),
                            Icon = PackImage(S(g, "icon")),
                            Current = g.TryGetProperty("current", out JsonElement gcur) && gcur.ValueKind == JsonValueKind.True,
                        };
                        if (g.TryGetProperty("rows", out JsonElement rows) && rows.ValueKind == JsonValueKind.Array)
                        {
                            foreach (JsonElement r in rows.EnumerateArray())
                            {
                                group.Rows.Add(BuildRow(r));
                            }
                        }
                        tab.Groups.Add(group);
                    }
                }
                _tabs.Add(tab);
            }
        }
        if (_tabs.Count == 0)
        {
            ShowError(S("noInfo"));
            return;
        }
        _tab = _tabs.FirstOrDefault(t => t.Current) ?? _tabs[0];
        _group = _tab.Groups.FirstOrDefault(g => g.Current) ?? _tab.Groups.FirstOrDefault();
        RenderTabs();
        RenderGroups();
        RenderRows();
    }

    private RowVm BuildRow(JsonElement r)
    {
        var row = new RowVm { Name = S(r, "name") };
        if (r.TryGetProperty("stars", out JsonElement stars) && stars.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement s in stars.EnumerateArray())
            {
                row.Stars.Add(S(s, "tone"));
            }
        }
        if (r.TryGetProperty("diffs", out JsonElement diffs) && diffs.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement d in diffs.EnumerateArray())
            {
                var diff = new DiffVm { Label = S(d, "label") };
                if (d.TryGetProperty("record", out JsonElement rec) && rec.ValueKind == JsonValueKind.Object
                    && rec.EnumerateObject().Any())
                {
                    var record = new RecordVm { Date = S(rec, "date"), Time = S(rec, "time") };
                    if (rec.TryGetProperty("units", out JsonElement units) && units.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement u in units.EnumerateArray())
                        {
                            string badge = S(u, "badge");
                            record.Units.Add(new UnitVm
                            {
                                Portrait = AbsImage(S(u, "portrait")),
                                LevelText = N(u, "level"),
                                Badge = PackImage(badge),
                                BadgeVisibility = string.IsNullOrEmpty(badge) ? Visibility.Collapsed : Visibility.Visible,
                            });
                        }
                    }
                    diff.Record = record;
                }
                row.Diffs.Add(diff);
            }
        }

        for (int i = 0; i < row.Stars.Count && i < row.Diffs.Count; i++)
        {
            if (row.Diffs[i].Record is null)
            {
                row.Stars[i] = "off";
            }
        }
        return row;
    }

    private void RenderTabs()
    {
        _stackTabs.Children.Clear();
        foreach (TabVm tab in _tabs)
        {
            bool on = ReferenceEquals(tab, _tab);
            Border card = new()
            {
                Padding = new Thickness(14, 9, 14, 9),
                CornerRadius = new CornerRadius(8),
                Background = on ? Res("PnTabOnBg") : Res("PnStageBody"),
                BorderBrush = on ? Res("PnTabOnStroke") : Res("PnStageHead"),
                BorderThickness = new Thickness(1),
                Tag = tab,
                Child = BuildTabContent(tab.Label, tab.Icon, tab.Current),
            };
            card.Tapped += Tab_Tapped;
            _stackTabs.Children.Add(card);
        }
        _scrollTabs.UpdateLayout();
        _scrollTabs.ChangeView(0, null, null);
    }

    private UIElement BuildTabContent(string label, ImageSource? icon, bool current)
    {
        StackPanel sp = new() { Orientation = Orientation.Horizontal, Spacing = 10 };
        StackPanel text = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
        text.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 13.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Res("PnTextPrimary"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (current)
        {
            text.Children.Add(new Border
            {
                Background = Accent(),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(6, 1, 6, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = ProviderData.T("provider.page.current"),
                    FontSize = 10,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                    Foreground = Res("PnTextPrimary"),
                },
            });
        }
        sp.Children.Add(text);
        if (icon is not null)
        {
            sp.Children.Add(new Image { Source = icon, Height = 26, VerticalAlignment = VerticalAlignment.Center });
        }
        return sp;
    }

    private void Tab_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: TabVm tab } && !ReferenceEquals(tab, _tab))
        {
            _tab = tab;
            _group = _tab.Groups.FirstOrDefault(g => g.Current) ?? _tab.Groups.FirstOrDefault();
            RenderTabs();
            RenderGroups();
            RenderRows();
            BringTabIntoView(tab);
        }
    }

    private void BringTabIntoView(TabVm tab)
    {
        double offset = 0, width = 0;
        for (int i = 0; i < _stackTabs.Children.Count; i++)
        {
            var fe = (FrameworkElement)_stackTabs.Children[i];
            if (ReferenceEquals(fe.Tag, tab))
            {
                width = fe.ActualWidth;
                break;
            }
            offset += fe.ActualWidth + _stackTabs.Spacing;
        }
        if (width <= 0)
        {
            return;
        }
        double viewStart = _scrollTabs.HorizontalOffset, viewEnd = viewStart + _scrollTabs.ViewportWidth;
        if (offset >= viewStart && offset + width <= viewEnd)
        {
            return;
        }
        double target = offset < viewStart
            ? Math.Max(0, offset - 8)
            : offset + width - _scrollTabs.ViewportWidth + 8;
        _scrollTabs.ChangeView(target, null, null);
    }

    private void RenderGroups()
    {
        _gridGroups.Children.Clear();
        _gridGroups.ColumnDefinitions.Clear();
        if (_tab is null || _tab.Groups.Count == 0)
        {
            _gridGroups.Visibility = Visibility.Collapsed;
            return;
        }
        _gridGroups.Visibility = Visibility.Visible;
        for (int i = 0; i < _tab.Groups.Count; i++)
        {
            _gridGroups.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            GroupVm group = _tab.Groups[i];
            bool on = ReferenceEquals(group, _group);
            Border card = new()
            {
                Padding = new Thickness(12, 8, 12, 8),
                CornerRadius = new CornerRadius(6),
                Background = on ? Res("PnTabOnBg") : Res("PnStageBody"),
                BorderBrush = on ? Res("PnTabOnStroke") : Res("PnStageHead"),
                BorderThickness = new Thickness(1),
                Tag = group,
                Child = new Grid
                {
                    ColumnSpacing = 10,
                    Children =
                    {
                        new StackPanel
                        {
                            VerticalAlignment = VerticalAlignment.Center,
                            Children =
                            {
                                new TextBlock
                                {
                                    Text = group.Label,
                                    FontSize = 13,
                                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                                    Foreground = Res("PnTextPrimary"),
                                },
                                new TextBlock
                                {
                                    Text = group.Period,
                                    FontSize = 11,
                                    Foreground = Res("PnTextSecondary"),
                                    Margin = new Thickness(0, 2, 0, 0),
                                },
                            },
                        },
                        new Image
                        {
                            Source = group.Icon,
                            Height = 26,
                            HorizontalAlignment = HorizontalAlignment.Right,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                    },
                },
            };
            card.Tapped += Group_Tapped;
            Grid.SetColumn(card, i);
            _gridGroups.Children.Add(card);
        }
    }

    private void Group_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: GroupVm group } && !ReferenceEquals(group, _group))
        {
            _group = group;
            RenderGroups();
            RenderRows();
        }
    }

    private void RenderRows()
    {
        _stackRows.Children.Clear();
        if (_group is null)
        {
            _stackRows.Visibility = Visibility.Collapsed;
            return;
        }
        _stackRows.Visibility = Visibility.Visible;
        foreach (RowVm row in _group.Rows)
        {
            _stackRows.Children.Add(BuildRowCard(row));
        }
    }

    private UIElement BuildStar(string tone)
    {
        bool off = tone == "off";
        return new FontIcon
        {
            Glyph = off ? "\uE734" : "\uE735",
            FontSize = 16,
            Foreground = off ? Res("PnStarOff")
                : tone == "gold" ? Accent() : Res("PnStarWhite"),
        };
    }

    private Border BuildRowCard(RowVm row)
    {
        StackPanel headRight = new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        foreach (string tone in row.Stars)
        {
            headRight.Children.Add(BuildStar(tone));
        }
        FontIcon chevron = new() { Glyph = "\uE76C", FontSize = 11, Foreground = Res("PnTextSecondary") };

        Border head = new()
        {
            Padding = new Thickness(14, 11, 14, 11),
            Background = Res("PnStageHead"),
            Child = new Grid
            {
                Children =
                {
                    new TextBlock
                    {
                        Text = row.Name,
                        FontSize = 14.5,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Foreground = Res("PnTextPrimary"),
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 12,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Center,
                        Children = { headRight, chevron },
                    },
                },
            },
        };

        StackPanel body = new() { Spacing = 0 };
        for (int i = 0; i < row.Diffs.Count; i++)
        {
            DiffVm diff = row.Diffs[i];
            if (i > 0)
            {
                body.Children.Add(new Border { Height = 1, Background = Res("PnStageHead") });
            }
            body.Children.Add(diff.Record is null ? BuildNoneBlock(diff.Label) : BuildRecordBlock(diff));
        }

        Border content = new()
        {
            Padding = new Thickness(14, 2, 14, 8),
            Background = Res("PnStageBody"),
            Visibility = Visibility.Collapsed,
            Child = body,
        };

        var card = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderBrush = Res("PnStageHead"),
            BorderThickness = new Thickness(1),
            Background = Res("PnStageBody"),
        };
        var grid = new Grid();
        var stack = new StackPanel();
        stack.Children.Add(head);
        stack.Children.Add(content);
        grid.Children.Add(stack);
        card.Child = grid;

        head.Tapped += (_, _) =>
        {
            bool open = content.Visibility == Visibility.Visible;
            content.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
            chevron.Glyph = open ? "\uE76C" : "\uE70D";
        };
        return card;
    }

    private Border BuildNoneBlock(string label)
    {
        var nameText = new TextBlock
        {
            Text = label,
            FontSize = 13.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Res("PnTextSecondary"),
        };
        var noneBorder = new Border
        {
            Child = new TextBlock
            {
                Text = S("noInfo"),
                FontSize = 16,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Foreground = Res("PnTextSecondary"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(nameText);
        grid.Children.Add(noneBorder);
        Grid.SetRow(noneBorder, 1);
        return new Border { MinHeight = 84, Child = grid };
    }

    private Border BuildRecordBlock(DiffVm diff)
    {
        var record = diff.Record!;

        var unitsPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (UnitVm unit in record.Units)
        {
            unitsPanel.Children.Add(new Grid
            {
                Width = 56,
                Height = 66,
                Children =
                {
                    new Image { Height = 66, Width = 56, Source = unit.Portrait, Stretch = Stretch.UniformToFill },
                    new Border
                    {
                        Height = 30,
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
                    new TextBlock
                    {
                        Margin = new Thickness(5, 0, 0, 3),
                        VerticalAlignment = VerticalAlignment.Bottom,
                        FontSize = 11,
                        FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                        Foreground = new SolidColorBrush(AriettaColor(0xEE, 0xEE, 0xEB, 0xEB)),
                        Text = unit.LevelText,
                    },
                    new Image
                    {
                        Width = 19,
                        Height = 19,
                        Margin = new Thickness(0, 0, 4, 3),
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Bottom,
                        Source = unit.Badge,
                        Visibility = unit.BadgeVisibility,
                    },
                },
            });
        }

        Grid unitsGrid = new()
        {
            ColumnSpacing = 8,
            Children =
            {
                new ScrollViewer
                {
                    HorizontalScrollMode = ScrollMode.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Content = unitsPanel,
                },
                new TextBlock
                {
                    Text = record.Time,
                    FontSize = 16,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                    Foreground = Res("PnTimeGold"),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            },
        };
        Grid.SetColumn((FrameworkElement)unitsGrid.Children[1], 1);
        unitsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        unitsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        return new Border
        {
            Padding = new Thickness(0, 9, 0, 7),
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new Grid
                    {
                        Children =
                        {
                            new TextBlock
                            {
                                Text = diff.Label,
                                FontSize = 13.5,
                                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                                Foreground = Res("PnTextPrimary"),
                            },
                            new TextBlock
                            {
                                Text = record.Date,
                                FontSize = 11.5,
                                Foreground = Res("PnTextSecondary"),
                                HorizontalAlignment = HorizontalAlignment.Right,
                                VerticalAlignment = VerticalAlignment.Center,
                            },
                        },
                    },
                    unitsGrid,
                },
            },
        };
    }

    private void Tabs_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        double delta = e.GetCurrentPoint((UIElement)sender).Properties.MouseWheelDelta;
        _scrollTabs.ChangeView(_scrollTabs.HorizontalOffset - delta, null, null);
        e.Handled = true;
    }

    private Button BuildCapsuleButton()
    {
        var refresh = new Button
        {
            Style = (Style)Application.Current.Resources["KuroBbsEdgeButtonStyle"],
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new FontIcon { FontSize = 14, Glyph = "\uE72C" },
                    new TextBlock { Text = ProviderData.T("provider.page.refresh"), VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        refresh.Click += (_, _) =>
        {
            if (!_ringLoad.IsActive)
            {
                _ = LoadAsync();
            }
        };
        return refresh;
    }

    private void ShowPlaceholder(string message)
    {
        _ringLoad.IsActive = false;
        _textError.Text = message;
        _textError.Visibility = Visibility.Visible;
        _scrollContent.Visibility = Visibility.Collapsed;
        _stackActions.Visibility = Visibility.Collapsed;
        _textTitle.Visibility = Visibility.Collapsed;
        _scrollTabs.Visibility = Visibility.Collapsed;
        _gridGroups.Visibility = Visibility.Collapsed;
        _stackRows.Visibility = Visibility.Collapsed;
    }

    private void ShowError(string message)
    {
        _textError.Text = message;
        _textError.Visibility = Visibility.Visible;
        _scrollContent.Visibility = Visibility.Collapsed;
        _scrollTabs.Visibility = Visibility.Collapsed;
        _gridGroups.Visibility = Visibility.Collapsed;
        _stackRows.Visibility = Visibility.Collapsed;
    }

    private string S(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object
            && e.TryGetProperty(name, out JsonElement v)
            && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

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
        "PnTextPrimary" => CacheBrush(ref _pnTextPrimary, 0xF2, 0xF2, 0xF2),
        "PnTextSecondary" => CacheBrush(ref _pnTextSecondary, 0xA6, 0xA6, 0xA6),
        "PnStageHead" => CacheBrush(ref _pnStageHead, a: 0x0B),
        "PnStageBody" => CacheBrush(ref _pnStageBody, a: 0x14),
        "PnTabOnBg" => CacheBrush(ref _pnTabOnBg, 0xFB, 0xF1, 0x21, 0x1A),
        "PnTabOnStroke" => CacheBrush(ref _pnTabOnStroke, 0xFB, 0xF1, 0x21, 0x73),
        "PnStarGold" => CacheBrush(ref _pnStarGold, 0xFB, 0xF1, 0x21),
        "PnStarWhite" => CacheBrush(ref _pnStarWhite, 0xF2, 0xF2, 0xF2),
        "PnStarOff" => CacheBrush(ref _pnStarOff, a: 0x47),
        "PnTimeGold" => CacheBrush(ref _pnTimeGold, 0xFB, 0xF1, 0x21),
        _ => new SolidColorBrush(Microsoft.UI.Colors.Transparent),
    };

    private Brush? _pnTextPrimary, _pnTextSecondary, _pnStageHead, _pnStageBody,
        _pnTabOnBg, _pnTabOnStroke, _pnStarGold, _pnStarWhite, _pnStarOff, _pnTimeGold;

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

    private sealed class UnitVm
    {
        public ImageSource? Portrait { get; set; }
        public string LevelText { get; set; } = "";
        public ImageSource? Badge { get; set; }
        public Visibility BadgeVisibility { get; set; } = Visibility.Collapsed;
    }

    private sealed class TabVm
    {
        public string Key { get; set; } = "";
        public string Label { get; set; } = "";
        public ImageSource? Icon { get; set; }
        public bool Current { get; set; }
        public List<GroupVm> Groups { get; } = new();
    }

    private sealed class GroupVm
    {
        public string Key { get; set; } = "";
        public string Label { get; set; } = "";
        public string Period { get; set; } = "";
        public ImageSource? Icon { get; set; }
        public bool Current { get; set; }
        public List<RowVm> Rows { get; } = new();
    }

    private sealed class RowVm
    {
        public string Name { get; set; } = "";
        public List<string> Stars { get; } = new();
        public List<DiffVm> Diffs { get; } = new();
    }

    private sealed class DiffVm
    {
        public string Label { get; set; } = "";
        public RecordVm? Record { get; set; }
    }

    private sealed class RecordVm
    {
        public string Date { get; set; } = "";
        public string Time { get; set; } = "";
        public ObservableCollection<UnitVm> Units { get; } = new();
    }
}
