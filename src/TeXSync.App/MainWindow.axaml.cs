using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Rectangle = Avalonia.Controls.Shapes.Rectangle;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Html;
using TeXSync.Formats.Rtf;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>
/// Ventana principal al estilo de Office: cinta con pestañas (Archivo, Inicio, Insertar, Vista), el documento
/// como páginas editables y una barra de estado. La cinta refleja el formato del cursor y lo aplica a la
/// selección; los cambios pasan siempre por el editor del documento.
/// </summary>
public sealed partial class MainWindow : Window
{
    private static readonly FilePickerFileType ImageFiles = new("Imagen") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.gif", "*.bmp", "*.tif", "*.tiff", "*.svg"] };

    private static readonly double[] Sizes = [8, 9, 10, 10.5, 11, 12, 14, 16, 18, 20, 22, 24, 26, 28, 36, 48, 72];

    private string _name = string.Empty;

    /// <summary>Archivo abierto, para guardar en él con Ctrl+S; <c>null</c> si aún no tiene uno.</summary>
    private string? _path;

    /// <summary>Palabras del documento; se cuentan al cambiar el texto, no al mover el cursor.</summary>
    private int _words;

    /// <summary>Documento tal como está en el disco: si el mostrado es otro, hay cambios sin guardar.</summary>
    private Document? _saved;

    /// <summary>Verdadero mientras la cinta se pone al día con el cursor: sus cambios no se aplican al texto.</summary>
    private bool _syncing;

    public MainWindow()
    {
        InitializeComponent();
        foreach (var tab in Ribbon.Items.OfType<TabItem>())
        {
            RibbonScroller.Wrap((Avalonia.Controls.Border)tab.Content!);
        }

        NewButton.Click += (_, _) => New();
        NewPresentationButton.Click += (_, _) => NewPresentation();
        ConvertKindButton.Click += (_, _) => ConvertKind();
        OpenButton.Click += OnOpen;
        SaveButton.Click += async (_, _) => await SaveAsync();
        SaveAsButton.Click += async (_, _) => await SaveAsAsync();
        PasteButton.Click += async (_, _) =>
        {
            await Pages.PasteAsync();
            Pages.Focus();
        };
        CutButton.Click += async (_, _) =>
        {
            await Pages.CutAsync();
            Pages.Focus();
        };
        CopyButton.Click += async (_, _) =>
        {
            await Pages.CopyAsync();
            Pages.Focus();
        };
        ImageButton.Click += OnInsertImage;
        BuildShapeControls();
        EquationButton.Click += async (_, _) => await Pages.InsertEquationAsync();
        Pages.EditEquation = latex => new EquationDialog(latex).ShowDialog<string?>(this);
        Pages.EditChart = chart => new ChartDialog(chart).ShowDialog<Chart?>(this);
        Pages.EditDiagramText = (lines, items, depth) => new DiagramTextDialog(lines, items, depth).ShowDialog<IReadOnlyList<DiagramLine>?>(this);
        UndoButton.Click += (_, _) => Act(Pages.Undo);
        RedoButton.Click += (_, _) => Act(Pages.Redo);
        BoldButton.Click += (_, _) => Act(() => Pages.ToggleFormat(FormatToggle.Bold));
        ItalicButton.Click += (_, _) => Act(() => Pages.ToggleFormat(FormatToggle.Italic));
        UnderlineButton.Click += (_, _) => Act(() => Pages.ToggleFormat(FormatToggle.Underline));
        AlignLeftButton.Click += (_, _) => Act(() => Pages.SetAlignment(ParagraphAlignment.Left));
        AlignCenterButton.Click += (_, _) => Act(() => Pages.SetAlignment(ParagraphAlignment.Center));
        AlignRightButton.Click += (_, _) => Act(() => Pages.SetAlignment(ParagraphAlignment.Right));
        JustifyButton.Click += (_, _) => Act(() => Pages.SetAlignment(ParagraphAlignment.Justify));

        FontBox.ItemsSource = FontManager.Current.SystemFonts.Select(f => f.Name).Concat(OfficeFonts.Families).Distinct().Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        SizeBox.ItemsSource = Sizes.Select(Points).ToList();

        // Al escribir con la lista abierta se busca en ella: se aplica al cerrarla (Intro o clic), no con cada letra.
        FontBox.SelectionChanged += (_, _) => ApplyFont();
        SizeBox.SelectionChanged += (_, _) => ApplySize();
        foreach (var box in new[] { FontBox, SizeBox })
        {
            box.DropDownOpened += (_, _) => box.Focus();
            box.DropDownClosed += (_, _) =>
            {
                ApplyFont();
                ApplySize();
                Pages.Focus();
            };
        }

        BuildLayoutMenus();
        BuildSlideControls();
        BuildFontControls();
        BuildSymbolControls();
        BuildPdfControls();
        BuildLinkControls();
        BuildReferenceControls();
        BuildCitationControls();
        BuildBookmarkControls();
        BuildCommentControls();
        BuildRevisionControls();
        BuildParagraphControls();
        BuildPictureControls();
        BuildSearchControls();
        BuildTableControls();
        BuildTableDesignControls();
        BuildHeaderFooterControls();
        BuildContextMenu();
        BuildFileControls();

        // Copiar y pegar con formato hacia y desde otros programas: el HTML del portapapeles.
        Pages.WriteHtml = clipping => HtmlClipboard.Write(clipping, OperatingSystem.IsWindows(), Pictures.ToPng);
        Pages.ReadHtml = HtmlClipboard.Read;
        Pages.ReadRtf = RtfClipboard.Read;
        Pages.FindMisspellings = Spelling.Find;
        Pages.WriteRtf = clipping => RtfClipboard.Write(clipping, Pictures.ToPng);
        foreach (var theme in AppTheme.All)
        {
            ThemeButtons.Children.Add(ThemeButton(theme));
        }

        Pages.DocumentChanged += (_, _) =>
        {
            CountWords();
            ShowStatus();
            SyncRibbon();
        };
        Pages.SelectionChanged += (_, _) =>
        {
            SyncRibbon();
            ShowStatus();
        };
        Pages.ShownPageChanged += (_, _) => ShowStatus();

        // Zoom: la barra de estado y la pestaña Vista mueven el mismo valor que Ctrl + rueda.
        ZoomSlider.ValueChanged += (_, e) =>
        {
            if (!_syncing)
            {
                Pages.Zoom = e.NewValue / 100;
            }
        };
        ZoomOutButton.Click += (_, _) => Pages.Zoom = (Math.Round(Pages.Zoom * 10) - 1) / 10;
        ZoomInButton.Click += (_, _) => Pages.Zoom = (Math.Round(Pages.Zoom * 10) + 1) / 10;
        ZoomLabel.Click += (_, _) => Pages.Zoom = 1;
        ZoomResetButton.Click += (_, _) => Pages.Zoom = 1;
        ZoomPageButton.Click += (_, _) => Pages.ZoomToPage();
        ZoomWidthButton.Click += (_, _) => Pages.ZoomToWidth();
        Pages.ZoomChanged += (_, _) =>
        {
            _syncing = true;
            ZoomSlider.Value = Pages.Zoom * 100;
            _syncing = false;
            ZoomLabel.Content = $"{Math.Round(Pages.Zoom * 100)} %";
        };

        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.N, KeyModifiers.Control), Command = new Command(New) });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.O, KeyModifiers.Control), Command = new Command(() => OnOpen(null, new RoutedEventArgs())) });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.S, KeyModifiers.Control), Command = new Command(() => _ = SaveAsync()) });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.F12), Command = new Command(() => _ = SaveAsAsync()) });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.P, KeyModifiers.Control), Command = new Command(Print) });
        SyncRibbon();
    }

    private void ApplyFont()
    {
        if (!_syncing && !FontBox.IsDropDownOpen && FontBox.SelectedItem is string font && font != FontBox.PlaceholderText)
        {
            Act(() => Pages.SetFont(font));
        }
    }

    private void ApplySize()
    {
        if (!_syncing && !SizeBox.IsDropDownOpen && SizeBox.SelectedItem is string size && size != SizeBox.PlaceholderText
            && double.TryParse(size, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out var points))
        {
            Act(() => Pages.SetSize(points));
        }
    }

    private static string Points(double size) => size.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>Ejecuta una orden de la cinta y devuelve el foco al documento para seguir escribiendo.</summary>
    private void Act(Action action)
    {
        action();
        Pages.Focus();
        SyncRibbon();
    }

    /// <summary>Pone la cinta al día con el formato del cursor: tipo y tamaño de letra, estilo y alineación.</summary>
    private void SyncRibbon()
    {
        _syncing = true;
        try
        {
            var hasDocument = Pages.Document is not null;
            foreach (var control in new Control[] { PasteButton, UndoButton, RedoButton, FontBox, SizeBox, BoldButton, ItalicButton, UnderlineButton, AlignLeftButton, AlignCenterButton, AlignRightButton, JustifyButton,
                PageBreakButton, BlankPageButton, MarginsButton, OrientationButton, PaperButton, BreaksButton, LineNumbersButton, PageSetupLauncher })
            {
                control.IsEnabled = hasDocument;
            }

            foreach (var button in StyleGallery.Children.OfType<ToggleButton>())
            {
                button.IsChecked = Equals(button.Tag, Pages.CurrentParagraphStyle?.Id);
            }

            CutButton.IsEnabled = CopyButton.IsEnabled = Pages.HasSelection;
            UndoButton.IsEnabled = Pages.CanUndo;
            RedoButton.IsEnabled = Pages.CanRedo;
            SyncParagraphControls(Pages.CurrentParagraphStyle);
            SyncPictureControls();
            SyncTableControls();
            SyncHeaderFooterControls();
            SyncRevisionControls();
            SyncCitationControls();
            SyncSlideControls();
            if (Pages.CurrentFormat is not { } format || Pages.CurrentParagraphStyle is not { } style)
            {
                return;
            }

            var font = format.Font ?? style.FontFamily ?? "Times New Roman";
            var fonts = (List<string>)FontBox.ItemsSource!;
            FontBox.SelectedItem = fonts.Contains(font) ? font : null;
            FontBox.PlaceholderText = font;
            var size = Points(format.Size ?? style.FontSize);
            SizeBox.SelectedItem = ((List<string>)SizeBox.ItemsSource!).Contains(size) ? size : null;
            SizeBox.PlaceholderText = size;

            BoldButton.IsChecked = format.Bold || style.Bold;
            ItalicButton.IsChecked = format.Italic || style.Italic;
            UnderlineButton.IsChecked = format.Underline;
            SyncFontControls(format);
            var alignment = Pages.CurrentAlignment;
            AlignLeftButton.IsChecked = alignment is ParagraphAlignment.Left or null;
            AlignCenterButton.IsChecked = alignment == ParagraphAlignment.Center;
            AlignRightButton.IsChecked = alignment == ParagraphAlignment.Right;
            JustifyButton.IsChecked = alignment == ParagraphAlignment.Justify;
        }
        finally
        {
            _syncing = false;
        }
    }

    /// <summary>Galería de estilos del documento, cada uno con una muestra en su letra, como en Word.</summary>
    private void FillStyleGallery(StyleSheet styles)
    {
        StyleGallery.Children.Clear();
        foreach (var style in styles.Gallery())
        {
            var sample = new TextBlock
            {
                Text = "AaBbCc",
                FontFamily = OfficeFonts.Family(Fonts.WithSubstitutes(style.FontFamily ?? Fonts.Default)),
                FontSize = Math.Clamp(style.FontSize, 9, 18),
                FontWeight = style.Bold ? FontWeight.Bold : FontWeight.Normal,
                FontStyle = style.Italic ? FontStyle.Italic : FontStyle.Normal,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.None,
            };
            if (style.Color is { Length: 6 } color && Color.TryParse("#" + color, out var parsed))
            {
                sample.Foreground = new SolidColorBrush(parsed);
            }

            var name = StyleName(style);
            var button = new ToggleButton
            {
                Classes = { "ribbon", "style" },
                Tag = style.Id,
                Content = new StackPanel
                {
                    Spacing = 2,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        sample,
                        new TextBlock { Text = name, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                    },
                },
            };
            ToolTip.SetTip(button, name);
            button.Click += (_, _) => Act(() => Pages.SetStyle(style.Id));
            var modify = new MenuItem { Header = "Modificar..." };
            modify.Click += (_, _) => ModifyStyle(style.Id);
            var update = new MenuItem { Header = $"Actualizar {name} para que coincida con la selección" };
            update.Click += (_, _) =>
            {
                Pages.SetStyle(style.Id);
                Act(Pages.UpdateStyleToMatchSelection);
                RefreshStyles();
            };
            button.ContextMenu = new ContextMenu { ItemsSource = new[] { update, modify } };
            StyleGallery.Children.Add(button);
        }

        var create = new Button { Classes = { "ribbon" }, Content = new TextBlock { Classes = { "icon" }, Text = "\ue145", FontSize = 16 }, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(create, "Crear un estilo con el formato del párrafo del cursor");
        create.Click += (_, _) => CreateStyle();
        StyleGallery.Children.Add(create);
    }

    /// <summary>Vuelve a llenar la galería con los estilos del documento, tras crear o cambiar uno.</summary>
    private void RefreshStyles()
    {
        if (Pages.Document is { } document)
        {
            AllowOnlyInFlow();
        FillStyleGallery(document.Styles);
            SyncRibbon();
        }
    }

    private async void ModifyStyle(string? id)
    {
        if (Pages.StyleById(id) is not { } style)
        {
            return;
        }

        var basedOn = Pages.StyleById(style.BasedOn) is { } parent ? StyleName(parent) : null;
        var dialog = new StyleDialog((List<string>)FontBox.ItemsSource!, style with { Name = StyleName(style) }, basedOn, creating: false);
        if (await dialog.ShowDialog<ParagraphStyle?>(this) is { } changed)
        {
            // Un estilo integrado conserva su nombre del archivo si no se cambió el que se ve.
            Act(() => Pages.ModifyStyle(changed.Name == StyleName(style) ? changed with { Name = style.Name } : changed));
            RefreshStyles();
        }

        Pages.Focus();
    }

    private async void CreateStyle()
    {
        if (Pages.CurrentParagraphStyle is not { } current)
        {
            return;
        }

        var dialog = new StyleDialog((List<string>)FontBox.ItemsSource!, current, StyleName(current), creating: true);
        if (await dialog.ShowDialog<ParagraphStyle?>(this) is { Name: { } name } chosen)
        {
            Act(() =>
            {
                if (Pages.CreateStyleFromSelection(name) is { } id && Pages.StyleById(id) is { } created)
                {
                    Pages.ModifyStyle(chosen with { Id = id, Name = created.Name, BasedOn = created.BasedOn, Quick = true, Priority = created.Priority, HeadingLevel = null, UnlistedLevel = null });
                }
            });
            RefreshStyles();
        }

        Pages.Focus();
    }

    /// <summary>Nombre en español de los estilos integrados de Word, que el archivo guarda en inglés.</summary>
    private static string StyleName(ParagraphStyle style)
    {
        var name = style.Name ?? style.Id ?? "Normal";
        return name.ToLowerInvariant() switch
        {
            "normal" => "Normal",
            "title" => "Título",
            "subtitle" => "Subtítulo",
            "quote" => "Cita",
            "intense quote" => "Cita destacada",
            "no spacing" => "Sin espaciado",
            "list paragraph" => "Párrafo de lista",
            "caption" => "Descripción",
            var heading when heading.StartsWith("heading ", StringComparison.Ordinal) => "Título " + heading[8..],
            _ => name,
        };
    }

    /// <summary>Botón de tema: una muestra con sus colores de cabecera, cinta y fondo, y su nombre.</summary>
    private static Button ThemeButton(AppTheme theme)
    {
        static Rectangle Swatch(Color color, double height) => new() { Fill = new SolidColorBrush(color), Height = height, Width = 44 };
        var swatch = new Avalonia.Controls.Border
        {
            BorderThickness = new Thickness(1),
            BorderBrush = Brushes.Gray,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new StackPanel { Children = { Swatch(theme.Header, 10), Swatch(theme.Ribbon, 14), Swatch(theme.Canvas, 16) } },
        };
        var button = new Button
        {
            Classes = { "ribbon", "large" },
            Content = new StackPanel { Spacing = 4, Children = { swatch, new TextBlock { Text = theme.Name, Classes = { "label" } } } },
        };
        ToolTip.SetTip(button, $"Tema {theme.Name}");
        button.Click += (_, _) => theme.Apply(Application.Current!);
        return button;
    }

    /// <summary>Documentos nuevos creados en esta sesión, para numerar sus nombres (Documento1, Documento2...).</summary>
    private static int _newDocuments;

    /// <summary>
    /// Documento nuevo en blanco (Ctrl+N), con la página de la región del sistema (Carta o A4). Como en Word, se abre
    /// en otra ventana, un poco desplazada para que se vea encima de esta; solo ocupa esta si aún no tiene documento.
    /// </summary>
    public void New()
    {
        var document = DocxFile.New(DocumentFile.RegionalPage, DocumentFile.Language);
        ShowNew(document, $"Documento{++_newDocuments}");
    }

    /// <summary>Muestra un documento nuevo en esta ventana si está vacía o, si no, en otra.</summary>
    private void ShowNew(Document document, string title) => (Pages.Document is null ? this : OpenWindow()).Show(document, null, title);

    /// <summary>Otra ventana un poco desplazada, para que se vea encima de esta.</summary>
    private MainWindow OpenWindow()
    {
        var window = new MainWindow
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Position = Position + new PixelPoint(32, 32),
            Width = Width,
            Height = Height,
        };
        window.Show();
        window.Activate();
        return window;
    }

    private async void OnOpen(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Abrir documento",
            FileTypeFilter = DocumentFile.OpenTypes,
        });
        if (files.Count == 0)
        {
            return;
        }

        try
        {
            if (files[0].TryGetLocalPath() is { } path)
            {
                OpenFile(path);
            }
            else
            {
                await using var stream = await files[0].OpenReadAsync();
                Show(DocumentFile.Load(stream, files[0].Name), null, files[0].Name);
            }
        }
        catch (Exception exception) when (FileErrors.IsOpening(exception))
        {
            Status.Text = $"No se pudo abrir {files[0].Name}: {FileErrors.ExplainOpening(exception)}";
        }
    }

    /// <summary>Guarda en el archivo abierto o, si no tiene uno, pregunta dónde (Ctrl+S). Verdadero si quedó guardado.</summary>
    private async Task<bool> SaveAsync()
    {
        if (Pages.Document is not { } document)
        {
            return false;
        }

        if (_path is null)
        {
            return await SaveAsAsync();
        }

        try
        {
            MarkSaved(document, DocumentFile.Save(document, _path));
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status.Text = $"No se pudo guardar: {FileErrors.Explain(exception, _path)}";
            return false;
        }
    }

    /// <summary>Guarda en un archivo nuevo, que pasa a ser el abierto (F12). Verdadero si este documento quedó guardado.</summary>
    private async Task<bool> SaveAsAsync()
    {
        if (Pages.Document is not { } document)
        {
            return false;
        }

        var format = DocumentFile.FormatOf(_name, document);
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Guardar como",
            DefaultExtension = DocumentFile.ExtensionFor(format, document)[1..],
            SuggestedFileName = Path.GetFileNameWithoutExtension(_name),
            FileTypeChoices = DocumentFile.SaveTypes(format, document),
        });
        if (file is null)
        {
            return false;
        }

        if (DocumentFile.IsTemplate(file.Name))
        {
            Status.Text = "No se guardó: TeXSync no cambia plantillas. Elige otro nombre, terminado en .docx o .pptx.";
            return false;
        }

        try
        {
            var path = file.TryGetLocalPath();
            if (path is not null && (DocumentFile.FormatOf(path) != format || document.Source is null))
            {
                Convert(document, path);
                return false;
            }

            if (path is not null)
            {
                var warnings = DocumentFile.Save(document, path);
                (_path, _name) = (path, Path.GetFileName(path));
                Remember(path);
                MarkSaved(document, warnings);
                return true;
            }

            await using var stream = await file.OpenWriteAsync();
            var notes = DocumentFile.Save(document, stream, file.Name);
            if (DocumentFile.FormatOf(file.Name) == format)
            {
                _name = file.Name;
                MarkSaved(document, notes);
                return true;
            }

            Status.Text = SavedText(file.Name, notes);
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status.Text = $"No se pudo guardar: {FileErrors.Explain(exception, file.TryGetLocalPath())}";
            return false;
        }
    }

    /// <summary>
    /// Guarda una copia en otro formato y la abre tal como quedó. Va en otra ventana, porque el original puede tener cosas
    /// que el otro formato no tiene; si el documento aún no tenía archivo, en esta.
    /// </summary>
    private void Convert(Document document, string path)
    {
        var warnings = DocumentFile.Save(document, path);
        var window = _path is null ? this : OpenWindow();
        window.Show(DocumentFile.Load(path), path);
        window.Status.Text = SavedText(window._name, warnings);
    }

    private void CountWords() => _words = Pages.Document?.Blocks.Sum(b =>
        Words(b.PlainText) + (b is Paragraph paragraph && Pages.HasSlides ? paragraph.Inlines.Select(Slides.AsShape).OfType<Shape>().SelectMany(s => s.Leaves()).SelectMany(s => s.Blocks).Sum(t => Words(t.PlainText)) : 0)) ?? 0;

    private static int Words(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    private void MarkSaved(Document document, ImmutableArray<string> warnings)
    {
        _saved = document;
        DeleteRecovery();
        ShowStatus();
        Status.Text = SavedText(_name, warnings);
    }

    private static string SavedText(string name, ImmutableArray<string> warnings) =>
        warnings.IsEmpty ? $"Guardado: {name}" : $"Guardado: {name}   ·   Avisos: {string.Join("; ", warnings)}";

    private async void OnInsertImage(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Insertar imagen",
            FileTypeFilter = [ImageFiles],
        });
        if (files.Count == 0)
        {
            return;
        }

        await using var stream = await files[0].OpenReadAsync();
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        if (!Pages.InsertImage(buffer.ToArray(), files[0].Name))
        {
            Status.Text = $"No se pudo leer la imagen {files[0].Name}.";
        }
    }

    /// <param name="path">Archivo en el disco, si se abrió de uno.</param>
    /// <param name="name">Nombre que se muestra; por defecto, el del archivo.</param>
    internal void Show(Document document, string? path, string? name = null)
    {
        _name = name ?? Path.GetFileName(path) ?? "Documento";
        if (path is not null)
        {
            Remember(path);
        }

        // De un PDF o de una plantilla se guarda en otro archivo: aún no tiene el suyo.
        var isReadOnly = DocumentFile.IsReadOnly(_name);
        var template = DocumentFile.IsTemplate(_name) ? _name : null;
        _path = isReadOnly ? null : path;
        _name = !isReadOnly ? _name
            : template is null ? Path.GetFileNameWithoutExtension(_name)
            : document.Kind == DocumentKind.Presentation ? $"Presentación{++_newPresentations}" : $"Documento{++_newDocuments}";

        Pages.Document = document;
        _saved = Pages.Document; // Con sus números de página ya puestos.
        CountWords();
        SaveButton.IsEnabled = true;
        SaveAsButton.IsEnabled = true;
        ConvertKindButton.IsEnabled = true;
        ConvertKindLabel.Text = document.Kind == DocumentKind.Article ? "A presentación" : "A artículo";
        ToolTip.SetTip(ConvertKindButton, document.Kind == DocumentKind.Article
            ? "Convertir en presentación: abre una copia con una diapositiva por sección"
            : "Convertir en artículo: abre una copia en texto seguido, con los títulos de las diapositivas como secciones");
        ExportPdfButton.IsEnabled = PrintButton.IsEnabled = true;
        LinkButton.IsEnabled = BookmarkButton.IsEnabled = CrossReferenceButton.IsEnabled = CitationButton.IsEnabled = SourcesButton.IsEnabled = CitationStyleBox.IsEnabled = BibliographyButton.IsEnabled = FootnoteButton.IsEnabled = EndnoteButton.IsEnabled = NoteFormatButton.IsEnabled = CaptionListButton.IsEnabled = MarkIndexButton.IsEnabled = IndexButton.IsEnabled = ContentsButton.IsEnabled = UpdateContentsButton.IsEnabled = NewCommentButton.IsEnabled = PreviousCommentButton.IsEnabled = NextCommentButton.IsEnabled = true;
        ImageButton.IsEnabled = ShapesButton.IsEnabled = TextBoxButton.IsEnabled = WordArtButton.IsEnabled = ChartButton.IsEnabled = SmartArtButton.IsEnabled = DropCapButton.IsEnabled = true;
        TableButton.IsEnabled = true;
        HeaderButton.IsEnabled = FooterButton.IsEnabled = PageNumberButton.IsEnabled = true;
        EquationButton.IsEnabled = SymbolButton.IsEnabled = DateTimeButton.IsEnabled = true;
        FillStyleGallery(document.Styles);
        ShowStatus();
        SyncRibbon();
        Pages.Focus();
        if (isReadOnly && template is null)
        {
            Status.Text = "Texto deducido del PDF, que no cambia: revísalo y guárdalo en Word, PowerPoint o LaTeX.";
        }
        else if (template is not null || DocumentFile.HasMacros(document))
        {
            Status.Text = (template is null ? string.Empty : $"Documento nuevo a partir de {template}, que no cambia. ")
                + (DocumentFile.HasMacros(document) ? "Tiene macros: no se ejecutan, y solo se conservan al guardar en un archivo .docm o .pptm." : string.Empty);
        }
    }

    private void ShowStatus()
    {
        var edited = Edited;
        Title = $"{(edited ? "• " : string.Empty)}{_name} - TeXSync";
        Status.Text = $"{(Pages.HasSlides ? "Diapositiva" : "Página")} {Math.Max(Pages.ShownPage, 1)} de {Pages.PageCount}{(Pages.Document?.IsHidden(Pages.ShownPage - 1) == true ? " (oculta)" : string.Empty)}   ·   {_words} palabras{(edited ? "   ·   cambios sin guardar" : string.Empty)}";
    }

    /// <summary>Orden mínima para los atajos de teclado de la ventana.</summary>
    private sealed class Command(Action execute) : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) => execute();
    }
}
