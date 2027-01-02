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
using TeXSync.Formats.OpenXml;
using TeXSync.Formats.Rtf;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>
/// Ventana principal: barra del título, panel Archivo, cinta con pestañas (Inicio, Insertar... Vista), el documento
/// como páginas editables y una barra de estado. La cinta refleja el formato del cursor y lo aplica a la
/// selección; los cambios pasan siempre por el editor del documento.
/// </summary>
public sealed partial class MainWindow : Window
{
    private static readonly FilePickerFileType ImageFiles = new("Imagen") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.gif", "*.bmp", "*.tif", "*.tiff", "*.svg"] };

    private string _name = string.Empty;

    /// <summary>Archivo abierto, para guardar en él con Ctrl+S; <c>null</c> si aún no tiene uno.</summary>
    private string? _path;

    /// <summary>El archivo de <see cref="_path"/>, con sus versiones; <c>null</c> si aún no tiene.</summary>
    private ProjectFile? _file;

    /// <summary>Un documento en blanco sin archivo: se hace proyecto al escribir.</summary>
    private bool _isBlank;

    /// <summary>Palabras del documento; se cuentan al cambiar el texto, no al mover el cursor.</summary>
    private int _words;

    /// <summary>Documento tal como está en el disco: si el mostrado es otro, hay cambios sin guardar.</summary>
    private Document? _saved;

    /// <summary>El documento tiene un archivo: se abrió de él o se guardó en él.</summary>
    private bool _hasFile;

    /// <summary>Verdadero mientras la cinta se pone al día con el cursor: sus cambios no se aplican al texto.</summary>
    private bool _syncing;

    public MainWindow()
    {
        Cloak.UntilDrawn(this);
        Build();
    }

    /// <summary>Arma la ventana entera: las tres pantallas, la cinta y sus menús.</summary>
    private void Build()
    {
        InitializeComponent();
        if (FrameLog.Create() is { } log)
        {
            ((Panel)Content!).Children.Add(log);
        }

        BuildPdfTabs();
        foreach (var tab in Ribbon.Items.OfType<TabItem>())
        {
            RibbonGroups.Wrap((Avalonia.Controls.Border)tab.Content!);
        }

        FitScreen();
        BuildTitleBar();
        BuildFilePanel();
        BuildHome();
        PasteButton.Click += async (_, _) =>
        {
            await Pages.PasteAsync();
            FocusText();
        };
        CutButton.Click += async (_, _) =>
        {
            await Pages.CutAsync();
            FocusText();
        };
        CopyButton.Click += async (_, _) =>
        {
            await Pages.CopyAsync();
            FocusText();
        };
        ImageButton.Click += OnInsertImage;
        PdfPagesButton.Click += (_, _) => PickPdfPages();
        BuildShapeControls();
        EquationButton.Flyout = Gallery(menu =>
        {
            menu.Command("\ue745", "Escribir una ecuación...", () => _ = Pages.InsertEquationAsync());
            FormulaSample.Fill(menu, p => _ = Pages.InsertEquationAsync(p.Plain), p => _ = Pages.InsertEquationAsync(p.Plain));
        });
        Pages.EditEquation = latex => new EquationDialog(latex).ShowDialog<string?>(this);
        Pages.EditChart = chart => new ChartDialog(chart).ShowDialog<Chart?>(this);
        Pages.EditDiagramText = (lines, items, depth) => new DiagramTextDialog(lines, items, depth, (Pages.CurrentDrawing as PreservedInline)?.Shape).ShowDialog<IReadOnlyList<DiagramLine>?>(this);
        UndoButton.Click += (_, _) => Act(_pdf is { } pdf ? pdf.Undo : _inCode ? _code.Undo : Pages.Undo);
        RedoButton.Click += (_, _) => Act(_pdf is { } pdf ? pdf.Redo : _inCode ? _code.Redo : Pages.Redo);
        BoldButton.Click += (_, _) => Act(() => Pages.ToggleFormat(FormatToggle.Bold));
        ItalicButton.Click += (_, _) => Act(() => Pages.ToggleFormat(FormatToggle.Italic));
        UnderlineButton.Click += (_, _) => Act(() => Pages.ToggleFormat(FormatToggle.Underline));
        AlignLeftButton.Click += (_, _) => Act(() => Pages.SetAlignment(ParagraphAlignment.Left));
        AlignCenterButton.Click += (_, _) => Act(() => Pages.SetAlignment(ParagraphAlignment.Center));
        AlignRightButton.Click += (_, _) => Act(() => Pages.SetAlignment(ParagraphAlignment.Right));
        JustifyButton.Click += (_, _) => Act(() => Pages.SetAlignment(ParagraphAlignment.Justify));

        BuildFontBoxes();
        BuildStyleGallery();
        SelectAllButton.Click += (_, _) => Act(Pages.SelectAll);
        BuildLayoutMenus();
        BuildSlideControls();
        BuildFontControls();
        BuildSymbolControls();
        BuildLinkControls();
        BuildReferenceControls();
        BuildCitationControls();
        BuildBookmarkControls();
        BuildCommentControls();
        BuildSidePanel();
        BuildFilesPanel();
        BuildPlaces();
        BuildRevisionControls();
        BuildParagraphControls();
        BuildPictureControls();
        BuildSearchControls();
        BuildNavigation();
        BuildTableControls();
        BuildTableDesignControls();
        BuildHeaderFooterControls();
        BuildContextMenu();
        BuildFileControls();
        BuildDrawings();

        // Copiar y pegar con formato hacia y desde otros programas: el HTML del portapapeles.
        Pages.WriteHtml = clipping => HtmlClipboard.Write(clipping, OperatingSystem.IsWindows(), Pictures.ToPng, OfficeMath.Write, Pictures.ToPng);
        Pages.ReadHtml = html => HtmlClipboard.Read(html, OfficeMath.Read) is { } clipping ? clipping with { WithComments = clipping.WithComments && !CommentsAside } : null;
        Pages.ReadRtf = RtfClipboard.Read;
        Pages.WriteRtf = clipping => RtfClipboard.Write(clipping, Pictures.ToPng, OfficeMath.Write);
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
                ShownZoom = e.NewValue / 100;
            }
        };
        ZoomOutButton.Click += (_, _) => ShownZoom = (Math.Round(ShownZoom * 10) - 1) / 10;
        ZoomInButton.Click += (_, _) => ShownZoom = (Math.Round(ShownZoom * 10) + 1) / 10;
        ZoomLabel.Click += (_, _) => ShownZoom = 1;
        ZoomResetButton.Click += (_, _) => ShownZoom = 1;
        ZoomPageButton.Click += (_, _) => Act(_pdf is { } pdf ? pdf.ZoomToPage : Pages.HasSlides && Views.Mode == ViewMode.Edit ? FitSlide : ShownPages.ZoomToPage);
        ZoomWidthButton.Click += (_, _) => Act(_pdf is { } pdf ? pdf.ZoomToWidth : ShownPages.ZoomToWidth);
        BannerButton.Click += (_, _) => _bannerAction?.Invoke();
        Pages.ZoomChanged += (_, _) => ShowZoom();
        BuildRibbon();
        BuildLatexControls();
        BuildViews();
        BuildSettings();
        BuildUpdates();
        BuildTex();
        BuildName();

        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.N, KeyModifiers.Control), Command = new Command(New) });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.O, KeyModifiers.Control), Command = new Command(() => OnOpen(null, new RoutedEventArgs())) });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.S, KeyModifiers.Control), Command = new Command(() => _ = SaveAsync()) });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.F12), Command = new Command(() => _ = SaveAsAsync()) });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.P, KeyModifiers.Control), Command = new Command(Print) });
        SyncRibbon();
        IsBuilt = true;
    }

    /// <summary>Ya tiene la cinta y lo demás; antes, solo la animación de abrir.</summary>
    internal bool IsBuilt { get; private set; }

    private static string Points(double size) => size.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>Ejecuta una orden de la cinta y devuelve el foco al documento para seguir escribiendo.</summary>
    private void Act(Action action)
    {
        action();
        FocusText();
        SyncRibbon();
    }

    /// <summary>Pone la cinta al día con el formato del cursor: tipo y tamaño de letra, estilo y alineación.</summary>
    private void SyncRibbon()
    {
        FollowFormat();
        _syncing = true;
        try
        {
            var hasDocument = Pages.Document is not null;
            foreach (var control in new Control[] { PasteButton, UndoButton, RedoButton, FontBox, SizeBox, GrowFontButton, ShrinkFontButton, SelectAllButton, BoldButton, ItalicButton, UnderlineButton, AlignLeftButton, AlignCenterButton, AlignRightButton, JustifyButton,
                PageBreakButton, BlankPageButton, MarginsButton, OrientationButton, PaperButton, BreaksButton, LineNumbersButton, PageSetupLauncher })
            {
                control.IsEnabled = hasDocument;
            }

            SyncStyleGallery();

            CutButton.IsEnabled = CopyButton.IsEnabled = Pages.CanCopy;
            UndoButton.IsEnabled = _pdf is not null ? _pdf.CanUndo : _inCode ? _code.CanUndo : Pages.CanUndo;
            RedoButton.IsEnabled = _pdf is not null ? _pdf.CanRedo : _inCode ? _code.CanRedo : Pages.CanRedo;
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
            ShowInBox(FontBox, font);
            ShowInBox(SizeBox, Points(format.Size ?? style.FontSize));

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

        FocusText();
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

        FocusText();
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
    private void ShowNew(Document document, string title)
    {
        var window = HasContent ? OpenWindow() : this;
        window.Show(document, null, title);
        window._isBlank = true;
    }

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

    private async void OnOpen(object? sender, RoutedEventArgs e) => await OpenAsync();

    /// <summary>Elige un archivo y lo abre.</summary>
    private async Task OpenAsync(bool pdf = false)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = pdf ? "Abrir un PDF" : "Abrir documento",
            FileTypeFilter = pdf ? [DocumentFile.PdfFiles] : DocumentFile.OpenTypes,
        });
        if (files.Count == 0)
        {
            return;
        }

        try
        {
            if (files[0].TryGetLocalPath() is { } path)
            {
                await OpenFileAsync(path);
            }
            else
            {
                await using var stream = await files[0].OpenReadAsync();
                if (DocumentFile.IsPdf(files[0].Name))
                {
                    using var buffer = new MemoryStream();
                    await stream.CopyToAsync(buffer);
                    FreeWindow().ShowPdf(ReadPdf(buffer.ToArray()), null, files[0].Name);
                }
                else
                {
                    FreeWindow().Show(DocumentFile.Load(stream, files[0].Name), null, files[0].Name);
                }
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
        if (_pdf is not null)
        {
            return await SavePdfAsync();
        }

        FlushCode();
        if (Pages.Document is not { } document)
        {
            return false;
        }

        if (_file is null)
        {
            return await SaveAsAsync();
        }

        try
        {
            await WaitForAutoSaveAsync();
            MarkSaved(document, _file.Save(document, _comments, Author));
            await RemakePdfAsync(document);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status.Text = $"No se pudo guardar: {FileErrors.Explain(exception, _path)}";
            return false;
        }
    }

    /// <summary>Deja acabar al autoguardado; si falló, el que guarda ahora lo dirá.</summary>
    private async Task WaitForAutoSaveAsync()
    {
        if (_saving is { } saving)
        {
            await saving.ContinueWith(_ => { }, TaskScheduler.Default);
        }
    }

    /// <summary>Guarda en un archivo nuevo, que pasa a ser el abierto (F12). Verdadero si este documento quedó guardado.</summary>
    private async Task<bool> SaveAsAsync()
    {
        if (_pdf is not null)
        {
            return await SavePdfAsync(elsewhere: true);
        }

        FlushCode();
        if (Pages.Document is not { } document)
        {
            return false;
        }

        // Lo que nace en TeXSync se guarda como proyecto; un archivo de otro formato sigue en el suyo.
        var format = DocumentFile.FormatOf(_name, document);
        var project = _path is null || ProjectFile.IsProject(_path);
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Guardar como",
            DefaultExtension = (project ? ProjectFile.Extension : DocumentFile.ExtensionFor(format, document))[1..],
            SuggestedFileName = Path.GetFileNameWithoutExtension(_name),
            FileTypeChoices = DocumentFile.SaveTypes(format, document, project),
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
            await FinishDrawingsAsync(document);
            if (path is not null && (DocumentFile.FormatOf(path, document) != format || document.Source is null))
            {
                Convert(document, path);
                return false;
            }

            if (path is not null)
            {
                await WaitForAutoSaveAsync();
                var target = _file is { } open && string.Equals(open.Path, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase) ? open : ProjectFile.New(path, _file);
                ImmutableArray<string> warnings;
                try
                {
                    warnings = target.Save(document, _comments, Author);
                }
                catch when (target != _file)
                {
                    target.Dispose();
                    throw;
                }

                Attach(target);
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
        var file = ProjectFile.New(path);
        ImmutableArray<string> warnings;
        try
        {
            warnings = file.Save(document, [], Author);
        }
        catch
        {
            file.Dispose();
            throw;
        }

        var window = _path is null ? this : OpenWindow();
        window.Show(file.Load(), path, file: file);
        window.Status.Text = SavedText(window._name, warnings);
    }

    private void CountWords() => _words = Pages.Document?.Words(shapes: Pages.HasSlides) ?? 0;

    private void MarkSaved(Document document, ImmutableArray<string> warnings)
    {
        _saved = document;
        _hasFile = true;
        DeleteRecovery();
        ShowStatus();
        SyncSidePanel();
        SyncFiles();
        CheckSoon(); // Las imágenes ya están en su carpeta.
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

        try
        {
            await using var stream = await files[0].OpenReadAsync();
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            if (!Pages.InsertImage(buffer.ToArray(), files[0].Name))
            {
                Status.Text = $"No se pudo leer la imagen {files[0].Name}.";
            }
        }
        catch (Exception exception) when (FileErrors.IsOpening(exception))
        {
            Status.Text = $"No se pudo leer la imagen {files[0].Name}: {FileErrors.ExplainOpening(exception)}";
        }
    }

    /// <param name="path">Archivo en el disco, si se abrió de uno.</param>
    /// <param name="name">Nombre que se muestra; por defecto, el del archivo.</param>
    /// <param name="file">El archivo de esa ruta, si ya se abrió para leerlo.</param>
    internal void Show(Document document, string? path, string? name = null, ProjectFile? file = null) => Show(new ReadyDocument(document), path, name, file);

    private void Show(ReadyDocument ready, string? path, string? name = null, ProjectFile? file = null)
    {
        var document = ready.Document;
        CloseSideFile(); // Antes de cambiar de archivo: lo escrito en él es del documento que se va.
        ClosePdf();
        _remakes = null;
        Banner.IsVisible = false;
        _name = name ?? Path.GetFileName(path) ?? "Documento";
        if (path is not null)
        {
            Remember(path);
        }

        // De una plantilla se guarda en otro archivo: aún no tiene el suyo.
        var template = DocumentFile.IsTemplate(_name) ? _name : null;
        _path = template is null ? path : null;
        _hasFile = _path is not null;
        _file?.Dispose();
        _file = _path is null ? null : file ?? ProjectFile.Open(_path);
        _comments = _file?.Index.Comments ?? [];
        _isBlank = false;
        _name = template is null ? _name
            : document.Kind == DocumentKind.Presentation ? $"Presentación{++_newPresentations}" : $"Documento{++_newDocuments}";

        ShowScreen(Main);
        Pages.Show(ready);
        _saved = Pages.Document; // Con sus números de página ya puestos.
        CountWords();
        LinkButton.IsEnabled = BookmarkButton.IsEnabled = CrossReferenceButton.IsEnabled = CitationButton.IsEnabled = SourcesButton.IsEnabled = CitationStyleBox.IsEnabled = BibliographyButton.IsEnabled = FootnoteButton.IsEnabled = EndnoteButton.IsEnabled = NoteFormatButton.IsEnabled = CaptionListButton.IsEnabled = MarkIndexButton.IsEnabled = IndexButton.IsEnabled = ContentsButton.IsEnabled = UpdateContentsButton.IsEnabled = NewCommentButton.IsEnabled = PreviousCommentButton.IsEnabled = NextCommentButton.IsEnabled = true;
        ImageButton.IsEnabled = PdfPagesButton.IsEnabled = ShapesButton.IsEnabled = TextBoxButton.IsEnabled = WordArtButton.IsEnabled = ChartButton.IsEnabled = SmartArtButton.IsEnabled = DropCapButton.IsEnabled = true;
        TableButton.IsEnabled = true;
        HeaderButton.IsEnabled = FooterButton.IsEnabled = PageNumberButton.IsEnabled = true;
        EquationButton.IsEnabled = SymbolButton.IsEnabled = DateTimeButton.IsEnabled = true;
        FillStyleGallery(document.Styles);
        OpenViews();
        FrameLog.Moment("vistas colocadas");
        CloseVersion();
        ShowStatus();
        SyncSidePanel();
        SyncFiles();
        FrameLog.Moment("lista de archivos puesta");
        SyncRibbon();
        FocusText();
        ScheduleDrawings();
        if (template is not null || DocumentFile.HasMacros(document))
        {
            Status.Text = (template is null ? string.Empty : $"Documento nuevo a partir de {template}, que no cambia. ")
                + (DocumentFile.HasMacros(document) ? "Tiene macros: no se ejecutan, y solo se conservan al guardar en un archivo .docm o .pptm." : string.Empty);
        }
    }

    private void ShowStatus()
    {
        var edited = Edited;
        SyncTitleBar();
        Title = $"{(edited ? "• " : string.Empty)}{_name} - TeXSync";
        Status.Text = _pdf is not null ? PdfStatus() : $"{(Pages.HasSlides ? "Diapositiva" : "Página")} {Math.Max(Pages.ShownPage, 1)} de {Pages.PageCount}{(Pages.Document?.IsHidden(Pages.ShownPage - 1) == true ? " (oculta)" : string.Empty)}   ·   {_words} palabras{(edited ? "   ·   cambios sin guardar" : string.Empty)}";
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
