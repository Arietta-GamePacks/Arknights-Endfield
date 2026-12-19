using Arietta.Core;
using Arietta.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Arietta.PluginApi;
using Microsoft.UI.Xaml.Markup;
using Windows.System;
using Windows.UI;

namespace Endfield.Plugin;

public sealed class PackSectionPage : Page, IPluginPageInitialize, IPluginPanelContent
{
    private InfoBar InfoBar_Section = null!;
    private StackPanel Stack_Actions = null!, Stack_Title = null!, Stack_Content = null!, Stack_Root = null!;
    private TextBlock TextBlock_Title = null!, TextBlock_Period = null!, TextBlock_Placeholder = null!;
    private bool _initialized;

    public PackSectionPage()
    {

        ProviderData.SetLanguage(GamePack.LanguageTagFor(Arietta.Localization.UiLanguage.Current));
        var root = (Grid)XamlReader.Load(ReadEmbeddedView("Endfield.Plugin.Pages.PackSectionPage.xaml"));
        Content = root;
        InfoBar_Section = (InfoBar)root.FindName("InfoBar_Section")!;
        Stack_Actions = (StackPanel)root.FindName("Stack_Actions")!;
        Stack_Title = (StackPanel)root.FindName("Stack_Title")!;
        TextBlock_Title = (TextBlock)root.FindName("TextBlock_Title")!;
        TextBlock_Period = (TextBlock)root.FindName("TextBlock_Period")!;
        Stack_Root = (StackPanel)root.FindName("Stack_Root")!;
        Stack_Content = (StackPanel)root.FindName("Stack_Content")!;
        TextBlock_Placeholder = (TextBlock)root.FindName("TextBlock_Placeholder")!;

    }

    private static string ReadEmbeddedView(string resource)
    {
        using Stream? stream = typeof(PackSectionPage).Assembly.GetManifestResourceStream(resource);
        if (stream is null)
        {
            throw new InvalidOperationException($"Missing embedded view: {resource}");
        }
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public string PanelId { get; set; } = "";
    public string PanelJson { get; set; } = "";
    public string Error { get; set; } = "";

    public Task InitializeAsync()
    {
        _initialized = true;
        JsonElement? panel = null;
        try
        {
            if (!string.IsNullOrEmpty(PanelJson))
            {
                panel = JsonDocument.Parse(PanelJson).RootElement.Clone();
            }
        }
        catch { }
        RenderPanel(panel, Error);
        return Task.CompletedTask;
    }

    private GamePack? Pack => GamePackService.Packs.FirstOrDefault(p => p.Id == PackInfo.Id);

    private async Task RefreshAsync()
    {
        GamePack? pack = Pack;
        if (pack is null || !_initialized)
        {
            return;
        }
        try
        {
            var req = new JsonObject
            {
                ["credential"] = PackCredentialStore.ReadCredential(pack),
                ["server"] = pack.ServerCode,
                ["data_dir"] = PackCredentialStore.DataDir(pack),
            };
            JsonObject model = await SklandMethods.CommunityModel(req, CancellationToken.None);
            JsonElement root = JsonDocument.Parse(model.ToJsonString()).RootElement.Clone();
            TryGetString(root, "error", out string modelError);
            JsonElement? panel = null;
            if (root.TryGetProperty("panels", out JsonElement panels)
                && panels.TryGetProperty(PanelId, out JsonElement p))
            {
                panel = p.Clone();
            }
            RenderPanel(panel, modelError.Length > 0 ? modelError : Error);
        }
        catch (Exception ex)
        {
            RenderPanel(null, ex.Message);
        }
    }

    private void RenderPanel(JsonElement? panel, string? error)
    {

        Stack_Actions.Children.Clear();
        Stack_Content.Children.Clear();
        TextBlock_Placeholder.Visibility = Visibility.Collapsed;
        InfoBar_Section.IsOpen = false;
        Stack_Actions.Visibility = Visibility.Visible;
        Stack_Content.Visibility = Visibility.Visible;
        Stack_Title.Visibility = Visibility.Collapsed;
        TextBlock_Period.Visibility = Visibility.Collapsed;

        if (!string.IsNullOrWhiteSpace(error))
        {
            InfoBar_Section.Message = error;
            InfoBar_Section.IsOpen = true;
        }

        if (panel is JsonElement { ValueKind: JsonValueKind.Object } placeholderPanel
            && TryGetString(placeholderPanel, "placeholder", out string placeholder)
            && placeholder.Length > 0)
        {
            TextBlock_Placeholder.Text = placeholder;
            TextBlock_Placeholder.Visibility = Visibility.Visible;
            Stack_Actions.Visibility = Visibility.Collapsed;
            Stack_Title.Visibility = Visibility.Collapsed;
            Stack_Content.Visibility = Visibility.Collapsed;
            return;
        }

        if (panel is not JsonElement { ValueKind: JsonValueKind.Object } p)
        {
            Stack_Title.Visibility = Visibility.Collapsed;
            if (string.IsNullOrWhiteSpace(error))
            {
                InfoBar_Section.Message = ProviderData.T("p.page.noPanelData");
                InfoBar_Section.IsOpen = true;
            }
            return;
        }

        Stack_Actions.Children.Add(BuildRefreshButton());

        JsonElement header = default;
        bool hasSignCard =
            p.TryGetProperty("calendar", out JsonElement calendar)
            && calendar.ValueKind == JsonValueKind.Array && CardsExist(calendar)
            && p.TryGetProperty("header", out header)
            && header.ValueKind == JsonValueKind.Object;
        if (hasSignCard)
        {
            Stack_Title.Visibility = Visibility.Collapsed;
            if (header.TryGetProperty("actions", out JsonElement actions)
                && actions.ValueKind == JsonValueKind.Array)
            {
                Stack_Actions.Children.Add(BuildActionButtons(actions));
            }
            TryGetString(p, "title", out string cardTitle);
            Stack_Content.Children.Add(BuildSignCard(cardTitle, header, calendar));
        }
        else
        {
            if (TryGetString(p, "title", out string title) && title.Length > 0)
            {
                TextBlock_Title.Text = title;
                Stack_Title.Visibility = Visibility.Visible;
            }
            if (TryGetString(p, "period", out string period) && period.Length > 0)
            {
                TextBlock_Period.Text = period;
                TextBlock_Period.Visibility = Visibility.Visible;
            }
            if (p.TryGetProperty("calendar", out JsonElement plainCalendar)
                && plainCalendar.ValueKind == JsonValueKind.Array && CardsExist(plainCalendar))
            {
                Stack_Content.Children.Add(BuildCalendar(plainCalendar));
            }
        }

        if (p.TryGetProperty("cards", out JsonElement cards) && cards.ValueKind == JsonValueKind.Array
            && CardsExist(cards))
        {
            Stack_Content.Children.Add(BuildCards(cards));
        }
        if (p.TryGetProperty("blocks", out JsonElement blocks) && blocks.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement block in blocks.EnumerateArray())
            {
                if (block.ValueKind == JsonValueKind.Object)
                {
                    Stack_Content.Children.Add(BuildBlock(block));
                }
            }
        }
        if (p.TryGetProperty("records", out JsonElement records) && records.ValueKind == JsonValueKind.Object)
        {
            Stack_Content.Children.Add(BuildRecords(records));
        }
        if (p.TryGetProperty("links", out JsonElement links) && links.ValueKind == JsonValueKind.Array)
        {
            Stack_Content.Children.Add(BuildLinks(links));
        }
        if (!hasSignCard && TryGetString(p, "note", out string note) && note.Length > 0)
        {
            Stack_Content.Children.Add(new TextBlock
            {
                Text = note,
                Opacity = 0.7,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
            });
        }
    }

    private static bool CardsExist(JsonElement array)
    {
        foreach (JsonElement item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object)
            {
                return true;
            }
        }
        return false;
    }

    private UIElement BuildCards(JsonElement cards)
    {
        var items = new ItemsControl { ItemsPanel = BuildWrapPanel(184, 96) };
        foreach (JsonElement card in cards.EnumerateArray())
        {
            if (card.ValueKind != JsonValueKind.Object)
            {
                continue;
            }
            TryGetString(card, "label", out string label);
            TryGetString(card, "value", out string value);
            TryGetString(card, "hint", out string hint);
            TryGetString(card, "tone", out string tone);

            var stack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            if (label.Length > 0)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = label,
                    FontSize = 12,
                    Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
            }
            if (value.Length > 0)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = value,
                    FontSize = 20,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = ToneBrush(tone),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
            }
            if (hint.Length > 0)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = hint,
                    FontSize = 11,
                    Opacity = 0.6,
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 2,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
            }
            items.Items.Add(BuildCardBorder(stack));
        }
        return items;
    }

    private UIElement BuildBlock(JsonElement block)
    {

        bool hasBanner = TryGetString(block, "image", out string image) && image.Length > 0;
        var outer = new StackPanel();
        var stack = new StackPanel { Spacing = 8, Margin = hasBanner ? new Thickness(14, 12, 14, 14) : new Thickness(0) };

        TryGetString(block, "title", out string title);
        TryGetString(block, "subtitle", out string subtitle);
        if (hasBanner)
        {

            outer.Children.Add(BuildBlockBanner(block, image, title, subtitle));
        }
        else if (title.Length > 0)
        {
            stack.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            });
        }

        if (block.TryGetProperty("cards", out JsonElement blockCards) && blockCards.ValueKind == JsonValueKind.Array
            && CardsExist(blockCards))
        {
            stack.Children.Add(BuildChips(block, blockCards));
        }

        if (block.TryGetProperty("rows", out JsonElement rows) && rows.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement row in rows.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }
                TryGetString(row, "label", out string label);
                TryGetString(row, "value", out string value);
                TryGetString(row, "tone", out string tone);
                TryGetString(row, "icon", out string icon);

                var labelStack = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                if (icon.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                {

                    labelStack.Children.Add(new Image
                    {
                        Source = new BitmapImage(new Uri(icon)),
                        Width = 20,
                        Height = 20,
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                }
                labelStack.Children.Add(new TextBlock
                {
                    Text = label,
                    Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                    VerticalAlignment = VerticalAlignment.Center,
                });
                var grid = new Grid { ColumnSpacing = 12 };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.Children.Add(labelStack);
                var valueText = new TextBlock
                {
                    Text = value,
                    Foreground = ToneBrush(tone),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                Grid.SetColumn(valueText, 1);
                grid.Children.Add(valueText);
                stack.Children.Add(grid);
            }
        }

        if (block.TryGetProperty("bars", out JsonElement bars) && bars.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement bar in bars.EnumerateArray())
            {
                if (bar.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }
                TryGetString(bar, "label", out string label);
                TryGetInt(bar, "value", out int value);
                TryGetInt(bar, "total", out int total);
                if (total <= 0)
                {
                    continue;
                }

                var barStack = new StackPanel { Spacing = 4, Margin = new Thickness(0, 4, 0, 0) };
                var head = new Grid { ColumnSpacing = 12 };
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                head.Children.Add(new TextBlock
                {
                    Text = label,
                    FontSize = 12,
                    Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                });
                head.Children.Add(new TextBlock
                {
                    Text = string.Create(CultureInfo.InvariantCulture, $"{value} / {total}"),
                    FontSize = 12,
                    HorizontalAlignment = HorizontalAlignment.Right,
                });
                barStack.Children.Add(head);
                barStack.Children.Add(new ProgressBar
                {
                    Maximum = total,
                    Value = Math.Clamp(value, 0, total),
                    Foreground = ThemeBrush("AccentFillColorDefaultBrush"),
                });
                stack.Children.Add(barStack);
            }
        }

        outer.Children.Add(stack);
        return new Border
        {
            Padding = hasBanner ? new Thickness(0) : new Thickness(16),
            CornerRadius = new CornerRadius(8),
            Background = ThemeBrush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = ThemeBrush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Child = outer,
        };
    }

    private UIElement BuildBlockBanner(JsonElement block, string image, string title, string subtitle)
    {

        var grid = new Grid();
        var banner = new Image { Stretch = Stretch.Uniform };
        SetImageSource(banner, image);
        grid.Children.Add(banner);

        if (title.Length > 0)
        {
            grid.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 20,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Foreground = ThemeBrush("TextFillColorPrimaryBrush"),
                Margin = new Thickness(18, 16, 16, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
            });
            if (subtitle.Length > 0)
            {
                grid.Children.Add(new TextBlock
                {
                    Text = subtitle,
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromArgb(204, 255, 255, 255)),
                    Margin = new Thickness(18, 48, 16, 0),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                });
            }
        }

        if (block.TryGetProperty("imageOverlay", out JsonElement ov) && ov.ValueKind == JsonValueKind.Object)
        {
            TryGetString(ov, "label", out string label);
            TryGetString(ov, "icon", out string icon);
            TryGetString(ov, "value", out string value);
            TryGetString(ov, "valueIcon", out string valueIcon);

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 14, 0),
            };
            row.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ThemeBrush("TextFillColorPrimaryBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            });
            if (icon.Length > 0)
            {
                var iconImage = new Image { Width = 34, Height = 34, VerticalAlignment = VerticalAlignment.Center };
                SetImageSource(iconImage, icon);
                row.Children.Add(iconImage);
            }

            row.Children.Add(new Rectangle
            {
                Width = 2,
                Height = 26,
                Fill = new SolidColorBrush(Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 0, 0),
            });
            row.Children.Add(new TextBlock
            {
                Text = value,
                FontSize = 30,
                FontWeight = Microsoft.UI.Text.FontWeights.ExtraBold,
                Foreground = HexBrush("#FBF121"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 0, 0),
            });
            if (valueIcon.Length > 0)
            {
                var badge = new Image { Width = 30, Height = 30, VerticalAlignment = VerticalAlignment.Center };
                SetImageSource(badge, valueIcon);
                row.Children.Add(badge);
            }

            var stripGrid = new Grid { Background = new SolidColorBrush(Color.FromArgb(255, 0x35, 0x34, 0x34)) };
            stripGrid.Children.Add(new Rectangle
            {
                Fill = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0.5),
                    EndPoint = new Windows.Foundation.Point(1, 0.5),
                    GradientStops =
                    {
                        new GradientStop { Color = Color.FromArgb(0x99, 0x06, 0x4C, 0xBD), Offset = 0 },
                        new GradientStop { Color = Color.FromArgb(0x66, 0x06, 0x4C, 0xBD), Offset = 0.19 },
                        new GradientStop { Color = Color.FromArgb(0x00, 0x06, 0x4C, 0xBD), Offset = 0.47 },
                    },
                },
            });
            stripGrid.Children.Add(row);
            grid.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(14, 0, 0, 8),
                CornerRadius = new CornerRadius(2),
                BorderThickness = new Thickness(3, 0, 0, 0),
                BorderBrush = new SolidColorBrush(Color.FromArgb(255, 0x65, 0xC2, 0xFE)),
                Child = stripGrid,
            });
        }
        return grid;
    }

    private UIElement BuildChips(JsonElement block, JsonElement cards)
    {

        var grid = new Grid { ColumnSpacing = 0 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });

        int index = 0;
        foreach (JsonElement card in cards.EnumerateArray())
        {
            if (card.ValueKind != JsonValueKind.Object)
            {
                continue;
            }
            TryGetString(card, "label", out string label);
            TryGetString(card, "value", out string value);
            TryGetString(card, "tone", out string tone);
            TryGetString(card, "icon", out string icon);

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (icon.Length > 0)
            {
                var iconImage = new Image { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center };
                SetImageSource(iconImage, icon);
                row.Children.Add(iconImage);
            }
            row.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12,
                Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var valueText = new TextBlock
            {
                Text = value,
                FontSize = 15,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Foreground = ToneBrush(tone),
                VerticalAlignment = VerticalAlignment.Center,
            };

            var cell = new Grid { ColumnSpacing = 8 };
            cell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            cell.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            cell.Children.Add(row);
            Grid.SetColumn(valueText, 1);
            cell.Children.Add(valueText);

            var chip = new Border
            {
                Height = 44,
                Padding = new Thickness(12, 0, 12, 0),
                CornerRadius = new CornerRadius(4),
                Background = ThemeBrush("ControlFillColorSecondaryBrush"),
                Child = cell,
            };

            int col = index % 2 == 0 ? 0 : 2;
            int row2 = index / 2;
            while (grid.RowDefinitions.Count <= row2)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });
            }
            Grid.SetColumn(chip, col);
            Grid.SetRow(chip, row2);
            if (grid.RowDefinitions.Count > 2)
            {
                Grid.SetColumnSpan(chip, 3);
            }
            grid.Children.Add(chip);
            index++;
        }
        return grid;
    }

    private UIElement BuildRecords(JsonElement records)
    {
        var stack = new StackPanel { Spacing = 12 };
        if (TryGetString(records, "bestLabel", out string bestLabel)
            && records.TryGetProperty("best", out JsonElement best)
            && best.ValueKind == JsonValueKind.Object)
        {
            stack.Children.Add(SectionHead(bestLabel));
            stack.Children.Add(BuildRecordCard(best, true));
        }
        if (TryGetString(records, "historyLabel", out string historyLabel))
        {
            stack.Children.Add(SectionHead(historyLabel));
            bool any = false;
            if (records.TryGetProperty("items", out JsonElement items) && items.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement r in items.EnumerateArray())
                {
                    if (r.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }
                    stack.Children.Add(BuildRecordCard(r, false));
                    any = true;
                }
            }
            if (!any && TryGetString(records, "empty", out string empty) && empty.Length > 0)
            {
                stack.Children.Add(new Border
                {
                    Padding = new Thickness(16),
                    CornerRadius = new CornerRadius(8),
                    Background = ThemeBrush("CardBackgroundFillColorDefaultBrush"),
                    BorderBrush = ThemeBrush("CardStrokeColorDefaultBrush"),
                    BorderThickness = new Thickness(1),
                    Child = new TextBlock
                    {
                        Text = empty,
                        Opacity = 0.6,
                        FontSize = 12.5,
                    },
                });
            }
        }
        return stack;
    }

    private static UIElement SectionHead(string text) => new TextBlock
    {
        Text = text,
        FontSize = 14,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Foreground = ThemeBrush("TextFillColorTertiaryBrush"),
        Margin = new Thickness(0, 4, 0, 0),
    };

    private UIElement BuildRecordCard(JsonElement r, bool isBest)
    {
        var pack = Pack;
        string titleText = "";
        string titleTone = "";
        if (r.TryGetProperty("state", out JsonElement state) && state.ValueKind == JsonValueKind.Object)
        {
            TryGetString(state, "text", out titleText);
            TryGetString(state, "tone", out titleTone);
        }
        TryGetString(r, "date", out string date);
        TryGetString(r, "subImage", out string subImage);
        TryGetString(r, "background", out string background);

        var main = new StackPanel
        {
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(18, 10, 0, 12),
        };
        main.Children.Add(new TextBlock
        {
            Text = titleText,
            FontSize = 20,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            Foreground = titleTone == "bad" ? HexBrush("#FD4014") : HexBrush("#FBF121"),
        });
        if (subImage.Length > 0 && pack?.ResolveAssetPath(subImage) is string subFile)
        {
            main.Children.Add(new Image
            {
                Height = 16,
                HorizontalAlignment = HorizontalAlignment.Left,
                Source = new BitmapImage(new Uri(subFile)),
            });
        }

        var grp1 = new StackPanel { Spacing = 6 };
        if (r.TryGetProperty("count", out JsonElement count) && count.ValueKind == JsonValueKind.Object)
        {
            TryGetString(count, "value", out string countValue);
            var indRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
            };
            indRow.Children.Add(new TextBlock
            {
                Text = countValue,
                FontSize = 30,
                FontWeight = Microsoft.UI.Text.FontWeights.ExtraBold,
                Foreground = HexBrush("#FBF121"),
                VerticalAlignment = VerticalAlignment.Center,
            });
            if (TryGetString(count, "arrow", out string arrow) && arrow.Length > 0)
            {
                var arr = new Image { Width = 9, Height = 8, VerticalAlignment = VerticalAlignment.Center };
                SetImageSource(arr, arrow);
                indRow.Children.Add(arr);
            }
            if (count.TryGetProperty("pips", out JsonElement pips) && pips.ValueKind == JsonValueKind.Array)
            {
                var pipRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
                foreach (JsonElement pip in pips.EnumerateArray())
                {
                    if (pip.ValueKind == JsonValueKind.String && pip.GetString() is string pipPath && pipPath.Length > 0)
                    {
                        var pipImage = new Image { Width = 20, Height = 20 };
                        SetImageSource(pipImage, pipPath);
                        pipRow.Children.Add(pipImage);
                    }
                }
                indRow.Children.Add(pipRow);
            }
            grp1.Children.Add(indRow);
        }
        if (r.TryGetProperty("total", out JsonElement total) && total.ValueKind == JsonValueKind.Object)
        {
            TryGetString(total, "label", out string totalLabel);
            TryGetString(total, "icon", out string totalIcon);
            TryGetString(total, "badge", out string badge);
            var totalRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
            };
            if (totalIcon.Length > 0)
            {
                var totalIconImage = new Image { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };
                SetImageSource(totalIconImage, totalIcon);
                totalRow.Children.Add(totalIconImage);
            }
            totalRow.Children.Add(new TextBlock
            {
                Text = totalLabel,
                FontSize = 12.5,
                Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            });
            if (badge.Length > 0)
            {
                totalRow.Children.Add(new Border
                {
                    Background = HexBrush("#FBF121"),
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(6, 1, 6, 1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = badge,
                        FontSize = 10.5,
                        FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                        Foreground = HexBrush("#1A1A05"),
                    },
                });
            }
            grp1.Children.Add(totalRow);
        }

        var grp2 = new StackPanel { Spacing = 6 };
        if (r.TryGetProperty("duration", out JsonElement duration) && duration.ValueKind == JsonValueKind.Object)
        {
            TryGetString(duration, "value", out string durationValue);
            TryGetString(duration, "label", out string durationLabel);
            TryGetString(duration, "icon", out string durationIcon);
            grp2.Children.Add(new TextBlock
            {
                Text = durationValue,
                FontSize = 24,
                FontWeight = Microsoft.UI.Text.FontWeights.ExtraBold,
                Foreground = HexBrush("#FBF121"),
            });
            var durationRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
            if (durationIcon.Length > 0)
            {
                var durationIconImage = new Image { Width = 15, Height = 15 };
                SetImageSource(durationIconImage, durationIcon);
                durationRow.Children.Add(durationIconImage);
            }
            durationRow.Children.Add(new TextBlock
            {
                Text = durationLabel,
                FontSize = 12.5,
                Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            });
            grp2.Children.Add(durationRow);
        }

        var mainGroups = new StackPanel { Spacing = 10 };
        mainGroups.Children.Add(WrapStatGroup(grp1));
        mainGroups.Children.Add(WrapStatGroup(grp2));
        main.Children.Add(mainGroups);

        var charsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 24, 14),
        };
        if (r.TryGetProperty("chars", out JsonElement chars) && chars.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement ch in chars.EnumerateArray())
            {
                if (ch.ValueKind == JsonValueKind.Object)
                {
                    charsRow.Children.Add(BuildCharTile(ch));
                }
            }
        }

        var dateRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 14, 16, 0),
        };
        if (TryGetString(r, "calendarIcon", out string calIcon) && calIcon.Length > 0)
        {
            var calImage = new Image { Width = 14, Height = 14 };
            SetImageSource(calImage, calIcon);
            dateRow.Children.Add(calImage);
        }
        dateRow.Children.Add(new TextBlock
        {
            Text = date,
            FontSize = 12.5,
            Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
        });

        var cardGrid = new Grid { Height = 220, ColumnSpacing = 12 };
        cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (background.Length > 0 && pack?.ResolveAssetPath(background) is string bgFile)
        {
            var bgImage = new Image { Source = new BitmapImage(new Uri(bgFile)), Stretch = Stretch.UniformToFill };
            bgImage.SetValue(Grid.ColumnSpanProperty, 2);
            cardGrid.Children.Add(bgImage);
        }
        var shade = new Rectangle
        {
            Fill = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0.5),
                EndPoint = new Windows.Foundation.Point(1, 0.5),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0xC2, 0x0C, 0x0B, 0x06), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0x66, 0x0C, 0x0B, 0x06), Offset = 0.55 },
                    new GradientStop { Color = Color.FromArgb(0x2E, 0x0C, 0x0B, 0x06), Offset = 1 },
                },
            },
        };
        shade.SetValue(Grid.ColumnSpanProperty, 2);
        cardGrid.Children.Add(shade);
        Grid.SetColumn(main, 0);
        cardGrid.Children.Add(main);
        Grid.SetColumn(charsRow, 1);
        cardGrid.Children.Add(charsRow);
        dateRow.SetValue(Grid.ColumnSpanProperty, 2);
        cardGrid.Children.Add(dateRow);
        return new Border
        {
            CornerRadius = new CornerRadius(8),
            Child = cardGrid,
        };
    }

    private static UIElement BuildAvatarArt(string avatar)
    {
        var art = new Grid
        {
            Width = 72,
            Height = 160,
            Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, 72, 160) },
        };
        art.Children.Add(new Image
        {
            Width = 114,
            Height = 160,
            HorizontalAlignment = HorizontalAlignment.Center,
            Stretch = Stretch.UniformToFill,
            Source = new BitmapImage(new Uri(avatar)),
        });
        return art;
    }

    private UIElement BuildCharTile(JsonElement ch)
    {
        var pack = Pack;
        TryGetString(ch, "avatar", out string avatar);
        TryGetInt(ch, "level", out int level);
        TryGetString(ch, "mark", out string mark);

        var tile = new Grid { Width = 72, Height = 160 };

            tile.Children.Add(new Border
            {
                Width = 72,
                Height = 160,
                CornerRadius = new CornerRadius(5, 5, 0, 0),
                Background = ThemeBrush("ControlFillColorSecondaryBrush"),
                Child = avatar.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? BuildAvatarArt(avatar) : null,
            });

        tile.Children.Add(new Rectangle
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Height = 72,
            Fill = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0.5, 0),
                EndPoint = new Windows.Foundation.Point(0.5, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0x00, 0x23, 0x23, 0x22), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0xE6, 0x23, 0x23, 0x22), Offset = 0.5433 },
                    new GradientStop { Color = Color.FromArgb(0xFF, 0x23, 0x23, 0x22), Offset = 1 },
                },
            },
        });
        var lv = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(7, 0, 0, 10),
        };
        lv.Children.Add(new TextBlock
        {
            Text = "LV",
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = ThemeBrush("TextFillColorPrimaryBrush"),
        });
        lv.Children.Add(new TextBlock
        {
            Text = level > 0 ? level.ToString(CultureInfo.InvariantCulture) : "",
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            Foreground = ThemeBrush("TextFillColorPrimaryBrush"),
        });
        tile.Children.Add(lv);
        if (mark.Length > 0 && pack?.ResolveAssetPath(mark) is string markFile)
        {
            tile.Children.Add(new Image
            {
                Width = 19,
                Height = 19,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 5, 10),
                Source = new BitmapImage(new Uri(markFile)),
            });
        }
        return tile;
    }

    private static UIElement WrapStatGroup(UIElement child) => new Border
    {
        BorderThickness = new Thickness(3, 0, 0, 0),
        BorderBrush = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0.5, 0),
            EndPoint = new Windows.Foundation.Point(0.5, 1),
            GradientStops =
            {
                new GradientStop { Color = Color.FromArgb(255, 0xFF, 0x7A, 0xB8), Offset = 0 },
                new GradientStop { Color = Color.FromArgb(255, 0x8A, 0x5C, 0xFF), Offset = 1 },
            },
        },
        Padding = new Thickness(12, 0, 0, 0),
        Child = child,
    };

    private UIElement BuildRefreshButton()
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
                    new TextBlock { Text = ProviderData.T("p.page.refresh"), VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        refresh.Click += (_, _) => _ = RefreshAsync();
        return refresh;
    }

    private UIElement BuildActionButtons(JsonElement actions)
    {
        var stack = new StackPanel { Orientation = Orientation.Vertical, Spacing = 8 };

        foreach (JsonElement action in actions.EnumerateArray())
        {
            if (action.ValueKind != JsonValueKind.Object
                || !TryGetString(action, "id", out string id) || id.Length == 0)
            {
                continue;
            }
            TryGetString(action, "label", out string label);
            bool disabled = action.TryGetProperty("disabled", out JsonElement disabledEl)
                && disabledEl.ValueKind == JsonValueKind.True;
            var button = new Button
            {
                Content = new TextBlock { Text = label.Length > 0 ? label : id },
                Style = (Style)Application.Current.Resources["KuroBbsEdgeButtonStyle"],
                IsEnabled = !disabled,
            };
            string captured = id;
            string capturedLabel = label.Length > 0 ? label : id;
            button.Click += (_, _) => _ = RunActionAsync(captured, capturedLabel);
            stack.Children.Add(button);
        }
        return stack;
    }

    private async Task RunActionAsync(string actionId, string label)
    {
        GamePack? pack = Pack;
        if (pack is null)
        {
            ShowInfo(InfoBarSeverity.Warning, ProviderData.T("p.page.noPack"));
            return;
        }
        try
        {
            JsonElement result = await GamePackService.RunProviderAsync(
                pack, "community-action",
                new { action = actionId, credential = PackCredentialStore.ReadCredential(pack),
                      server = pack.ServerCode }, 60);

            if (result.ValueKind == JsonValueKind.Object
                && result.TryGetProperty("webWindow", out JsonElement win)
                && win.ValueKind == JsonValueKind.Object
                && TryGetString(win, "url", out string webUrl)
                && Uri.TryCreate(webUrl, UriKind.Absolute, out _))
            {
                TryGetString(win, "title", out string webTitle);
                TryGetString(win, "ua", out string webUa);
                TryGetString(win, "script", out string webScript);
                PackWebWindow.Show(
                    webTitle.Length > 0 ? webTitle : label, webUrl,
                    webUa.Length > 0 ? webUa : null,
                    webScript.Length > 0 ? webScript : null);
                return;
            }
            bool ok = result.ValueKind == JsonValueKind.Object
                && result.TryGetProperty("ok", out JsonElement okEl)
                && okEl.ValueKind == JsonValueKind.True;
            string message = "";
            if (result.ValueKind == JsonValueKind.Object
                && result.TryGetProperty("message", out JsonElement msgEl)
                && msgEl.ValueKind == JsonValueKind.String)
            {
                message = msgEl.GetString() ?? "";
            }
            ShowInfo(ok ? InfoBarSeverity.Success : InfoBarSeverity.Error,
                string.IsNullOrWhiteSpace(message) ? (ok ? ProviderData.T("p.page.actionOk", label) : ProviderData.T("p.page.actionFail", label)) : message);
            if (ok)
            {
                await RefreshAsync();
            }
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogWarning(ex, "Pack community action failed");
            ShowInfo(InfoBarSeverity.Error, ProviderData.T("p.page.actionFailEx", label, ex.Message));
        }
    }

    private void ShowInfo(InfoBarSeverity severity, string message)
    {
        InfoBar_Section.Severity = severity;
        InfoBar_Section.Title = "";
        InfoBar_Section.Message = message;
        InfoBar_Section.IsOpen = true;
    }

    private UIElement BuildSignCard(string title, JsonElement header, JsonElement calendar)
    {
        var stack = new StackPanel { Spacing = 12 };

        var head = new Grid { ColumnSpacing = 16 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        titleRow.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (header.TryGetProperty("status", out JsonElement status)
            && status.ValueKind == JsonValueKind.Object
            && TryGetString(status, "text", out string statusText) && statusText.Length > 0)
        {
            TryGetString(status, "tone", out string statusTone);
            titleRow.Children.Add(new TextBlock
            {
                Text = statusText,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = ToneBrush(statusTone),
            });
        }
        left.Children.Add(titleRow);
        if (TryGetString(header, "progress", out string progress) && progress.Length > 0)
        {
            left.Children.Add(new TextBlock
            {
                Text = progress,
                FontSize = 12,
                Foreground = ThemeBrush("TextFillColorTertiaryBrush"),
            });
        }
        head.Children.Add(left);
        Grid.SetColumn(left, 0);

        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 24,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (header.TryGetProperty("extra", out JsonElement extra) && extra.ValueKind == JsonValueKind.Object)
        {
            var extraPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (TryGetString(extra, "label", out string extraLabel) && extraLabel.Length > 0)
            {
                extraPanel.Children.Add(new TextBlock
                {
                    Text = extraLabel,
                    FontSize = 12,
                    Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            if (extra.TryGetProperty("items", out JsonElement extraItems)
                && extraItems.ValueKind == JsonValueKind.Array)
            {
                var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                foreach (JsonElement item in extraItems.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object)
                    {
                        chips.Children.Add(BuildRewardChip(item));
                    }
                }
                extraPanel.Children.Add(chips);
            }
            right.Children.Add(extraPanel);
        }
        if (header.TryGetProperty("toggles", out JsonElement toggles)
            && toggles.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement toggleEl in toggles.EnumerateArray())
            {
                if (toggleEl.ValueKind != JsonValueKind.Object
                    || !TryGetString(toggleEl, "id", out string toggleId) || toggleId.Length == 0)
                {
                    continue;
                }
                TryGetString(toggleEl, "label", out string toggleLabel);
                var toggle = new ToggleSwitch
                {
                    MinWidth = 0,
                    Padding = new Thickness(0),
                    IsOn = IsToggleOn(toggleId),
                };
                toggle.Header = new TextBlock
                {
                    FontSize = 12,
                    Text = toggleLabel.Length > 0 ? toggleLabel : toggleId,
                };
                string captured = toggleId;
                toggle.Toggled += (_, _) => SaveToggle(captured, toggle.IsOn);
                right.Children.Add(toggle);
            }
        }
        head.Children.Add(right);
        Grid.SetColumn(right, 1);

        stack.Children.Add(head);
        stack.Children.Add(BuildCalendar(calendar));

        return new Border
        {
            Padding = new Thickness(16),
            CornerRadius = new CornerRadius(8),
            Background = ThemeBrush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = ThemeBrush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Child = stack,
        };
    }

    private UIElement BuildRewardChip(JsonElement item)
    {
        TryGetString(item, "name", out string name);
        TryGetString(item, "icon", out string icon);

        bool done = item.TryGetProperty("done", out JsonElement doneEl)
                    && doneEl.ValueKind == JsonValueKind.True;
        bool available = item.TryGetProperty("available", out JsonElement availEl)
                         && availEl.ValueKind == JsonValueKind.True;

        var cell = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
        if (icon.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            cell.Children.Add(new Image
            {
                Source = new BitmapImage(new Uri(icon)),
                Width = 34,
                Height = 34,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
        }
        if (name.Length > 0)
        {
            cell.Children.Add(new TextBlock
            {
                Text = name,
                FontSize = 10,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = ThemeBrush("TextFillColorPrimaryBrush"),
            });
        }

        var grid = new Grid();
        if (done)
        {
            grid.Opacity = 0.55;
        }
        grid.Children.Add(cell);
        if (done)
        {
            grid.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Background = ThemeBrush("AccentFillColorDefaultBrush"),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(5, 1, 5, 1),
                Child = new TextBlock
                {
                    FontSize = 10,
                    Text = "✓",
                    Foreground = ThemeBrush("TextOnAccentFillColorPrimaryBrush"),
                },
            });
        }
        return new Border
        {
            Width = 72,
            Height = 72,
            Padding = new Thickness(4, 10, 4, 6),
            CornerRadius = new CornerRadius(8),
            Background = ThemeBrush("ControlFillColorSecondaryBrush"),
            BorderBrush = available ? ThemeBrush("AccentFillColorDefaultBrush")
                                    : ThemeBrush("ControlStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(available ? 2 : 1),
            Child = grid,
        };
    }

    private const string TogglePrefix = "GamePack_CommunityToggle_";

    private static string ToggleKey(string packId, string toggleId)
        => TogglePrefix + PackCredentialStore.Sanitize(packId) + "_" + toggleId;

    private bool IsToggleOn(string toggleId)
    {
        GamePack? pack = Pack;
        if (pack is null)
        {
            return true;
        }

        return AppConfig.GetConfig(ToggleKey(pack.Id, toggleId)) != "0";
    }

    private void SaveToggle(string toggleId, bool on)
    {
        GamePack? pack = Pack;
        if (pack is null)
        {
            return;
        }
        AppConfig.SetConfig(ToggleKey(pack.Id, toggleId), on ? "1" : "0");
    }

    private UIElement BuildCalendar(JsonElement calendar)
    {
        var items = new ItemsControl { ItemsPanel = BuildWrapPanel(88, 104) };
        foreach (JsonElement day in calendar.EnumerateArray())
        {
            if (day.ValueKind != JsonValueKind.Object)
            {
                continue;
            }
            TryGetInt(day, "day", out int number);
            TryGetString(day, "award", out string award);

            bool done = day.TryGetProperty("done", out JsonElement doneEl)
                        && doneEl.ValueKind == JsonValueKind.True;
            bool available = day.TryGetProperty("available", out JsonElement availEl)
                             && availEl.ValueKind == JsonValueKind.True;
            TryGetString(day, "icon", out string icon);

            var cell = new Grid();
            var stack = new StackPanel { Spacing = 3 };
            stack.Children.Add(new TextBlock
            {
                Text = number > 0 ? ProviderData.T("p.page.dayN", number) : "",
                FontSize = 10,
                TextAlignment = TextAlignment.Center,
                Foreground = available ? ThemeBrush("AccentFillColorDefaultBrush")
                                       : ThemeBrush("TextFillColorSecondaryBrush"),
            });
            if (icon.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                stack.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Background = ThemeBrush("ControlFillColorDefaultBrush"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Padding = new Thickness(2),
                    Child = new Image
                    {
                        Width = 46,
                        Height = 46,
                        Source = new BitmapImage(new Uri(icon)),
                    },
                });
            }
            if (award.Length > 0)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = award,
                    FontSize = 10,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 1,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = ThemeBrush("TextFillColorPrimaryBrush"),
                });
            }
            cell.Children.Add(stack);
            if (done)
            {

                stack.Opacity = 0.55;
                cell.Children.Add(new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Background = ThemeBrush("AccentFillColorDefaultBrush"),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(5, 1, 5, 1),
                    Child = new TextBlock
                    {
                        FontSize = 10,
                        Text = "✓",
                        Foreground = ThemeBrush("TextOnAccentFillColorPrimaryBrush"),
                    },
                });
            }

            items.Items.Add(new Border
            {
                Width = 84,
                Height = 100,
                Padding = new Thickness(6, 5, 6, 6),
                CornerRadius = new CornerRadius(8),
                Background = ThemeBrush("ControlFillColorSecondaryBrush"),
                BorderBrush = available ? ThemeBrush("AccentFillColorDefaultBrush")
                                        : ThemeBrush("ControlStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(available ? 2 : 1),
                Child = cell,
            });
        }
        return items;
    }

    private UIElement BuildLinks(JsonElement links)
    {
        var stack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (JsonElement link in links.EnumerateArray())
        {
            if (link.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            bool hasAction = TryGetString(link, "action", out string actionId)
                && actionId.Length > 0;
            Uri? target = null;
            if (!hasAction)
            {
                if (!TryGetString(link, "url", out string url)
                    || !Uri.TryCreate(url, UriKind.Absolute, out target))
                {
                    continue;
                }
            }
            TryGetString(link, "label", out string label);
            var button = new Button
            {
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Children =
                    {
                        new FontIcon { FontSize = 14, Glyph = "\uE8A7" },
                        new TextBlock
                        {
                            Text = label.Length > 0 ? label : (target?.ToString() ?? actionId),
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                    },
                },
            };
            string capturedAction = actionId;
            string capturedLabel = label.Length > 0 ? label : (target?.ToString() ?? actionId);
            Uri? capturedTarget = target;
            button.Click += (_, _) =>
            {
                if (hasAction)
                {
                    _ = RunActionAsync(capturedAction, capturedLabel);
                }
                else if (capturedTarget is not null)
                {
                    _ = Launcher.LaunchUriAsync(capturedTarget);
                }
            };
            stack.Children.Add(button);
        }
        return stack;
    }

    private static Border BuildCardBorder(UIElement child) => new()
    {
        Padding = new Thickness(12, 10, 12, 10),
        CornerRadius = new CornerRadius(8),
        Background = ThemeBrush("CardBackgroundFillColorDefaultBrush"),
        BorderBrush = ThemeBrush("CardStrokeColorDefaultBrush"),
        BorderThickness = new Thickness(1),
        Child = child,
    };

    private static ItemsPanelTemplate BuildWrapPanel(double width, double height)
        => (ItemsPanelTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
            "<ItemsPanelTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>"
            + $"<ItemsWrapGrid Orientation='Horizontal' ItemWidth='{width}' ItemHeight='{height}'/>"
            + "</ItemsPanelTemplate>");

    private static Brush ThemeBrush(string key)
        => (Brush)Application.Current.Resources[key];

    private Brush ToneBrush(string tone) => tone switch
    {
        "good" => ThemeBrush("AccentFillColorDefaultBrush"),
        "full" => ThemeBrush("SystemFillColorSuccessBrush"),
        "bad" => ThemeBrush("SystemFillColorCriticalBrush"),
        "muted" => ThemeBrush("TextFillColorTertiaryBrush"),
        _ => ThemeBrush("TextFillColorPrimaryBrush"),
    };

    private void SetImageSource(Image img, string path)
    {
        if (path.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            img.Source = new BitmapImage(new Uri(path));
            return;
        }
        if (Pack?.ResolveAssetPath(path) is string file)
        {
            img.Source = path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)
                ? new SvgImageSource(new Uri(file))
                : new BitmapImage(new Uri(file));
        }
    }

    private static Brush HexBrush(string hex)
    {
        byte r = 0, g = 0, b = 0;
        if (hex.Length >= 7 && hex[0] == '#')
        {
            r = Convert.ToByte(hex[1..3], 16);
            g = Convert.ToByte(hex[3..5], 16);
            b = Convert.ToByte(hex[5..7], 16);
        }
        return new SolidColorBrush(Color.FromArgb(255, r, g, b));
    }

    private static bool TryGetString(JsonElement obj, string name, out string value)
    {
        value = "";
        return obj.ValueKind == JsonValueKind.Object
            && obj.TryGetProperty(name, out JsonElement el)
            && el.ValueKind == JsonValueKind.String
            && (value = el.GetString() ?? "").Length >= 0;
    }

    private static bool TryGetInt(JsonElement obj, string name, out int value)
    {
        value = 0;
        return obj.ValueKind == JsonValueKind.Object
            && obj.TryGetProperty(name, out JsonElement el)
            && el.ValueKind == JsonValueKind.Number
            && el.TryGetInt32(out value);
    }
}
