using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>
/// Un PDF abierto tal cual es (ADR-0037): su vista ocupa el sitio del documento y la cinta es la suya. No se guarda solo: es un
/// archivo hecho, y cambiarlo sin querer costaría caro. Para los cambios grandes, el original que lleve dentro o una copia rehecha.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>El PDF abierto; <c>null</c> si lo que hay es un documento.</summary>
    private PdfView? _pdf;

    /// <summary>Sus miniaturas y sus páginas, donde irían las del documento.</summary>
    private readonly DockPanel _pdfPane = new()
    {
        [!TextElement.ForegroundProperty] = new DynamicResourceExtension("InkBrush"),
    };

    private TabItem[] _pdfTabs = [];
    private ToggleButton _hideNotesButton = null!;
    private readonly Dictionary<PdfTool, ToggleButton> _pdfTools = [];

    /// <summary>El PDF que se vuelve a crear al guardar este documento, que salió de él, y lo último que se escribió ahí.</summary>
    private (string Path, Document? Written)? _remakes;

    internal PdfView? PdfPages => _pdf;

    /// <summary>Hay algo abierto en la ventana: un documento o un PDF.</summary>
    private bool HasContent => _pdf is not null || Pages.Document is not null;

    /// <summary>Las pestañas de un PDF; se ponen antes de Vista, que es la misma para todos.</summary>
    private void BuildPdfTabs()
    {
        ToggleButton Tool(PdfTool tool, string icon, string label, string tip)
        {
            var button = RibbonPieces.Large(new ToggleButton(), icon, label, tip, () => _pdf?.SetTool(_pdf.Tool == tool ? PdfTool.None : tool));
            _pdfTools[tool] = button;
            return button;
        }

        _hideNotesButton = RibbonPieces.Large(new ToggleButton(), "\ue8f5", "Ocultar\nnotas", "Deja de enseñar las notas, los resaltados y los dibujos; siguen en el archivo", () => _pdf!.HidesMarks = _hideNotesButton.IsChecked == true);
        _pdfTabs =
        [
            RibbonPieces.Tab("Inicio",
                RibbonPieces.Group("Herramienta",
                    RibbonPieces.Split(Tool(PdfTool.Highlight, "\ue6d1", "Resaltar", "Resalta lo seleccionado o, sin selección, lo que arrastres"), "Elegir el color del resaltado", Gallery(FillHighlighters)),
                    Tool(PdfTool.Note, "\uf1fc", "Nota", "Pone una nota donde hagas clic, o en el texto seleccionado"),
                    Tool(PdfTool.Correct, "\ue745", "Corregir\nlínea", "Cambia una línea de texto sobre la misma página")),
                RibbonPieces.Group("Cambios grandes",
                    _editOriginalButton = RibbonPieces.Large("\uf1c3", "Editar el\noriginal", "Abre el documento que este PDF lleva dentro; al guardarlo, el PDF se vuelve a crear", () => EditOriginal()),
                    RibbonPieces.Large("\ue5d5", "Rehacer como\ndocumento", "Abre una copia que se edita como en Word; el PDF no cambia", () => _ = RemakeAsDocumentAsync())),
                RibbonPieces.Group("Edición", RibbonPieces.Column(
                    RibbonPieces.Small("\ue8b6", "Buscar", "Buscar en el PDF (Ctrl+F)", () => OpenSearch(replace: false)),
                    RibbonPieces.Small("\ue14d", "Copiar texto", "Copia el texto seleccionado (Ctrl+C)", () => _ = _pdf!.CopyAsync()),
                    RibbonPieces.Small("\uf675", "Otro al lado", "Abre otro archivo junto a este, para consultarlo o copiar de él", () => ChooseSide(string.Empty))))),
            RibbonPieces.Tab("Insertar",
                RibbonPieces.Group("Contenido",
                    Tool(PdfTool.Text, "\ue262", "Cuadro\nde texto", "Escribe texto nuevo donde hagas clic"),
                    RibbonPieces.Large("\ue3f4", "Imagen", "Elige una imagen y arrastra donde va", PickPdfPicture),
                    RibbonPieces.Split(Tool(PdfTool.Ink, "\ue746", "Dibujo", "Dibuja a mano sobre la página, por ejemplo una firma"), "Elegir el grosor y el color del trazo", Gallery(FillPens))),
                RibbonPieces.Group("Páginas",
                    RibbonPieces.Split(RibbonPieces.Large("\ue89c", "Página en\nblanco", "La pone después de la que se ve", () => _pdf!.AddBlankPage()), "Elegir dónde va la página en blanco", Gallery(menu => menu.Tiles(2,
                    [
                        new("Antes de esta", Sketches.BlankPage(before: true), () => _pdf!.AddBlankPage(before: true)),
                        new("Después de esta", Sketches.BlankPage(before: false), () => _pdf!.AddBlankPage()),
                    ]))),
                    RibbonPieces.Large("\ueaf3", "Páginas de\notro PDF", "Las pone después de la que se ve", () => AddPdfPages(atEnd: false)))),
            RibbonPieces.Tab("Páginas",
                RibbonPieces.Group("Página seleccionada",
                    RibbonPieces.Split(RibbonPieces.Large("\ue41a", "Girar", "Gira la página un cuarto de vuelta a la derecha", () => _pdf!.RotatePage()), "Elegir hacia dónde se gira la página", Gallery(menu => menu.Tiles(3,
                    [
                        new("A la izquierda", Sketches.Turned(-90), () => _pdf!.RotatePage(3)),
                        new("A la derecha", Sketches.Turned(90), () => _pdf!.RotatePage()),
                        new("Media vuelta", Sketches.Turned(180), () => _pdf!.RotatePage(2)),
                    ]))),
                    RibbonPieces.Column(
                        RibbonPieces.Small("\ue316", "Subir", "Pone la página antes de la anterior", () => _pdf!.MovePage(-1)),
                        RibbonPieces.Small("\ue313", "Bajar", "Pone la página después de la siguiente", () => _pdf!.MovePage(1)),
                        RibbonPieces.Small("\ue872", "Eliminar", "Quita la página; Ctrl+Z la devuelve", RemovePdfPage))),
                RibbonPieces.Group("Archivo",
                    RibbonPieces.Large("\ueb98", "Unir PDF", "Añade otro PDF al final de este", () => AddPdfPages(atEnd: true)),
                    RibbonPieces.Large("\ue0b6", "Extraer\npáginas", "Guarda algunas páginas en otro PDF", ExtractPdfPages))),
            RibbonPieces.Tab("Formulario",
                RibbonPieces.Group("Llenar",
                    RibbonPieces.Large("\ue890", "Llenar\ncampos", "Empieza por el primer campo; el tabulador lleva al siguiente", FillPdfForm),
                    Tool(PdfTool.Check, "\ue5ca", "Marca", "Pone una marca donde hagas clic, aunque el PDF no tenga casillas"),
                    RibbonPieces.Column(
                        RibbonPieces.Small("\ue262", "Texto", "Escribe donde hagas clic, aunque el PDF no tenga campos", () => _pdf!.SetTool(PdfTool.Text)),
                        RibbonPieces.Small("\ue5cd", "Limpiar todo", "Vacía todos los campos", () => _pdf!.ClearForm())))),
            RibbonPieces.Tab("Revisar",
                RibbonPieces.Group("Comentarios",
                    RibbonPieces.Large("\ue266", "Nuevo\ncomentario", "Comenta lo seleccionado o el sitio donde hagas clic (Ctrl+Alt+M)", NewComment),
                    RibbonPieces.Column(
                        RibbonPieces.Small("\ue408", "Anterior", "Ir al comentario anterior", () => GoToComment(-1)),
                        RibbonPieces.Small("\ue409", "Siguiente", "Ir al comentario siguiente", () => GoToComment(1)))),
                RibbonPieces.Group("Mostrar", _hideNotesButton)),
        ];
        var place = Ribbon.Items.IndexOf(ViewTab);
        foreach (var tab in _pdfTabs)
        {
            Ribbon.Items.Insert(place++, tab);
        }
    }

    private Button _editOriginalButton = null!;

    private void FillHighlighters(Gallery menu)
    {
        (string Name, string Rgb)[] colors = [("Amarillo", "FFE14D"), ("Verde", "9BE58B"), ("Azul", "9AD5FF"), ("Rosa", "FFB3D1"), ("Naranja", "FFC27A"), ("Violeta", "D3BBFF")];
        menu.Title("Color del resaltado");
        menu.Tiles(3, colors.Select(c => new Choice(c.Name, Sketches.ColoredText(null, c.Rgb), () =>
        {
            _pdf!.HighlightColor = c.Rgb;
            _pdf.SetTool(PdfTool.Highlight);
        }) { Chosen = _pdf?.HighlightColor == c.Rgb }));
    }

    private void FillPens(Gallery menu)
    {
        var (color, width) = _pdf is { } pdf ? (pdf.InkColor, pdf.InkWidth) : ("1D4ED8", 1.6);
        void Draw(string newColor, double newWidth)
        {
            (_pdf!.InkColor, _pdf.InkWidth) = (newColor, newWidth);
            _pdf.SetTool(PdfTool.Ink);
        }

        (string Name, double Width)[] widths = [("Fino", 0.9), ("Normal", 1.6), ("Grueso", 3.2)];
        (string Name, string Rgb)[] colors = [("Azul", "1D4ED8"), ("Negro", "111827"), ("Rojo", "C62828"), ("Verde", "1B7F4B"), ("Naranja", "D9640B"), ("Violeta", "6D3FC0")];
        menu.Title("Grosor");
        menu.Tiles(3, widths.Select(w => new Choice(w.Name, Sketches.Stroke(color, w.Width), () => Draw(color, w.Width)) { Chosen = Math.Abs(w.Width - width) < 0.01 }));
        menu.Title("Color");
        menu.Tiles(3, colors.Select(c => new Choice(c.Name, Sketches.Stroke(c.Rgb, width), () => Draw(c.Rgb, width)) { Chosen = c.Rgb == color }));
    }

    // ---- Abrir y cerrar ----

    /// <summary>Lee un PDF; las excepciones son las de no poder leerlo.</summary>
    private static PdfView ReadPdf(byte[] bytes, bool readOnly = false)
    {
        var pdf = PdfView.Open(bytes, out var locked, readOnly) ?? throw new InvalidDataException(locked ? "El PDF está protegido con contraseña." : "El PDF está dañado o no es un PDF.") { Source = "TeXSync" };
        pdf.KnowsWord = Spelling.Knows;
        return pdf;
    }

    /// <summary>Enseña un PDF en esta ventana.</summary>
    internal void ShowPdf(PdfView pdf, string? path, string name)
    {
        ClosePdf();
        CloseVersion();
        CloseSideFile();
        CloseSearch();
        if (SideContent == _history)
        {
            CloseSidePanel();
        }

        _file?.Dispose();
        (_file, _path, _name, _hasFile, _isBlank, _comments, _remakes) = (null, path, name, path is not null, false, [], null);
        if (path is not null)
        {
            Remember(path);
        }

        _pdf = pdf;
        Pages.Document = null;
        _saved = null;
        pdf.Author = Author;
        pdf.Changed += () =>
        {
            SyncRibbon();
            ShowStatus();
            SyncSidePanel();
        };
        pdf.ShownPageChanged += ShowStatus;
        pdf.ShownPageChanged += FollowIndex;
        pdf.ZoomChanged += ShowZoom;
        pdf.SearchChanged += ShowMatches;
        pdf.Said += text => Status.Text = text;
        pdf.ToolChanged += SyncPdfTools;
        pdf.NoteChosen += OpenComment;
        pdf.NoteAsked += quote =>
        {
            OpenSidePanel(_commentsPanel);
            _commentsPanel.StartDraft(quote.Length > 0 ? quote : $"Página {pdf.ShownPage}");
        };

        ShowScreen(Main);
        _pdfPane.Children.Clear();
        var strip = new PdfStrip(pdf) { Width = 168 };
        DockPanel.SetDock(strip, Dock.Left);
        pdf.ContextFlyout = AtPointer(Gallery(FillPdfMenu));
        strip.ContextFlyout = AtPointer(Gallery(menu => FillPdfPages(menu, pdf.ShownPage)));
        _pdfPane.Children.AddRange([strip, pdf]);
        ShowOriginalBanner();
        ArrangePdf();
        Ribbon.SelectedItem = pdf.HasForm ? _pdfTabs[3] : _pdfTabs[0];
        ShowStatus();
        SyncSidePanel();
        if (pdf.IsSigned)
        {
            Status.Text = "Este PDF está firmado: si lo cambias, la firma deja de valer.";
        }

        Dispatcher.UIThread.Post(() =>
        {
            pdf.Fit();
            pdf.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void ClosePdf()
    {
        if (_pdf is null)
        {
            return;
        }

        _pdf.Dispose();
        _pdf = null;
        _pdfPane.Children.Clear();
        Banner.IsVisible = false;
        ArrangePdf();
    }

    /// <summary>Con un PDF, su vista y su cinta; sin él, las del documento.</summary>
    private void ArrangePdf()
    {
        var pdf = _pdf is not null;
        Views.IsVisible = PreviewViewButton.IsVisible = FilesButton.IsVisible = HistoryButton.IsVisible = FileHistoryButton.IsVisible = !pdf;
        if (pdf)
        {
            CloseTexPdf();
            _sideKind = SideKind.Other;
            FillSideTabs();
            if (Views.Mode == ViewMode.Edit)
            {
                ArrangeViews();
            }

            Views.Mode = ViewMode.Edit;
        }

        ShowFiles();
        ReadIndex();
        SyncRibbonTabs();
        SyncSlideStrip();
        SyncRibbon();
        ShowZoom();
    }

    private void SyncPdfTools()
    {
        foreach (var (tool, button) in _pdfTools)
        {
            button.IsChecked = _pdf?.Tool == tool;
        }

        Status.Text = _pdf?.Tool switch
        {
            PdfTool.Highlight => "Arrastra sobre el texto para resaltarlo. Esc termina.",
            PdfTool.Note => "Haz clic donde va la nota. Esc termina.",
            PdfTool.Correct => "Haz clic en la línea que quieras corregir. Esc termina.",
            PdfTool.Text => "Haz clic donde va el texto.",
            PdfTool.Picture => "Arrastra donde va la imagen, o haz clic para ponerla de su tamaño.",
            PdfTool.Ink => "Dibuja sobre la página. Esc termina.",
            PdfTool.Check => "Haz clic donde va la marca. Esc termina.",
            _ => PdfStatus(),
        };
    }

    private string PdfStatus() => _pdf is not { } pdf ? string.Empty
        : $"Página {pdf.ShownPage} de {pdf.PageCount}   ·   {(_editOriginalButton.IsVisible ? "Trae su original" : "Sin original")}{(pdf.IsEdited ? "   ·   cambios sin guardar" : string.Empty)}";

    // ---- El aviso de arriba ----

    private void ShowBanner(string icon, string strong, string text, string button, Action action)
    {
        BannerIcon.Text = icon;
        BannerStrong.Text = strong;
        BannerText.Text = text;
        BannerButton.Content = button;
        _bannerAction = action;
        Rearrange(() => Banner.IsVisible = true);
    }

    private Action? _bannerAction;

    private void ShowOriginalBanner()
    {
        var has = _pdf?.Attachment(ProjectFile.Extension) is not null;
        _editOriginalButton.IsVisible = has;
        if (has)
        {
            ShowBanner("\uf1c3", "Este PDF trae su original. ", "Edítalo como en Word y el PDF se vuelve a crear.", "Editar el original", () => EditOriginal());
        }
        else
        {
            ShowBanner("\ue88e", string.Empty, "Puedes llenarlo, marcarlo y corregir líneas aquí. Para cambios grandes, trabaja en una copia.", "Rehacer como documento", () => _ = RemakeAsDocumentAsync());
        }
    }

    // ---- Guardar ----

    private async Task<bool> SavePdfAsync(bool elsewhere = false)
    {
        if (_pdf is not { } pdf)
        {
            return false;
        }

        IStorageFile? file = null;
        if (elsewhere || _path is null)
        {
            file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Guardar como", DefaultExtension = "pdf", SuggestedFileName = Path.GetFileNameWithoutExtension(_name), FileTypeChoices = [DocumentFile.PdfFiles] });
            if (file is null)
            {
                return false;
            }
        }

        var path = file is null ? _path : file.TryGetLocalPath();
        try
        {
            var bytes = PdfOriginal.AfterChanges(pdf);
            if (path is not null)
            {
                WriteWhole(path, bytes);
            }
            else
            {
                await using var stream = await file!.OpenWriteAsync();
                await stream.WriteAsync(bytes);
            }

            if (path is not null)
            {
                Remember(path);
            }

            (_path, _name, _hasFile) = (path, file?.Name ?? _name, true);
            pdf.MarkSaved();
            DeleteRecovery();
            ShowStatus();
            Status.Text = $"Guardado: {_name}";
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status.Text = $"No se pudo guardar: {FileErrors.Explain(exception, path)}";
            return false;
        }
    }

    /// <summary>Escribe un archivo entero al lado y lo cambia por el de antes: si algo falla, el de antes sigue ahí.</summary>
    private static void WriteWhole(string path, byte[] bytes)
    {
        var temporary = path + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    // ---- Los cambios grandes ----

    /// <summary>Abre el documento que el PDF lleva dentro, como proyecto; al guardarlo se vuelve a crear el PDF.</summary>
    internal MainWindow? EditOriginal()
    {
        if (_pdf?.Attachment(ProjectFile.Extension) is not { } original)
        {
            return null;
        }

        var name = PdfOriginal.NameOf(original.Name);
        var target = FreePath(Path.Combine(NewProject.Folder, name + ProjectFile.Extension));
        try
        {
            Directory.CreateDirectory(NewProject.Folder);
            File.WriteAllBytes(target, original.Content);
            if (OpenFile(target) is not { } window)
            {
                return null;
            }

            // Lo marcado o corregido en el PDF no está en el original: ese PDF no se pisa.
            var own = _path is not null && !_pdf.IsEdited && !_pdf.HasMarks && !_pdf.IsSigned && !PdfOriginal.IsOlder(original.Name);
            window._remakes = (own ? _path! : FreePath(_path ?? Path.ChangeExtension(target, DocumentFile.Pdf)), window.Pages.Document);
            window.ShowBanner("\uf1c3", "Es el original que venía dentro del PDF. ", $"Al guardar con Ctrl+S se vuelve a crear «{Path.GetFileName(window._remakes.Value.Path)}».", "Entendido", () => window.Banner.IsVisible = false);
            return window;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status.Text = $"No se pudo abrir el original: {FileErrors.Explain(exception, target)}";
            return null;
        }
    }

    /// <summary>La misma ruta o, si ya hay un archivo, con un número detrás.</summary>
    private static string FreePath(string path)
    {
        var free = path;
        for (var i = 2; File.Exists(free); i++)
        {
            free = Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)} ({i}){Path.GetExtension(path)}");
        }

        return free;
    }

    /// <summary>Vuelve a crear el PDF del que salió este documento, si cambió desde la última vez.</summary>
    private async Task RemakePdfAsync(Document document)
    {
        if (_remakes is not { } remakes || ReferenceEquals(remakes.Written, document))
        {
            return;
        }

        try
        {
            using var buffer = new MemoryStream();
            await PdfExport.WriteAsync(document, buffer, Path.GetFileNameWithoutExtension(remakes.Path));
            WriteWhole(remakes.Path, PdfOriginal.Into(buffer.ToArray(), document, Path.GetFileNameWithoutExtension(remakes.Path)));
            _remakes = (remakes.Path, document);
            Status.Text = $"Guardado, y se volvió a crear {Path.GetFileName(remakes.Path)}.";
            if (OpenWindows().FirstOrDefault(w => w._pdf is { IsEdited: false } && w._path is { } open && SamePath(open, remakes.Path)) is { } window)
            {
                var page = window._pdf!.ShownPage;
                window.ShowPdf(ReadPdf(await File.ReadAllBytesAsync(remakes.Path)), remakes.Path, window._name);
                window._pdf.GoToPage(page);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Status.Text = $"El documento quedó guardado, pero no se pudo volver a crear el PDF: {FileErrors.Explain(exception, remakes.Path)}";
        }
    }

    /// <summary>Las letras del PDF que el equipo no tiene y con cuáles se ven; <c>null</c> si las tiene todas.</summary>
    internal static string? MissingFonts(Document document)
    {
        var missing = document.Styles.FontSubstitutes.OrderBy(f => f.Key, StringComparer.CurrentCulture).ToList();
        return missing switch
        {
            [] => null,
            [var (own, other)] => $"El PDF usa {own}, que no está en este equipo: se ve con {other}, la que más se parece. Si instalas {own}, vuelve a abrirlo para verlo igual.",
            _ => $"Este equipo no tiene {missing.Count} letras del PDF y usa las que más se parecen: {string.Join(", ", missing.Take(3).Select(f => $"{f.Value} por {f.Key}"))}{(missing.Count > 3 ? "..." : string.Empty)}.",
        };
    }

    /// <summary>Lo que conviene saber de la copia: si salió de LaTeX, las letras que faltan y qué revisar.</summary>
    internal static string AboutCopy(Document document)
    {
        var made = document.Origin switch
        {
            { IsLatex: true, Drawings: 0 } => "El PDF se hizo con LaTeX. ",
            { IsLatex: true, Drawings: 1 } => "El PDF se hizo con LaTeX. Un dibujo suyo, como los de TikZ, queda como imagen. ",
            { IsLatex: true, Drawings: var count } => $"El PDF se hizo con LaTeX. Sus {count} dibujos, como los de TikZ, quedan como imágenes. ",
            _ => string.Empty,
        };
        return made + (MissingFonts(document) ?? "Revisa tablas y columnas. El PDF original no cambió.");
    }

    /// <summary>Abre en otra ventana una copia que se edita como cualquier documento. Deducirla puede tardar: se hace aparte.</summary>
    internal async Task<MainWindow?> RemakeAsDocumentAsync()
    {
        if (_pdf is not { } pdf)
        {
            return null;
        }

        Status.Text = "Rehaciendo el PDF como documento...";
        BannerButton.IsEnabled = false;
        try
        {
            var bytes = pdf.Save();
            var document = await Task.Run(() => DocumentFile.Load(bytes, DocumentFile.Pdf, null));
            var window = OpenWindow();
            window.Show(document, null, Path.GetFileNameWithoutExtension(_name) + " (copia)");
            window._saved = null; // Aún no está en ningún archivo.
            window.ShowBanner("\ue88e", "Esta es una copia. ", AboutCopy(document), "Entendido", () => window.Banner.IsVisible = false);
            window.ShowStatus();
            ShowStatus();
            return window;
        }
        catch (Exception exception) when (FileErrors.IsOpening(exception))
        {
            Status.Text = $"No se pudo rehacer: {FileErrors.ExplainOpening(exception)}";
            return null;
        }
        finally
        {
            BannerButton.IsEnabled = true;
        }
    }

    // ---- Lo que piden sus botones ----

    private async void PickPdfPicture()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Insertar imagen", FileTypeFilter = [ImageFiles] });
        if (files is not [var file, ..] || _pdf is not { } pdf)
        {
            return;
        }

        try
        {
            await using var stream = await file.OpenReadAsync();
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            if (!pdf.TakePicture(buffer.ToArray()))
            {
                Status.Text = $"No se pudo leer la imagen {file.Name}.";
            }
        }
        catch (Exception exception) when (FileErrors.IsOpening(exception))
        {
            Status.Text = $"No se pudo abrir {file.Name}: {FileErrors.ExplainOpening(exception)}";
        }
    }

    private async void AddPdfPages(bool atEnd)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = atEnd ? "PDF que se une al final" : "PDF del que se toman las páginas", FileTypeFilter = [DocumentFile.PdfFiles] });
        if (files is not [var file, ..] || _pdf is not { } pdf)
        {
            return;
        }

        try
        {
            await using var stream = await file.OpenReadAsync();
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            Status.Text = pdf.AddPages(buffer.ToArray(), atEnd) is { } added ? $"{(added == 1 ? "Se añadió una página" : $"Se añadieron {added} páginas")} de {file.Name}. Ctrl+Z lo deshace." : $"No se pudo abrir {file.Name}: está dañado o tiene contraseña.";
        }
        catch (Exception exception) when (FileErrors.IsOpening(exception))
        {
            Status.Text = $"No se pudo abrir {file.Name}: {FileErrors.ExplainOpening(exception)}";
        }
    }

    private void RemovePdfPage() => Status.Text = _pdf!.RemovePage() ? "Página eliminada. Ctrl+Z la devuelve." : "Es la única página del PDF: no se puede eliminar.";

    private void FillPdfForm()
    {
        if (!_pdf!.FillForm())
        {
            Status.Text = "Este PDF no tiene campos para llenar. Usa Texto y Marca para escribir encima.";
        }
    }

    private async void ExtractPdfPages()
    {
        if (_pdf is not { } pdf)
        {
            return;
        }

        var range = await Prompt.TextAsync(this, "Extraer páginas", $"Páginas del 1 al {pdf.PageCount}, por ejemplo 1-3, 5", pdf.ShownPage.ToString(System.Globalization.CultureInfo.CurrentCulture), "Extraer", text => PdfExport.ParsePages(text, pdf.PageCount) is not null, "Escribe páginas de este PDF, como 1-3, 5.");
        if (range is null || pdf.Extract([.. PdfExport.ParsePages(range, pdf.PageCount)!.Select(p => p + 1)]) is not { } bytes)
        {
            return;
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Guardar las páginas", DefaultExtension = "pdf", SuggestedFileName = $"{Path.GetFileNameWithoutExtension(_name)}, páginas {range}", FileTypeChoices = [DocumentFile.PdfFiles] });
        if (file is null)
        {
            return;
        }

        try
        {
            await using var stream = await file.OpenWriteAsync();
            await stream.WriteAsync(bytes);
            Status.Text = $"Se creó {file.Name}.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status.Text = $"No se pudo guardar: {FileErrors.Explain(exception, file.TryGetLocalPath())}";
        }
    }
}
