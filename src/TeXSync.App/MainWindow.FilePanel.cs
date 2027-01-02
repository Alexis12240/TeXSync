using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>
/// El panel Archivo: ocupa la ventana, con las órdenes a la izquierda y el documento, sus copias en otros formatos y su
/// primera página a la derecha. Cualquier orden vuelve antes al documento, donde se ve su resultado; Esc también.
/// </summary>
public sealed partial class MainWindow
{
    private void BuildFilePanel()
    {
        FileButton.Click += (_, _) => OpenFilePanel();
        BackButton.Click += (_, _) => CloseFilePanel();
        OpenButton.Click += (_, _) => FromFilePanel(() => OnOpen(null, new RoutedEventArgs()));
        SaveButton.Click += (_, _) => FromFilePanel(() => _ = SaveAsync());
        SaveAsButton.Click += (_, _) => FromFilePanel(() => _ = SaveAsAsync());
        PrintButton.Click += (_, _) => FromFilePanel(Print);
        ConvertKindButton.Click += (_, _) => FromFilePanel(ConvertKind);
        SaveTemplateButton.Click += (_, _) => FromFilePanel(SaveAsTemplate);
        ExportPdfButton.Click += (_, _) => FromFilePanel(ExportPdf);
        ExportWordButton.Click += (_, _) => FromFilePanel(() => ExportCopy(DocumentFile.Word));
        ExportSlidesButton.Click += (_, _) => FromFilePanel(() => ExportCopy(DocumentFile.PowerPoint));
        ExportOtherButton.Click += (_, _) => FromFilePanel(() => ExportCopy(string.Empty));
        ExportLatexButton.Click += (_, _) => FromFilePanel(() => ExportCopy(DocumentFile.Latex));
        SaveNowButton.Click += async (_, _) =>
        {
            // Sin salir de aquí: se ve cómo pasa a guardado.
            await SaveAsync();
            ShowFileCard();
        };
        GoHomeButton.Click += (_, _) => ShowHome();
        NewButton.Click += (_, _) => FromFilePanel(ShowNewProject);
        FileContent.SizeChanged += (_, e) =>
        {
            FilePageCard.IsVisible = e.NewSize.Width >= 760;
            ExportCards.Columns = e.NewSize.Width >= 480 ? 2 : 1;
        };
        FileArea.LayoutUpdated += (_, _) => PlaceFileMark();

        // Esc vuelve; un atajo de la ventana, como Ctrl+S, también, para que se vea lo que hizo.
        FilePanel.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                CloseFilePanel();
                e.Handled = true;
            }
            else if (KeyBindings.Any(b => b.Gesture?.Matches(e) == true))
            {
                CloseFilePanel();
            }
        };
    }

    /// <summary>El nombre de la app solo se ve si cabe entero abajo sin acercarse a nada: ni al documento ni a su página.</summary>
    private void PlaceFileMark()
    {
        if (!FilePanel.IsVisible || FileArea.Bounds is not { Width: > 0 } area)
        {
            return;
        }

        const double apart = 40;
        FileMark.Size = Math.Clamp(area.Width * 0.055, 56, 92);
        var width = FileMark.Size * 3.6;
        var place = new Rect(area.Width - FileMark.Margin.Right - width, area.Height - FileMark.Margin.Bottom - (FileMark.Size * 1.3), width, FileMark.Size * 1.3).Inflate(apart);
        FileMark.IsVisible = FileScroll.Extent.Height <= FileScroll.Viewport.Height + 0.5
            && new Control[] { FileMain, FilePageCard }.All(c => !c.IsVisible || c.TranslatePoint(default, FileArea) is not { } corner || !new Rect(corner, c.Bounds.Size).Intersects(place));
    }

    /// <summary>Abre el panel; con <paramref name="export"/>, con el foco ya en los formatos para exportar.</summary>
    internal async void OpenFilePanel(bool export = false)
    {
        FlushCode();
        ShowFileCard();
        ShowFilePage();
        var fromDocument = Main.IsVisible && !Home.IsVisible;
        ShowScreen(FilePanel);
        FileScroll.Offset = default;
        FilePanel.Focus();
        _ = Recall(FilePanel);
        var entering = Motion.EnterAsync(FilePanel, -Motion.Far * 2, 0, Motion.Panel);
        await (fromDocument ? CrossAsync(Main, FilePanel, entering) : entering);

        // El marco del foco se dibuja donde está el botón al recibirlo: por eso, al terminar de entrar.
        if (FilePanel.IsFocused)
        {
            (export ? ExportWordButton : BackButton).Focus();
        }
    }

    internal void CloseFilePanel()
    {
        ShowScreen(Main);
        FocusText();
    }

    /// <summary>Enseña una de las tres pantallas de la ventana: el documento, el panel Archivo o el inicio.</summary>
    internal void ShowScreen(Control screen)
    {
        if (screen == Main && Home.IsVisible && IsVisible && Motion.Enabled)
        {
            LiftCurtain();
        }
        else if (screen != Main)
        {
            Curtain.IsVisible = Veil.IsVisible = false;
            DropGhost();
        }

        // Archivo se va por donde vino, con el documento ya debajo.
        var file = screen == Main && FilePanel.IsVisible && IsVisible && Motion.Enabled ? Photo(FilePanel) : null;
        foreach (var one in new Control[] { Main, FilePanel, Home })
        {
            one.IsVisible = one == screen;
        }

        if (file is not null)
        {
            Leave(FilePanel, file, new Rect(FilePanel.Bounds.Size), new Vector(-Motion.Far * 2, 0), fades: true, Motion.Menu, over: FilePanel);
        }

        CaptionButtons.Classes.Set("onCard", screen == FilePanel);
        if (screen != Home)
        {
            Home.Uncover();
        }
    }

    /// <summary>
    /// El inicio se deshace sobre el documento y su curva termina de subir. Queda una foto suya delante hasta que el documento,
    /// debajo, está dibujado: así no se ve a medias.
    /// </summary>
    private void LiftCurtain()
    {
        DropGhost();
        var covered = Home.IsCovered;
        Curtain.Place(Home.Dome.Now);
        Curtain.IsVisible = true;
        Veil.IsVisible = !covered;
        if (Home.Front.Bounds is { Width: >= 1, Height: >= 1 })
        {
            // Sin fondo detrás, las letras afinadas por subpíxel saldrían con el borde negro.
            TextOptions.SetTextRenderingMode(Home.Front, TextRenderingMode.Antialias);
            var picture = new Snapshot(Home.Front, RenderScaling);
            TextOptions.SetTextRenderingMode(Home.Front, TextRenderingMode.Unspecified);
            Ghost.Source = picture;
            Ghost.IsVisible = true;
            Motion.Show(Ghost);
        }

        // El documento queda debajo de la curva: sin guardar su imagen, la cinta entera se dibujaría otra vez en cada cuadro.
        Motion.Hold(Main);
        var turn = ++_curtain;
        Motion.WhenDrawn(this, async () =>
        {
            if (turn != _curtain || !Main.IsVisible)
            {
                Motion.Release(Main);
                return;
            }

            FrameLog.Moment("documento a la vista");
            DispatcherTimer.RunOnce(() => Motion.Release(Main), TimeSpan.FromMilliseconds(900));
            Curtain.MoveTo(Dome.Pose.Away, covered ? 760 : 700, (1, () => Curtain.IsVisible = false));
            _ = Motion.LeaveAsync(Veil, 0, 260);
            await Motion.LeaveAsync(Ghost, -22, 240);
            if (turn == _curtain)
            {
                Veil.IsVisible = false;
                DropGhost();
            }
        });
    }

    private int _curtain;

    private void DropGhost()
    {
        _curtain++;
        Ghost.IsVisible = false;
        (Ghost.Source as IDisposable)?.Dispose();
        Ghost.Source = null;
    }

    /// <summary>La primera página del documento, que se maqueta sin hacer esperar al panel.</summary>
    private async void ShowFilePage()
    {
        FilePage.Sheet = null;
        FilePageText.Text = null;
        if (_pdf is { } pdf)
        {
            FilePage.Sheet = PrintPages.Of(pdf).Arrange([0], 1)[0];
            FilePageText.Text = pdf.PageCount == 1 ? "1 página" : $"{pdf.PageCount} páginas";
        }
        else if (Pages.Document is { } document)
        {
            var preview = await Task.Run(() => FilePreview.Of(document));
            if (ReferenceEquals(document, Pages.Document) && preview.Sheets.Count > 0)
            {
                FilePage.Sheet = preview.Sheets[0];
                FilePageText.Text = $"{preview.Detail}, {_words} {(_words == 1 ? "palabra" : "palabras")}";
            }
        }
    }

    private void FromFilePanel(Action action)
    {
        CloseFilePanel();
        action();
    }

    /// <summary>El documento abierto: su formato, su carpeta y si lo que se ve está en el disco.</summary>
    private void ShowFileCard()
    {
        var format = FileSheets.FormatOf(_name, Pages.Document);
        FileTitle.Text = Path.GetFileNameWithoutExtension(_name);
        FileNameText.Text = _name;
        FileSheets.Set(FileSheet, FileSheetText, format);
        FileFolderText.Text = _path is null ? "Todavía no tiene archivo" : Path.GetFullPath(_path);
        FilePlaces.IsVisible = _path is not null;
        FileStateText.Text = !_hasFile ? "Sin guardar"
            : _path is not null && !File.Exists(_path) ? "El archivo ya no está en esa carpeta"
            : Edited ? "Tiene cambios sin guardar"
            : _path is null ? "Guardado"
            : $"Guardado. Última modificación: {File.GetLastWriteTime(_path).ToString("d MMM yyyy, H:mm", CultureInfo.GetCultureInfo("es"))}";

        var article = Pages.Document?.Kind != DocumentKind.Presentation;
        ConvertKindLabel.Text = article ? "Convertir en presentación" : "Convertir en artículo";
        ConvertKindDetail.Text = article
            ? "Abre una copia con una diapositiva por sección"
            : "Abre una copia en texto seguido, con los títulos de las diapositivas como secciones";
        ConvertKindIcon.Text = article ? "\ue41b" : "\ue873";
        SaveNowButton.IsVisible = HasContent && !IsOnDisk;
        ExportPdfButton.IsVisible = ThisDocument.IsVisible = _pdf is null;
        SaveButton.IsEnabled = SaveAsButton.IsEnabled = PrintButton.IsEnabled = ExportCards.IsEnabled = ConvertKindButton.IsEnabled = SaveTemplateButton.IsEnabled = HasContent;
    }

    /// <summary>El documento abierto o, de un PDF, el original que lleva o el que se deduce de sus páginas.</summary>
    private async Task<Document?> DocumentToExportAsync()
    {
        if (_pdf is not { } pdf)
        {
            return Pages.Document;
        }

        Status.Text = "Leyendo el PDF...";
        try
        {
            var bytes = pdf.Save();
            return await Task.Run(() => PdfOriginal.Of(pdf) ?? DocumentFile.Load(bytes, DocumentFile.Pdf, null));
        }
        catch (Exception exception) when (FileErrors.IsOpening(exception))
        {
            Status.Text = $"No se pudo exportar: {FileErrors.ExplainOpening(exception)}";
            return null;
        }
    }

    /// <summary>Guarda una copia del documento entre las plantillas de Proyecto nuevo.</summary>
    private async void SaveAsTemplate()
    {
        FlushCode();
        if (Pages.Document is not { } document || await NewProjectView.AskNameAsync(this, Path.GetFileNameWithoutExtension(_name)) is not { } name)
        {
            return;
        }

        try
        {
            await FinishDrawingsAsync(document);
            MyTemplates.Add(document, name, DocumentFile.FormatOf(_name, document));
            Status.Text = $"«{name}» ya está entre tus plantillas, en Proyecto nuevo.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status.Text = $"No se pudo guardar la plantilla: {FileErrors.Explain(exception)}";
        }
    }

    /// <summary>
    /// Escribe una copia en Word, PowerPoint o LaTeX. A diferencia de Guardar como, el documento abierto sigue siendo el
    /// mismo, con su archivo y sus cambios pendientes.
    /// </summary>
    /// <param name="format">Vacío, uno de los formatos sin páginas, a elegir al guardar.</param>
    private async void ExportCopy(string format)
    {
        if (await DocumentToExportAsync() is not { } document)
        {
            return;
        }

        var types = format.Length == 0 ? DocumentFile.LightTypes : [.. DocumentFile.SaveTypes(format, document).Take(1)];
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Exportar una copia",
            DefaultExtension = format.Length == 0 ? "md" : DocumentFile.ExtensionFor(format, document)[1..],
            SuggestedFileName = Path.GetFileNameWithoutExtension(_name) + (format == DocumentFile.FormatOf(_name, document) ? " (copia)" : string.Empty),
            FileTypeChoices = types,
        });
        if (file is null)
        {
            return;
        }

        var path = file.TryGetLocalPath();
        if (DocumentFile.IsTemplate(file.Name))
        {
            Status.Text = "No se exportó: TeXSync no cambia plantillas. Elige otro nombre.";
            return;
        }

        if (path is not null && _path is not null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(_path), StringComparison.OrdinalIgnoreCase))
        {
            Status.Text = "No se exportó: ese es el archivo abierto. Para cambiarlo, usa Guardar (Ctrl+S).";
            return;
        }

        try
        {
            await FinishDrawingsAsync(document);
            System.Collections.Immutable.ImmutableArray<string> warnings;
            if (path is not null)
            {
                warnings = DocumentFile.Save(document, path);
            }
            else
            {
                await using var stream = await file.OpenWriteAsync();
                warnings = DocumentFile.Save(document, stream, file.Name);
            }

            Status.Text = $"Exportado a {file.Name}" + (warnings.IsEmpty ? "." : $"   ·   Avisos: {string.Join("; ", warnings)}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status.Text = $"No se pudo exportar: {FileErrors.Explain(exception, path)}";
        }
    }
}
