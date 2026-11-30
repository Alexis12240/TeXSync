using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TeXSync.Core.Models;
using Color = Windows.UI.Color;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private sealed record Palette(string Name, bool Dark, uint Chrome, uint Surface, uint Selected,
        uint Border, uint Ink, uint Muted, uint Accent, uint Paper, uint PaperInk, uint PaperMuted, uint PaperBorder);

    private static readonly Palette[] palettes =
    [
        new("Claro", false, 0xF6F7F9, 0xFFFFFF, 0xEEF0F4, 0xE2E5EC, 0x18181B, 0x52525B, 0x1E40AF,
            0xFFFFFF, 0x18181B, 0x3F3F46, 0xE2E5EC),
        new("Sepia", false, 0xF3EFE6, 0xFBF8F1, 0xEAE3D5, 0xDFD7C8, 0x2B2620, 0x5F574D, 0x524228,
            0xFCF9F2, 0x26211B, 0x4E473E, 0xDFD7C8),
        new("Carbón cálido", true, 0x19191B, 0x202023, 0x2A2A2E, 0x313136, 0xE4E4E7, 0xA1A1AA, 0xB9C7FB,
            0x232327, 0xE4E4E7, 0xC4C4CC, 0x34343A),
        new("Pizarra mate", true, 0x1F2329, 0x262B33, 0x313742, 0x383F4B, 0xD8DEE9, 0x9AA5B8, 0xB9CDFF,
            0x2A303A, 0xDCE2EC, 0xB8C2D1, 0x3B4352),
        new("Noche cálida", true, 0x1B1918, 0x23201E, 0x2E2A27, 0x3A3531, 0xE7E2DC, 0xA89F96, 0xF2CB9B,
            0x262320, 0xEAE4DD, 0xC7BEB5, 0x3D3733),
    ];

    private readonly SolidColorBrush paperBackground = new(Colors.White);
    private readonly SolidColorBrush paperBorder = Brush(226, 229, 236);
    private int themeIndex;
    private string writingFont = "Georgia";
    private string codeFont = "Cascadia Mono";
    private double writingSize = 16;
    private double codeSize = 12.5;
    private bool keepWhitePaper = true;
    private bool darkTheme;

    private static readonly (string Name, uint Sample, uint Light, uint Dark)[] accents =
    [
        ("Azul editorial", 0x2563EB, 0x1E40AF, 0xB9C7FB),
        ("Verde petróleo", 0x0D9488, 0x0F766E, 0x85DFD1),
        ("Ámbar cálido", 0xD97706, 0x92400E, 0xF2CB9B),
        ("Lavanda", 0x7C3AED, 0x6D28D9, 0xD8C3FF),
        ("Carmín suave", 0xE11D48, 0xBE123C, 0xFFB3C4),
    ];
    private int? accentIndex;
    private void OnAppearance(object sender, RoutedEventArgs args) => OpenSettings();

    private StackPanel BuildAppearanceSettings()
    {
        var section = new StackPanel { Spacing = 14 };
        var choices = new Button[palettes.Length];
        var accentChoices = new Button[accents.Length];

        void UpdateSelection()
        {
            for (var i = 0; i < choices.Length; i++)
            {
                choices[i].BorderBrush = i == themeIndex ? accent : hairline;
                choices[i].Background = i == themeIndex ? selectedSurface : chrome;
            }
            for (var i = 0; i < accentChoices.Length; i++)
            {
                accentChoices[i].BorderBrush = i == accentIndex ? accent : hairline;
                accentChoices[i].Background = i == accentIndex ? selectedSurface : chrome;
            }
        }

        var whitePaper = new ToggleSwitch
        {
            IsOn = keepWhitePaper, IsEnabled = palettes[themeIndex].Dark,
            OnContent = "", OffContent = "", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(whitePaper, "Mantener papel blanco en temas oscuros");
        whitePaper.Toggled += (_, _) =>
        {
            ChangeSettings(settings with { KeepWhitePaperInDarkThemes = whitePaper.IsOn });
        };

        string[] descriptions = ["Limpio y neutro", "Cálido para lectura", "Gris neutro", "Contraste suave", "Tono cálido"];
        void AddThemeGroup(string title, int first, int count)
        {
            section.Children.Add(Label(title, 13, ink, bold: true));
            var row = new Grid { ColumnSpacing = 9 };
            for (var column = 0; column < count; column++)
            {
                var index = first + column;
                var palette = palettes[index];
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var sample = new Grid
                {
                    Height = 38, Background = new SolidColorBrush(Tone(palette.Chrome)),
                    Padding = new Thickness(5), ColumnSpacing = 5, CornerRadius = new CornerRadius(4),
                };
                sample.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                sample.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
                sample.Children.Add(new Border { Background = new SolidColorBrush(Tone(palette.Surface)), CornerRadius = new CornerRadius(2) });
                var paper = new Border { Background = new SolidColorBrush(Tone(palette.Dark ? palette.Selected : palette.Paper)),
                    CornerRadius = new CornerRadius(2), BorderBrush = new SolidColorBrush(Tone(palette.Border)), BorderThickness = new Thickness(1) };
                Grid.SetColumn(paper, 1);
                sample.Children.Add(paper);

                var caption = new StackPanel { Spacing = 2 };
                caption.Children.Add(Label(palette.Name, 12.5, ink, bold: true));
                caption.Children.Add(Label(descriptions[index], 11, muted));
                var card = new StackPanel { Spacing = 7 };
                card.Children.Add(sample);
                card.Children.Add(caption);
                var button = new Button
                {
                    Content = card, Padding = new Thickness(9), HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                    CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, palette.Name);
                button.Click += (_, _) =>
                {
                    ChangeSettings(settings with { Theme = (AppTheme)index });
                    whitePaper.IsEnabled = palettes[themeIndex].Dark;
                    UpdateSelection();
                };
                choices[index] = button;
                Grid.SetColumn(button, column);
                row.Children.Add(button);
            }
            section.Children.Add(row);
        }

        AddThemeGroup("Temas claros y de lectura", 0, 2);
        AddThemeGroup("Temas oscuros", 2, 3);

        section.Children.Add(Rule());
        section.Children.Add(Label("Color de acento", 13, ink, bold: true));
        var chips = new Microsoft.UI.Xaml.Controls.VariableSizedWrapGrid
        {
            Orientation = Orientation.Horizontal, MaximumRowsOrColumns = 5, HorizontalAlignment = HorizontalAlignment.Left,
        };
        for (var i = 0; i < accents.Length; i++)
        {
            var index = i;
            var swatch = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            swatch.Children.Add(new Border
            {
                Width = 11, Height = 11, CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Tone(accents[i].Sample)),
            });
            swatch.Children.Add(Label(accents[i].Name, 12, ink));
            var button = new Button { Content = swatch, Padding = new Thickness(7, 4, 7, 4), Margin = new Thickness(0, 0, 6, 5) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, accents[i].Name);
            button.Click += (_, _) =>
            {
                ChangeSettings(settings with { AccentIndex = accentIndex == index ? null : index });
                UpdateSelection();
            };
            accentChoices[i] = button;
            chips.Children.Add(button);
        }
        section.Children.Add(chips);
        section.Children.Add(Rule());
        var whiteText = new StackPanel { Spacing = 3 };
        whiteText.Children.Add(Label("Mantener papel blanco en temas oscuros", 13, ink, bold: true));
        whiteText.Children.Add(Label("Conserva el papel blanco en el editor y en los visores.", 12, muted));
        var whiteRow = new Grid { ColumnSpacing = 10 };
        whiteRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        whiteRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        whiteRow.Children.Add(whiteText);
        Grid.SetColumn(whitePaper, 1);
        whiteRow.Children.Add(whitePaper);
        section.Children.Add(whiteRow);
        UpdateSelection();
        return section;
    }

    private static readonly (DocumentView Left, DocumentView Right)[] defaultViewPairs =
        [(DocumentView.Visual, DocumentView.Pdf), (DocumentView.Latex, DocumentView.Word),
         (DocumentView.Latex, DocumentView.Pdf), (DocumentView.Visual, DocumentView.PowerPoint)];
    private int defaultViewPair;

    private void SetDefaultViews() => SetViews(defaultViewPairs[defaultViewPair].Left, defaultViewPairs[defaultViewPair].Right);

    private StackPanel SettingsRows(params Grid[] rows)
    {
        var content = new StackPanel { Spacing = 0 };
        foreach (var row in rows)
        {
            if (content.Children.Count > 0)
            {
                content.Children.Add(Rule());
            }
            content.Children.Add(row);
        }
        return content;
    }

    private Grid SettingsRow(string title, string description, FrameworkElement? control = null)
    {
        var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 12, 0, 12) };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        label.Children.Add(Label(title, 13, ink, bold: true));
        label.Children.Add(Label(description, 12, muted));
        row.Children.Add(label);
        if (control is not null)
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(control, title);
            Grid.SetColumn(control, 1);
            row.Children.Add(control);
        }
        return row;
    }

    private static ToggleSwitch SettingsToggle(bool enabled) => new()
    {
        MinWidth = 0, OnContent = "", OffContent = "", IsOn = enabled,
    };

    private static ComboBox SettingsChoice(string header, string[] values, int selected) => new()
    {
        Header = header, ItemsSource = values, SelectedIndex = selected, HorizontalAlignment = HorizontalAlignment.Stretch,
    };

    private static NumberBox FontSizeChoice(string header, double value, double minimum, double maximum) => new()
    {
        Header = header, Value = value, Minimum = minimum, Maximum = maximum, SmallChange = 0.5,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
    };

    private static void ApplyInterfaceFont(DependencyObject parent, FontFamily font)
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var index = 0; index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is DocumentPane)
            {
                continue;
            }
            if (child is Control control)
            {
                control.FontFamily = font;
            }
            else if (child is TextBlock text)
            {
                text.FontFamily = font;
            }
            if (child is Panel or Border or ContentPresenter)
            {
                ApplyInterfaceFont(child, font);
            }
        }
    }

    private static Color Tone(uint rgb) => ColorHelper.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private void ApplyWindowTheme()
    {
        var theme = palettes[themeIndex];
        var page = theme.Dark && keepWhitePaper ? palettes[0] : theme;
        darkTheme = theme.Dark;
        var dictionary = (ResourceDictionary)Application.Current.Resources.ThemeDictionaries[theme.Dark ? "Dark" : "Light"];
        SetBrush("WorkspaceHairline", hairline, theme.Border);
        SetBrush("WorkspaceChrome", chrome, theme.Chrome);
        SetBrush("WorkspaceSurface", surface, theme.Surface);
        SetBrush("WorkspaceInk", ink, theme.Ink);
        SetBrush("WorkspaceMuted", muted, theme.Muted);
        var interfaceAccent = accentIndex is int index ? (theme.Dark ? accents[index].Dark : accents[index].Light) : theme.Accent;
        SetBrush("WorkspaceAccent", accent, interfaceAccent);
        SetBrush("WorkspaceSelected", selectedSurface, theme.Selected);
        Root.RequestedTheme = theme.Dark ? ElementTheme.Dark : ElementTheme.Light;
        var uiFont = new FontFamily(settings.Typography.InterfaceFont);
        foreach (var child in Root.Children.OfType<Control>())
        {
            child.FontFamily = uiFont;
        }
        ApplyInterfaceFont(Root, uiFont);
        settingsWindow?.ApplyTheme(theme.Dark, uiFont, chrome.Color);
        var repaintExternal = paperBackground.Color != Tone(page.Paper) || paperInk.Color != Tone(page.PaperInk);
        paperBackground.Color = Tone(page.Paper);
        paperBorder.Color = Tone(page.PaperBorder);
        paperInk.Color = Tone(page.PaperInk);
        paperMuted.Color = Tone(page.PaperMuted);
        paperAccent.Color = Tone(page.Accent);
        if (Microsoft.UI.Windowing.AppWindowTitleBar.IsCustomizationSupported())
        {
            var titleBar = AppWindow.TitleBar;
            titleBar.BackgroundColor = titleBar.ButtonBackgroundColor = chrome.Color;
            titleBar.ForegroundColor = titleBar.ButtonForegroundColor = ink.Color;
            titleBar.InactiveBackgroundColor = titleBar.ButtonInactiveBackgroundColor = chrome.Color;
            titleBar.InactiveForegroundColor = titleBar.ButtonInactiveForegroundColor = muted.Color;
            titleBar.ButtonHoverBackgroundColor = titleBar.ButtonPressedBackgroundColor = selectedSurface.Color;
            titleBar.ButtonHoverForegroundColor = titleBar.ButtonPressedForegroundColor = ink.Color;
        }
        foreach (var pane in panes)
        {
            pane.Code.FontFamily = new FontFamily(codeFont);
            pane.CodeView.Overlay.Invalidate();
            pane.CompiledPdfView.UpdateAppearance(darkTheme && !keepWhitePaper);
            pane.EditorView.RequestedTheme = page.Dark ? ElementTheme.Dark : ElementTheme.Light;
            pane.EditorView.Background = paperBackground;
            pane.EditorView.BorderBrush = paperBorder;
            pane.Editor.Foreground = paperInk;
            pane.Editor.FontFamily = new FontFamily(writingFont);
            pane.LastColoredSource = null;
            if (repaintExternal && pane.ExternalDocument is not null)
            {
                foreach (var (image, number) in pane.ExternalImages.ToArray())
                {
                    _ = RunWindowAction(() => LoadExternalPageAsync(pane, image, number));
                }
            }
            if (pane.View == DocumentView.Latex)
            {
                pane.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    if (!closed && pane.View == DocumentView.Latex)
                    {
                        pane.LastColoredSource = null;
                        ColorCode(pane, CodeText(pane));
                    }
                });
            }
        }
        RefreshWorkspace();

        void SetBrush(string key, SolidColorBrush brush, uint color)
        {
            brush.Color = ((SolidColorBrush)dictionary[key]).Color = Tone(color);
        }
    }
}
