using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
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

    private static readonly (string Name, uint Sample, uint Light, uint Dark)[] accents =
    [
        ("Azul editorial", 0x2563EB, 0x1E40AF, 0xB9C7FB),
        ("Verde petróleo", 0x0D9488, 0x0F766E, 0x85DFD1),
        ("Ámbar cálido", 0xD97706, 0x92400E, 0xF2CB9B),
        ("Lavanda", 0x7C3AED, 0x6D28D9, 0xD8C3FF),
        ("Carmín suave", 0xE11D48, 0xBE123C, 0xFFB3C4),
    ];
    private int? accentIndex;
    private Grid? settingsOverlay;

    private void OnAppearance(object sender, RoutedEventArgs args)
    {
        finishPreviewEdit?.Invoke(true);
        if (settingsOverlay is not null || fileOperation)
        {
            return;
        }

        var previousFocus = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(Root.XamlRoot) as Control;
        var shade = new Grid { Background = new SolidColorBrush(ColorHelper.FromArgb(128, 0, 0, 0)) };
        var panel = new Grid { ColumnSpacing = 0, TabFocusNavigation = KeyboardNavigationMode.Cycle };
        var frame = Frame(panel, surface, new Thickness(0));
        frame.CornerRadius = new CornerRadius(12);
        frame.HorizontalAlignment = HorizontalAlignment.Center;
        frame.VerticalAlignment = VerticalAlignment.Center;
        shade.Children.Add(frame);

        var rail = new Grid { Background = chrome, Padding = new Thickness(12), RowSpacing = 8 };
        rail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(208) });
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        panel.Children.Add(rail);
        var categories = new StackPanel { Spacing = 5, Padding = new Thickness(2, 3, 2, 0) };
        categories.Children.Add(Label("CONFIGURACIÓN", 11, muted, bold: true));
        rail.Children.Add(categories);
        var platform = new StackPanel { Spacing = 8 };
        platform.Children.Add(Rule());
        platform.Children.Add(Label("TeXSync para Windows", 11, muted));
        Grid.SetRow(platform, 1);
        rail.Children.Add(platform);

        var right = new Grid();
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(right, 1);
        panel.Children.Add(right);

        var title = Label("", 15, ink, bold: true);
        title.VerticalAlignment = VerticalAlignment.Center;
        var close = new Button
        {
            Content = new FontIcon { Glyph = "\uE711", FontSize = 13 }, Padding = new Thickness(8),
            HorizontalAlignment = HorizontalAlignment.Right, Background = transparent, BorderThickness = new Thickness(0),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(close, "Cerrar configuración");
        ToolTipService.SetToolTip(close, "Cerrar configuración (Esc)");
        var header = new Grid { Padding = new Thickness(20, 4, 12, 4), MinHeight = 48 };
        header.Children.Add(title);
        header.Children.Add(close);
        right.Children.Add(new Border
        {
            Child = header, BorderBrush = hairline, BorderThickness = new Thickness(1, 0, 0, 1),
        });
        var body = new ScrollViewer
        {
            Padding = new Thickness(20), VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var bodyFrame = new Border { Child = body, BorderBrush = hairline, BorderThickness = new Thickness(1, 0, 0, 0) };
        Grid.SetRow(bodyFrame, 1);
        right.Children.Add(bodyFrame);

        string[] titles = ["Apariencia y temas", "Tipografía y fuentes", "Editor y vistas",
            "Exportación y citas", "Colaboración y offline"];
        string[] glyphs = ["\uE790", "\uE8D2", "\uE9E9", "\uE896", "\uE716"];
        var pages = new UIElement?[titles.Length];
        var tabs = new Button[titles.Length];
        var navIcons = new FontIcon[titles.Length];
        var activeTab = 0;
        SizeChangedEventHandler resize = (_, _) => SizePanel();
        void ShowPage(int index)
        {
            activeTab = index;
            title.Text = titles[index];
            body.Content = pages[index] ??= index switch
            {
                0 => BuildAppearanceSettings(),
                1 => BuildFontSettings(),
                2 => BuildEditorSettings(),
                3 => BuildExportSettings(Close),
                _ => BuildCollaborationSettings(),
            };
            body.ChangeView(0, 0, null, disableAnimation: true);
            for (var i = 0; i < tabs.Length; i++)
            {
                tabs[i].Background = i == index ? selectedSurface : transparent;
                tabs[i].Foreground = navIcons[i].Foreground = i == index ? accent : muted;
            }
        }

        for (var i = 0; i < tabs.Length; i++)
        {
            var index = i;
            var icon = new FontIcon { Glyph = glyphs[i], FontSize = 15, Width = 17 };
            navIcons[i] = icon;
            var item = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9 };
            item.Children.Add(icon);
            item.Children.Add(new TextBlock { Text = titles[i], VerticalAlignment = VerticalAlignment.Center });
            var tab = QuietAction(titles[i]);
            tab.Content = item;
            tab.Padding = new Thickness(8, 8, 4, 8);
            tab.HorizontalContentAlignment = HorizontalAlignment.Left;
            tab.Click += (_, _) => ShowPage(index);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tab, titles[i]);
            categories.Children.Add(tabs[i] = tab);
        }

        void SizePanel()
        {
            frame.Width = Math.Min(790, Math.Max(0, Root.ActualWidth - 28));
            frame.Height = Math.Min(550, Math.Max(0, Root.ActualHeight - 28));
            panel.ColumnDefinitions[0].Width = new GridLength(frame.Width >= 650 ? 208 : 172);
        }
        void Close()
        {
            Root.SizeChanged -= resize;
            Root.Children.Remove(shade);
            settingsOverlay = null;
            WorkspaceContent.IsEnabled = launcher is null;
            if (launcher is not null) launcher.IsHitTestVisible = true;
            if (previousFocus?.Focus(FocusState.Programmatic) != true)
            {
                SettingsButton.Focus(FocusState.Programmatic);
            }
        }

        close.Click += (_, _) => Close();
        shade.PointerPressed += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, shade))
            {
                e.Handled = true;
                Close();
            }
        };
        shade.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Escape)
            {
                e.Handled = true;
                Close();
            }
        };
        settingsOverlay = shade;
        SizePanel();
        Root.SizeChanged += resize;
        Root.Children.Add(shade);
        WorkspaceContent.IsEnabled = false;
        if (launcher is not null) launcher.IsHitTestVisible = false;
        ShowPage(activeTab);
        tabs[activeTab].Focus(FocusState.Programmatic);
    }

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
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(whitePaper, "Hoja blanca en modo oscuro");
        whitePaper.Toggled += (_, _) =>
        {
            keepWhitePaper = whitePaper.IsOn;
            ApplyWindowTheme();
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
                    themeIndex = index;
                    whitePaper.IsEnabled = palette.Dark;
                    ApplyWindowTheme();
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
                accentIndex = accentIndex == index ? null : index;
                ApplyWindowTheme();
                UpdateSelection();
            };
            accentChoices[i] = button;
            chips.Children.Add(button);
        }
        section.Children.Add(chips);
        section.Children.Add(Rule());
        var whiteText = new StackPanel { Spacing = 3 };
        whiteText.Children.Add(Label("Hoja blanca en modo oscuro", 13, ink, bold: true));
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

    private readonly Dictionary<string, string> fontReferences = new(StringComparer.OrdinalIgnoreCase);

    private string FontReference(string family) => fontReferences.GetValueOrDefault(family, family);

    private StackPanel BuildFontSettings()
    {
        var installed = CanvasTextFormat.GetSystemFontFamilies();
        var writingNames = installed.Append(writingFont).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        var codeNames = monospaceFamilies.Where(name => installed.Contains(name, StringComparer.OrdinalIgnoreCase))
            .Append(codeFont).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var settings = new StackPanel { Spacing = 12 };
        var fontCards = new Grid { ColumnSpacing = 10 };
        fontCards.ColumnDefinitions.Add(new ColumnDefinition());
        fontCards.ColumnDefinitions.Add(new ColumnDefinition());
        settings.Children.Add(fontCards);
        var codeChoice = AddFont("Fuente del código LaTeX", codeNames, codeFont, codeSize, 10, 26, @"\frac{a+b}{2}", true);
        var documentFont = AddFont("Fuente del editor visual", writingNames, writingFont, writingSize, 12, 32,
            "El modelo describe el movimiento del sistema.", false);
        var search = new AutoSuggestBox { PlaceholderText = "Buscar fuentes de Windows", QueryIcon = new SymbolIcon(Symbol.Find) };
        search.TextChanged += (_, args) =>
        {
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
            {
                search.ItemsSource = search.Text.Length == 0 ? Array.Empty<string>() :
                    writingNames.Where(name => name.Contains(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase))
                        .Take(12).ToArray();
            }
        };
        search.QuerySubmitted += (_, args) =>
        {
            var choice = args.ChosenSuggestion as string ?? args.QueryText.Trim();
            var index = Array.FindIndex(writingNames, name => name.Equals(choice, StringComparison.CurrentCultureIgnoreCase));
            if (index >= 0)
            {
                documentFont.SelectedIndex = index;
                search.Text = writingNames[index];
            }
        };
        settings.Children.Add(Rule());
        settings.Children.Add(Label("Fuentes instaladas en Windows", 13, ink, bold: true));
        settings.Children.Add(search);
        settings.Children.Add(Rule());
        settings.Children.Add(Label("Fuentes abiertas para descargar", 13, ink, bold: true));
        AddCatalogFont("IBM Plex Mono", "IBMPlexMono-Regular.ttf", "Código", source: true);
        AddCatalogFont("IBM Plex Serif", "IBMPlexSerif-Regular.ttf", "Lectura", source: false);
        AddCatalogFont("Fira Code", "FiraCode.ttf", "Código", source: true);
        AddCatalogFont("Inconsolata", "Inconsolata.ttf", "Código", source: true);
        AddCatalogFont("Libre Baskerville", "LibreBaskerville.ttf", "Lectura", source: false);
        return settings;

        void AddCatalogFont(string family, string file, string destination, bool source)
        {
            var button = new Button { Content = "Descargar y usar" };
            var status = Label(destination + " · SIL Open Font License", 12, muted);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(status, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
            var progress = new ProgressRing { Width = 18, Height = 18, Visibility = Visibility.Collapsed };
            var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            controls.Children.Add(progress);
            controls.Children.Add(button);
            button.Click += (_, _) => _ = RunWindowAction(async () =>
            {
                try
                {
                    button.IsEnabled = false;
                    button.Content = "Descargando…";
                    status.Text = "Descargando y verificando la licencia…";
                    progress.Visibility = Visibility.Visible;
                    progress.IsActive = true;
                    await Task.Run(() =>
                    {
                        using var downloader = new TeXSync.Interop.DocumentSession();
                        downloader.DownloadFont(family);
                    });
                    if (closed)
                    {
                        return;
                    }
                    status.Text = "Aplicando la fuente…";
                    fontReferences[family] = $"ms-appx:///Assets/Fonts/{file}#{family}";
                    if (source)
                    {
                        codeFont = family;
                    }
                    else
                    {
                        writingFont = family;
                    }
                    var selector = source ? codeChoice : documentFont;
                    if (selector.ItemsSource is string[] names && !names.Contains(family))
                    {
                        selector.ItemsSource = names.Append(family).ToArray();
                    }
                    selector.SelectedItem = family;
                    ApplyWindowTheme();
                    status.Text = $"Lista para usar · {destination} · Disponible sin conexión";
                    button.Content = "En uso";
                }
                catch (Exception error) when (error is InvalidOperationException or ArgumentException or
                    NotSupportedException or System.Runtime.InteropServices.COMException)
                {
                    if (!closed)
                    {
                        fontReferences.Remove(family);
                        status.Text = error.Message;
                        button.Content = "Reintentar";
                    }
                }
                finally
                {
                    if (!closed)
                    {
                        progress.IsActive = false;
                        progress.Visibility = Visibility.Collapsed;
                        button.IsEnabled = true;
                    }
                }
            });
            var row = SettingsRow(family, "", controls);
            var label = (StackPanel)row.Children[0];
            label.Children.RemoveAt(1);
            label.Children.Add(status);
            settings.Children.Add(Frame(row, chrome, new Thickness(9, 0, 9, 0)));
        }

        ComboBox AddFont(string title, string[] names, string current, double value, double min, double max, string sample, bool source)
        {
            var font = SettingsChoice(title, names, Array.IndexOf(names, current));
            var size = FontSizeChoice("Tamaño", value, min, max);
            var example = Label(sample, value, source ? accent : ink);
            example.FontFamily = new FontFamily(FontReference(current));
            void Apply()
            {
                var name = (string?)font.SelectedItem ?? current;
                var points = double.IsFinite(size.Value) ? Math.Clamp(size.Value, min, max) : value;
                example.FontFamily = new FontFamily(FontReference(name));
                example.FontSize = points;
                if (source)
                {
                    codeFont = name;
                    codeSize = points;
                }
                else
                {
                    writingFont = name;
                    writingSize = points;
                }
                ApplyWindowTheme();
            }

            font.SelectionChanged += (_, _) => Apply();
            size.ValueChanged += (_, _) => Apply();
            var card = new StackPanel { Spacing = 8 };
            card.Children.Add(font);
            card.Children.Add(size);
            card.Children.Add(Frame(example, surface, new Thickness(9)));
            var frame = Frame(card, chrome, new Thickness(12));
            Grid.SetColumn(frame, source ? 0 : 1);
            fontCards.Children.Add(frame);
            return font;
        }
    }

    private static readonly (DocumentView Left, DocumentView Right)[] defaultViewPairs =
        [(DocumentView.Visual, DocumentView.Pdf), (DocumentView.Latex, DocumentView.Word),
         (DocumentView.Latex, DocumentView.Pdf), (DocumentView.Visual, DocumentView.PowerPoint)];
    private int defaultViewPair;

    private void SetDefaultViews() => SetViews(defaultViewPairs[defaultViewPair].Left, defaultViewPairs[defaultViewPair].Right);

    private StackPanel BuildEditorSettings()
    {
        var views = SettingsChoice("", ["Editor visual ↔ PDF", "Código LaTeX ↔ Word", "Código LaTeX ↔ PDF",
            "Editor visual ↔ PowerPoint"], defaultViewPair);
        views.SelectionChanged += (_, _) => defaultViewPair = Math.Max(0, views.SelectedIndex);
        var save = SettingsToggle(autoSaveEnabled);
        save.Toggled += (_, _) =>
        {
            autoSaveEnabled = save.IsOn;
            ScheduleAutoSave();
        };
        var edit = SettingsToggle(directPreviewEditing);
        edit.Toggled += (_, _) =>
        {
            directPreviewEditing = edit.IsOn;
            UpdateActions();
        };
        var ruler = SettingsToggle(showWordRuler);
        ruler.Toggled += (_, _) => SetWordRuler(ruler.IsOn);
        var language = SettingsChoice("", ["Español", "Inglés"], reviewLanguage);
        var review = SettingsToggle(reviewEnabled);
        language.IsEnabled = reviewEnabled;
        review.Toggled += (_, _) =>
        {
            language.IsEnabled = reviewEnabled = review.IsOn;
            ScheduleLatexReview();
        };
        language.SelectionChanged += (_, _) =>
        {
            reviewLanguage = language.SelectedIndex;
            ScheduleLatexReview();
        };
        return SettingsRows(
            SettingsRow("Vista predeterminada al abrir", "Elige los paneles de un proyecto nuevo.", views),
            SettingsRow("Guardado automático local", "Guarda los cambios después del primer guardado del proyecto.", save),
            SettingsRow("Edición directa sobre la vista previa", "Haz clic en la página o en la diapositiva para escribir.", edit),
            SettingsRow("Regla de Word", "Muestra la medida de la zona de escritura en centímetros.", ruler),
            SettingsRow("Revisión automática de LaTeX", "Muestra avisos en el editor mientras escribes.", review),
            SettingsRow("Idioma de corrección", "Se aplica cuando TeXtidote está disponible.", language));
    }

    private StackPanel BuildExportSettings(Action closeSettings)
    {
        var citations = new Button { Content = "Abrir citas", MinWidth = 108, HorizontalAlignment = HorizontalAlignment.Right };
        citations.Click += (_, _) =>
        {
            closeSettings();
            navigationOpen = true;
            UpdateSidebars();
            SetNavigationTab(1);
        };
        var format = SettingsChoice("", ["Documento Word", "Presentación PowerPoint", "Documento PDF", "Proyecto LaTeX"], 2);
        var export = new Button { Content = "Exportar…", MinWidth = 108, VerticalAlignment = VerticalAlignment.Center };
        format.VerticalAlignment = VerticalAlignment.Center;
        string[] extensions = [".docx", ".pptx", ".pdf", ".zip"];
        void UpdateExport()
        {
            export.Tag = format.SelectedIndex >= 0 ? extensions[format.SelectedIndex] : null;
            export.IsEnabled = !showExample && export.Tag is string extension && CanExportFormat(extension);
        }
        format.SelectionChanged += (_, _) => UpdateExport();
        UpdateExport();
        export.Click += (_, _) =>
        {
            closeSettings();
            OnExportOffice(export, new RoutedEventArgs());
        };
        var formats = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(format, "Formato de exportación");
        formats.Children.Add(format);
        formats.Children.Add(export);
        return SettingsRows(
            SettingsRow("Exportación del documento", "Elige el formato de salida.", formats),
            SettingsRow("Citas y bibliografía", "Abre las referencias del proyecto.", citations),
            SettingsRow("Incrustar fuentes al exportar", "El PDF incrusta la fuente que utiliza el motor de maquetación."));
    }

    private StackPanel BuildCollaborationSettings()
    {
        var pointers = SettingsToggle(pointersVisible);
        pointers.Toggled += (_, _) =>
        {
            pointersVisible = pointers.IsOn;
            UpdatePointers();
        };
        return SettingsRows(
            SettingsRow("Punteros en vivo", "Muestra los punteros en el proyecto de ejemplo.", pointers),
            SettingsRow("Trabajo sin conexión", "Los proyectos se guardan en tu equipo. La sincronización entre equipos está pendiente."));
    }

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
            pane.Code.FontFamily = pane.LineNumbers.FontFamily = new FontFamily(FontReference(codeFont));
            pane.EditorView.RequestedTheme = page.Dark ? ElementTheme.Dark : ElementTheme.Light;
            pane.EditorView.Background = paperBackground;
            pane.EditorView.BorderBrush = paperBorder;
            pane.Editor.Foreground = paperInk;
            pane.Editor.FontFamily = new FontFamily(FontReference(writingFont));
            pane.LastColoredSource = null;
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
