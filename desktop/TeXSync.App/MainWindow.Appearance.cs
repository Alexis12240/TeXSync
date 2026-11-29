using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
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

    private static readonly string[] monospaceFamilies =
        ["Cascadia Mono", "Cascadia Code", "Consolas", "Courier New", "JetBrains Mono", "Fira Code", "Source Code Pro", "IBM Plex Mono"];
    private readonly SolidColorBrush paperBackground = new(Colors.White);
    private readonly SolidColorBrush paperBorder = Brush(226, 229, 236);
    private int themeIndex;
    private string writingFont = "Georgia";
    private string codeFont = "Cascadia Mono";
    private double writingSize = 16;
    private double codeSize = 12.5;
    private bool keepWhitePaper = true;
    private bool darkTheme;

    private async void OnAppearance(object sender, RoutedEventArgs args)
    {
        await RunFileOperation(async () =>
        {
            var categories = new ListView
            {
                ItemsSource = new[] { "Apariencia", "Tipografías", "Editor" },
                SelectionMode = ListViewSelectionMode.Single, SelectedIndex = 0, Padding = new Thickness(6),
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(categories, "Categorías de configuración");
            var theme = SettingsChoice("Tema de TeXSync", palettes.Select(item => item.Name).ToArray(), themeIndex);
            var whitePaper = new ToggleSwitch
            {
                Header = "Hoja blanca en modo oscuro", IsOn = keepWhitePaper,
                OnContent = "Activada", OffContent = "Desactivada",
            };
            var codePreview = Label(@"\section{Modelo}", 14, ink);
            codePreview.FontFamily = new FontFamily(codeFont);
            var paperPreview = Label("Introducción", 18, paperInk, bold: true, serif: true);
            var previewPage = Frame(paperPreview, paperBackground, new Thickness(13));
            var previewBody = new StackPanel { Spacing = 12 };
            previewBody.Children.Add(codePreview);
            previewBody.Children.Add(previewPage);
            var themePreview = Frame(previewBody, surface, new Thickness(13));

            void UpdatePreview()
            {
                var sample = palettes[Math.Max(0, theme.SelectedIndex)];
                var page = sample.Dark && whitePaper.IsOn ? palettes[0] : sample;
                whitePaper.IsEnabled = sample.Dark;
                themePreview.Background = new SolidColorBrush(Tone(sample.Surface));
                themePreview.BorderBrush = new SolidColorBrush(Tone(sample.Border));
                codePreview.Foreground = new SolidColorBrush(Tone(sample.Accent));
                previewPage.Background = new SolidColorBrush(Tone(page.Paper));
                previewPage.BorderBrush = new SolidColorBrush(Tone(page.PaperBorder));
                paperPreview.Foreground = new SolidColorBrush(Tone(page.PaperInk));
            }

            theme.SelectionChanged += (_, _) => UpdatePreview();
            whitePaper.Toggled += (_, _) => UpdatePreview();
            UpdatePreview();

            var installed = CanvasTextFormat.GetSystemFontFamilies();
            var writingNames = installed.Append(writingFont).Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
            var codeNames = monospaceFamilies.Where(name => installed.Contains(name, StringComparer.OrdinalIgnoreCase))
                .Append(codeFont).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var writing = SettingsChoice("Fuente del editor visual", writingNames, Array.IndexOf(writingNames, writingFont));
            var code = SettingsChoice("Fuente del código", codeNames, Array.IndexOf(codeNames, codeFont));
            var readingSize = FontSizeChoice("Tamaño de lectura", writingSize, 12, 32);
            var sourceSize = FontSizeChoice("Tamaño de código", codeSize, 10, 26);
            var proseExample = Label("El modelo describe el movimiento del sistema.", writingSize, ink);
            var sourceExample = Label(@"\frac{a+b}{2}", codeSize, accent);
            void UpdateFonts()
            {
                proseExample.FontFamily = new FontFamily((string?)writing.SelectedItem ?? writingFont);
                sourceExample.FontFamily = new FontFamily((string?)code.SelectedItem ?? codeFont);
                var readingValue = double.IsFinite(readingSize.Value) ? readingSize.Value : writingSize;
                var sourceValue = double.IsFinite(sourceSize.Value) ? sourceSize.Value : codeSize;
                proseExample.FontSize = Math.Clamp(readingValue, 12, 32);
                sourceExample.FontSize = Math.Clamp(sourceValue, 10, 26);
            }
            writing.SelectionChanged += (_, _) => UpdateFonts();
            code.SelectionChanged += (_, _) => UpdateFonts();
            readingSize.ValueChanged += (_, _) => UpdateFonts();
            sourceSize.ValueChanged += (_, _) => UpdateFonts();
            UpdateFonts();

            var language = SettingsChoice("Idioma de corrección", ["Español", "Inglés"], reviewLanguage);
            var review = new ToggleSwitch
            {
                Header = "Revisión automática de LaTeX", IsOn = reviewEnabled,
                OnContent = "Activada", OffContent = "Desactivada",
            };
            language.IsEnabled = review.IsOn;
            review.Toggled += (_, _) => language.IsEnabled = review.IsOn;
            var appearance = SettingsSection("Apariencia", theme, themePreview, whitePaper);
            var typography = SettingsSection("Tipografías", writing, readingSize, proseExample, Rule(), code, sourceSize, sourceExample);
            var editor = SettingsSection("Editor", review, language);
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TEXSYNC_TEXTIDOTE_JAR")))
            {
                editor.Children.Add(Label("El idioma se usa cuando TeXtidote está disponible.", 11, muted));
            }

            var menu = new Grid { Width = Math.Clamp(Root.ActualWidth - 100, 390, 620), MinHeight = 260 };
            menu.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
            menu.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            menu.Children.Add(new Border
            {
                Child = categories, Background = chrome, BorderBrush = hairline,
                BorderThickness = new Thickness(0, 0, 1, 0),
            });
            var settingsBody = new ScrollViewer { Content = appearance, Padding = new Thickness(18, 4, 4, 4), MaxHeight = 424 };
            Grid.SetColumn(settingsBody, 1);
            menu.Children.Add(settingsBody);
            categories.SelectionChanged += (_, _) => settingsBody.Content = categories.SelectedIndex switch
            {
                1 => typography, 2 => editor, _ => appearance,
            };

            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme, Title = "Configuración", Content = menu,
                PrimaryButtonText = "Aplicar", CloseButtonText = "Cancelar", DefaultButton = ContentDialogButton.Primary,
            };
            dialog.Resources["ContentDialogMaxWidth"] = 680d;
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && !closed)
            {
                themeIndex = Math.Max(0, theme.SelectedIndex);
                keepWhitePaper = whitePaper.IsOn;
                writingFont = (string?)writing.SelectedItem ?? writingFont;
                codeFont = (string?)code.SelectedItem ?? codeFont;
                writingSize = proseExample.FontSize;
                codeSize = sourceExample.FontSize;
                reviewEnabled = review.IsOn;
                reviewLanguage = language.SelectedIndex;
                ApplyWindowTheme();
            }
        });
    }

    private StackPanel SettingsSection(string title, params UIElement[] controls)
    {
        var section = new StackPanel { Spacing = 10 };
        section.Children.Add(Label(title, 19, ink, bold: true));
        foreach (var control in controls)
        {
            section.Children.Add(control);
        }
        return section;
    }

    private static ComboBox SettingsChoice(string header, string[] values, int selected) => new()
    {
        Header = header, ItemsSource = values, SelectedIndex = selected, HorizontalAlignment = HorizontalAlignment.Stretch,
    };

    private static NumberBox FontSizeChoice(string header, double value, double minimum, double maximum) => new()
    {
        Header = header, Value = value, Minimum = minimum, Maximum = maximum, SmallChange = 0.5,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
    };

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
        SetBrush("WorkspaceAccent", accent, theme.Accent);
        SetBrush("WorkspaceSelected", selectedSurface, theme.Selected);
        Root.RequestedTheme = theme.Dark ? ElementTheme.Dark : ElementTheme.Light;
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
            pane.Code.FontFamily = pane.LineNumbers.FontFamily = new FontFamily(codeFont);
            pane.EditorView.RequestedTheme = page.Dark ? ElementTheme.Dark : ElementTheme.Light;
            pane.EditorView.Background = paperBackground;
            pane.EditorView.BorderBrush = paperBorder;
            pane.Editor.Foreground = paperInk;
            pane.Editor.FontFamily = new FontFamily(writingFont);
            pane.LastColoredSource = null;
        }
        RefreshWorkspace();

        void SetBrush(string key, SolidColorBrush brush, uint color)
        {
            brush.Color = ((SolidColorBrush)dictionary[key]).Color = Tone(color);
        }
    }
}
