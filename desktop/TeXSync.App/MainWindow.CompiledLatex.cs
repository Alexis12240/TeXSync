using Microsoft.Graphics.Canvas;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.Storage.Pickers;
using TeXSync.Interop;
using TeXSync.App.Services.Pdf;
using TeXSync.Core.Models;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private bool externalLatex;
    private string? savedExternalSource;
    private string? externalResources;
    private bool compilingLatex;
    private bool allowLua;
    private bool needsLuaConsent;
    private readonly PdfDoubleBufferedDocumentService compiledPdfService = new();
    private PdfDoubleBufferedDocumentService.Snapshot? compiledPdf;
    private PdfDocument? compiledDocument => compiledPdf?.Document;
    private string? compiledSource;
    private string? attemptedSource;
    private (string Source, uint Line)? compiledSelection;
    private ILookup<uint, LatexSourcePosition> compiledPositions = Array.Empty<LatexSourcePosition>().ToLookup(point => point.Page);
    private string compiledNotice = "";
    private string? compiledLog;
    private int compilationGeneration;
    private readonly HashSet<string> failedAutomaticPackages = new(StringComparer.Ordinal);

    private void OnLinkLatexResources(object sender, RoutedEventArgs args) => _ = RunWindowAction(async () =>
    {
        var generation = compilationGeneration;
        var selection = await new FolderPicker(AppWindow.Id).PickSingleFolderAsync();
        if (!closed && selection is not null && externalLatex && generation == compilationGeneration)
        {
            externalResources = selection.Path;
            await CompileDraft();
        }
    });

    private static bool IsCompleteSource(string source) =>
        source.Contains(@"\documentclass", StringComparison.Ordinal) &&
        source.Contains(@"\begin{document}", StringComparison.Ordinal) &&
        source.Contains(@"\end{document}", StringComparison.Ordinal);

    private async Task CompileDraft(bool fastPreview = true)
    {
        if (latexDraft is not { } source || compilingLatex || preparingEngine || closed)
        {
            return;
        }
        var enteredSourceMode = !externalLatex;
        externalLatex = true;
        attemptedSource = source;
        compilingLatex = true;
        var generation = compilationGeneration;
        var resources = externalResources ?? projectPath;
        var luaEnabled = allowLua;
        try
        {
            if (enteredSourceMode)
            {
                RenderNavigation();
            }
            compiledNotice = "Compilando LaTeX…";
            foreach (var pane in panes)
            {
                if (enteredSourceMode)
                {
                    pane.PdfView.Visibility = Visibility.Collapsed;
                    RequestPdfPreview(pane);
                }
                UpdateCodeActions(pane);
                RefreshExternalPreview(pane);
            }
            var result = await CompileExternalAsync(source, resources, null, luaEnabled, fastPreview, generation);
            if (result is null || closed || generation != compilationGeneration || latexDraft != source)
            {
                return;
            }
            compiledNotice = result.Detail;
            compiledLog = result.Log;
            missingLatexPackage = result.PackageFile;
            needsLuaConsent = result.NeedsLuaConsent;
            compilationIssue = result.Pdf is null && (result.ErrorLine > 0 || result.PackageFile is not null)
                ? (source, result.ErrorLine, result.ErrorLine > 0 ? result.Detail : null, result.PackageFile) : null;
            ScheduleLatexReview();
            if (result.Pdf is { } bytes)
            {
                var session = document;
                var syncTask = Task.Run(() => LoadCompiledSync(session, result, source));
                PdfDoubleBufferedDocumentService.Snapshot? next = await compiledPdfService.OpenAsync(bytes, syncTask);
                try
                {
                    await Task.WhenAll(panes.Where(IsVisibleCompiledPdf)
                        .Select(pane => pane.CompiledPdfView.PrepareAsync(next)));
                    if (closed || generation != compilationGeneration || latexDraft != source)
                    {
                        return;
                    }
                    var previous = compiledPdf;
                    ClearCrossPanePdfHighlights();
                    compiledPdf = next;
                    next = null;
                    compiledSource = source;
                    compiledPositions = result.Positions.ToLookup(point => point.Page);
                    foreach (var pane in panes) RefreshExternalPreview(pane);
                    previous?.Dispose();
                    FileStatus.Text = result.Detail.Length == 0 ? "Documento LaTeX compilado." : result.Detail;
                    RenderNavigation();
                    UpdateFooter();
                }
                finally
                {
                    next?.Dispose();
                }
            }
            else
            {
                FileStatus.Text = result.Detail;
            }
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            if (!closed && generation == compilationGeneration && latexDraft == source)
            {
                compiledNotice = FileStatus.Text = error.Message;
            }
        }
        finally
        {
            compilingLatex = false;
            if (!closed)
            {
                RefreshEngineActions();
            }
            if (!closed && generation == compilationGeneration)
            {
                foreach (var pane in panes)
                {
                    UpdateCodeActions(pane);
                    RefreshExternalPreview(pane);
                }
            }
            if (!closed && latexDraft is not null && (generation != compilationGeneration || latexDraft != source))
            {
                latexSyncTimer?.Start();
            }
        }
    }

    private void RestoreExternalSource(string? source, string? resources = null, bool saved = true)
    {
        if (source is null)
        {
            return;
        }
        externalLatex = true;
        externalResources = resources;
        latexDraft = WithLf(source);
        savedExternalSource = saved ? latexDraft : null;
        SetViews(DocumentView.Latex, DocumentView.Pdf);
        ApplyLayout(LayoutMode.Split);
        ScheduleLatexSync();
        UpdateProjectStatus();
    }

    private void ClearExternalCompilation()
    {
        compilationGeneration++;
        externalLatex = false;
        savedExternalSource = externalResources = null;
        pdfFollowTimer?.Stop();
        pdfFollowTarget = null;
        var previous = compiledPdf;
        compiledPdf = null;
        compiledSource = attemptedSource = null;
        compilationIssue = null;
        externalSourcePath = null;
        compiledSelection = null;
        compiledPositions = Array.Empty<LatexSourcePosition>().ToLookup(point => point.Page);
        compiledNotice = "";
        compiledLog = null;
        missingLatexPackage = null;
        failedAutomaticPackages.Clear();
        allowLua = needsLuaConsent = false;
        foreach (var pane in panes)
        {
            pane.CompiledPdfView.Show(null);
            pane.CompiledPdfView.Visibility = Visibility.Collapsed;
            ClearSourceHighlight(pane);
            pane.ExternalPageNumber = 0;
            pane.ExternalDocument = null;
            pane.ExternalPages.ItemsSource = null;
            pane.ExternalSourceView.Visibility = Visibility.Collapsed;
        }
        previous?.Dispose();
    }

    private void RefreshExternalPreview(DocumentPane pane)
    {
        var pdf = externalLatex && !showExample && pane.View == DocumentView.Pdf;
        pane.CompiledPdfView.Visibility = VisibilityFor(pdf);
        pane.CompiledPdfView.Show(pdf ? compiledPdf : null);
        pane.CompiledPdfView.SetCompilationStatus(compiledNotice, compilingLatex,
            externalLatex && !preparingEngine && !fileOperation, settings.Editor.SyncTexEnabled, compiledLog);
        pane.ExternalSourceView.Visibility = VisibilityFor(externalLatex && !showExample &&
            pane.View is not (DocumentView.Latex or DocumentView.Pdf));
        if (pane.ExternalSourceView.Visibility != Visibility.Visible)
        {
            return;
        }
        RefreshEngineActions();
        if (pane.View == DocumentView.Word)
        {
            UpdateWordEditingActions(pane);
        }
        pane.ExternalPdfControls.Visibility = VisibilityFor(compiledDocument is not null);
        pane.ExternalPdfScroll.Visibility = VisibilityFor(compiledDocument is not null);
        pane.ExternalStatus.Text = $"Maquetación LaTeX. {compiledNotice}".TrimEnd();
        if (pane.ExternalDocument != compiledDocument)
        {
            var scroll = pane.ExternalPdfScroll;
            var previousOffset = scroll.VerticalOffset;
            var replacement = compiledDocument;
            pane.ExternalDocument = compiledDocument;
            pane.ExternalPages.ItemsSource = compiledDocument is { } document
                ? Enumerable.Range(0, (int)document.PageCount).ToArray() : null;
            SizeExternalPages(pane);
            if (replacement is not null && previousOffset > 0)
            {
                pane.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    if (pane.ExternalDocument == replacement)
                    {
                        scroll.ChangeView(null, previousOffset, null, disableAnimation: true);
                    }
                });
            }
        }
        TrackExternalScroll(pane);
    }

    private (string Source, uint Line)? CompiledLocation(DocumentPane pane, Image image, Windows.Foundation.Point point)
    {
        if (compiledSource is not { } source || source != latexDraft ||
            pane.ExternalDocument is not { } pdf || !pane.ExternalImages.TryGetValue(image, out var page))
        {
            return null;
        }
        using var sheet = pdf.GetPage((uint)page);
        var size = sheet.Size;
        var scale = Math.Min(image.ActualWidth / size.Width, image.ActualHeight / size.Height);
        if (!double.IsFinite(scale) || scale <= 0)
        {
            return null;
        }
        var x = (point.X - (image.ActualWidth - size.Width * scale) / 2) / scale;
        var y = (point.Y - (image.ActualHeight - size.Height * scale) / 2) / scale;
        var candidates = compiledPositions[(uint)page].Where(position => Math.Abs(position.Y - y) <= 25);
        var closest = candidates.DefaultIfEmpty().MinBy(position => Math.Abs(position.X - x) + 5 * Math.Abs(position.Y - y));
        return closest.Line > 0 && Math.Abs(closest.X - x) < 110 ? (source, closest.Line) : null;
    }

    private void EditCompiledProse(DocumentPane pane, Grid page, Image image, Windows.Foundation.Point click,
        (string Source, uint Line) target)
    {
        if (!directPreviewEditing || fileOperation || compilingLatex || finishPreviewEdit is not null ||
            pane.ExternalDocument is not { } pdf || !pane.ExternalImages.TryGetValue(image, out var number) ||
            SourceLineRange(target.Source, target.Line) is not { } range)
        {
            return;
        }

        var original = target.Source.Substring(range.Start, range.Length).Trim();
        try
        {
            // Ask the same source operation that will write the text whether this is a prose line.
            document.UpdateLatexProse(target.Source, target.Line, original);
        }
        catch (InvalidOperationException error)
        {
            FileStatus.Text = error.Message;
            return;
        }

        using var sheet = pdf.GetPage((uint)number);
        var size = sheet.Size;
        var points = compiledPositions[(uint)number];
        var scale = Math.Min(image.ActualWidth / size.Width, image.ActualHeight / size.Height);
        var pageTop = (image.ActualHeight - size.Height * scale) / 2;
        var clickY = (click.Y - pageTop) / scale;
        var line = points.Where(p => p.Line == target.Line).MinBy(p => Math.Abs(p.Y - clickY));
        var row = points.Where(p => Math.Abs(p.Y - line.Y) < 1).ToArray();
        if (row.Length == 0)
        {
            return;
        }
        var left = row.Min(p => p.X);
        var right = row.Max(p => p.X);
        var spacing = points.Select(p => Math.Abs(p.Y - line.Y)).Where(delta => delta is >= 10 and <= 38)
            .DefaultIfEmpty(17.6f).Min();
        var fontSize = spacing / 1.2;
        var field = PreviewTextField(original, fontSize * scale, "Texto editable de la página");
        ToolTipService.SetToolTip(field, null);
        var white = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White);
        field.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Black);
        field.Background = white;
        field.Resources["TextControlBackgroundFocused"] = white;
        field.Resources["TextControlBackgroundPointerOver"] = white;
        field.RequestedTheme = ElementTheme.Light;
        field.FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cambria");
        field.Padding = new Thickness(0);
        field.TextWrapping = TextWrapping.NoWrap;
        field.MaxLength = 1024;
        var overlay = new Canvas { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        SizeChangedEventHandler resize = (_, _) => PlaceField();
        PlaceField();
        image.SizeChanged += resize;

        var written = target.Source;
        var pageLeft = (image.ActualWidth - size.Width * scale) / 2;
        var position = Math.Clamp(((click.X - pageLeft) / scale - left) / Math.Max(right - left, 1), 0, 1);
        latexSyncTimer?.Stop();
        StartPreviewEdit(pane, field, original, () =>
        {
            image.SizeChanged -= resize;
            page.Children.Remove(overlay);
        }, value =>
        {
            if (latexDraft != written)
            {
                throw new InvalidOperationException("El código cambió. Vuelve a seleccionar la línea.");
            }
            var updated = value == original ? target.Source : document.UpdateLatexProse(target.Source, target.Line, value);
            if (updated != written)
            {
                UpdateExternalDraft(written, updated, "", inlineEdit: true);
                written = updated;
                compiledSelection = (updated, target.Line);
            }
            return updated;
        }, (int)Math.Round(original.Length * position), linkSelection: () => HighlightSourceLine(written, target.Line),
            finishCompiledEdit: () =>
            {
                if (written != target.Source)
                {
                    RememberCode(codeUndo, target.Source);
                    codeRedo.Clear();
                    ScheduleLatexReview();
                    ScheduleLatexSync();
                }
            });
        overlay.Children.Add(field);
        page.Children.Add(overlay);

        void PlaceField()
        {
            var currentScale = Math.Min(image.ActualWidth / size.Width, image.ActualHeight / size.Height);
            // Image layout can center its raster inside the page grid, especially for non-A4 papers.
            var offset = image.TransformToVisual(page).TransformPoint(new Windows.Foundation.Point());
            var originX = offset.X + (image.ActualWidth - size.Width * currentScale) / 2;
            var originY = offset.Y + (image.ActualHeight - size.Height * currentScale) / 2;
            var available = Math.Max(size.Width - left - Math.Min(left, 64), right - left + 4);
            field.FontSize = Math.Max(2, fontSize * currentScale);
            field.Width = Math.Max(16, available * currentScale);
            field.Height = Math.Max(8, fontSize * 1.23 * currentScale);
            Canvas.SetLeft(field, originX + left * currentScale - 1);
            Canvas.SetTop(field, originY + (line.Y - fontSize) * currentScale);
        }
    }

    private void SizeExternalPages(DocumentPane pane)
    {
        foreach (var image in pane.ExternalImages.Keys)
        {
            SizeExternalPage(pane, image);
        }
    }

    private void SizeExternalPage(DocumentPane pane, Image image)
    {
        var width = Math.Clamp(pane.ExternalPdfScroll.ActualWidth - 28, 120, 850);
        pane.ExternalPageHeight = width * 1.414;
        image.Width = width;
        image.Height = pane.ExternalPageHeight;
    }

    private void TrackExternalScroll(DocumentPane pane)
    {
        if (pane.ExternalDocument is not { PageCount: > 0 } document)
        {
            return;
        }
        var scroll = pane.ExternalPdfScroll;
        var stride = (pane.ExternalPageHeight + 12) * scroll.ZoomFactor;
        var page = (int)Math.Clamp(Math.Floor((scroll.VerticalOffset + scroll.ViewportHeight * .35) / stride),
            0, document.PageCount - 1);
        pane.ExternalPageNumber = page;
        pane.ExternalPageLabel.Text = $"Página {page + 1} de {document.PageCount}";
        pane.ExternalPreviousPage.IsEnabled = page > 0;
        pane.ExternalNextPage.IsEnabled = page + 1 < document.PageCount;
    }

    private void MoveExternalPage(DocumentPane pane, int direction)
    {
        var scroll = pane.ExternalPdfScroll;
        var stride = (pane.ExternalPageHeight + 12) * scroll.ZoomFactor;
        scroll.ChangeView(null, (pane.ExternalPageNumber + direction) * stride, null, disableAnimation: true);
    }

    private async Task LoadExternalPageAsync(DocumentPane pane, Image image, int number)
    {
        if (pane.ExternalDocument is not { } document)
        {
            return;
        }
        var paper = paperBackground.Color;
        var foreground = paperInk.Color;
        try
        {
            using var page = document.GetPage((uint)number);
            using var stream = new InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(stream, new PdfPageRenderOptions { DestinationWidth = 1250 });
            var bitmap = new BitmapImage();
            stream.Seek(0);
            if (darkTheme && !keepWhitePaper)
            {
                using var tinted = new InMemoryRandomAccessStream();
                using var canvasImage = await CanvasBitmap.LoadAsync(CanvasDevice.GetSharedDevice(), stream);
                var colors = canvasImage.GetPixelColors();
                await Task.Run(() =>
                {
                    for (var index = 0; index < colors.Length; index++)
                    {
                        var color = colors[index];
                        var max = Math.Max(color.R, Math.Max(color.G, color.B));
                        var min = Math.Min(color.R, Math.Min(color.G, color.B));
                        var neutrality = Math.Clamp((44 - (max - min)) / 44f, 0, 1);
                        var brightness = (color.R * .2126f + color.G * .7152f + color.B * .0722f) / 255f;
                        byte Tint(byte original, byte ink, byte sheet) =>
                            (byte)Math.Clamp(original + neutrality * (ink + brightness * (sheet - ink) - original), 0, 255);
                        colors[index] = Windows.UI.Color.FromArgb(color.A, Tint(color.R, foreground.R, paper.R),
                            Tint(color.G, foreground.G, paper.G), Tint(color.B, foreground.B, paper.B));
                    }
                });
                canvasImage.SetPixelColors(colors);
                await canvasImage.SaveAsync(tinted, CanvasBitmapFileFormat.Png);
                tinted.Seek(0);
                await bitmap.SetSourceAsync(tinted);
            }
            else
            {
                await bitmap.SetSourceAsync(stream);
            }
            if (!closed && pane.ExternalDocument == document && paper == paperBackground.Color &&
                foreground == paperInk.Color &&
                pane.ExternalImages.TryGetValue(image, out var current) && current == number)
            {
                image.Source = bitmap;
            }
        }
        catch (Exception error) when (error is ObjectDisposedException or System.Runtime.InteropServices.COMException)
        {
            if (!closed && pane.ExternalDocument == document)
            {
                pane.ExternalStatus.Text = error.Message;
            }
        }
    }

    private async Task<LatexCompilation?> CompileExternalAsync(string source, string? resources, string? output,
        bool luaEnabled, bool fastPreview, int generation)
    {
        var defaultEngine = settings.Latex.DefaultEngine switch
        {
            LatexEngine.PdfLatex => "pdflatex",
            LatexEngine.XeLatex => "xelatex",
            LatexEngine.LuaLatex => "lualatex",
            _ => throw new InvalidOperationException("Motor LaTeX no compatible."),
        };
        var disableSyncTex = !settings.Editor.SyncTexEnabled;
        var allowDefaultLua = settings.Latex.LuaLatexConsentGranted;
        var sourceFile = LatexSourceFile();
        var installedThisRun = new HashSet<string>(StringComparer.Ordinal);
        while (!closed && compilationGeneration == generation && latexDraft == source)
        {
            var result = await Task.Run(() =>
            {
                using var engine = new DocumentSession();
                return engine.CompileLatexSource(source, resources, output, luaEnabled, fastPreview,
                    defaultEngine, disableSyncTex, allowDefaultLua, sourceFile);
            });
            if (closed || compilationGeneration != generation || latexDraft != source)
            {
                return null;
            }
            if (!result.AutoPreparePackage || result.PackageFile is not { } package || failedAutomaticPackages.Contains(package) ||
                detectedDistribution is not { HasPackageManager: true } distribution)
            {
                return result;
            }
            if (!installedThisRun.Add(package))
            {
                failedAutomaticPackages.Add(package);
                return result;
            }

            compiledNotice = FileStatus.Text = $"Preparando el paquete LaTeX para {package}…";
            if (output is null)
            {
                foreach (var pane in panes)
                {
                    RefreshExternalPreview(pane);
                }
            }
            try
            {
                await distributions.InstallMissingFileAsync(distribution, package);
            }
            catch (Exception error)
            {
                failedAutomaticPackages.Add(package);
                return result with { Detail = $"{result.Detail} {error.Message}" };
            }
        }
        return null;
    }

    private async Task ExportCompiledLatex()
    {
        if (latexDraft is not { } source)
        {
            return;
        }
        var resources = externalResources ?? projectPath;
        var luaEnabled = allowLua;
        var picker = new FileSavePicker(AppWindow.Id) { SuggestedFileName = SuggestedName(".pdf") };
        picker.FileTypeChoices.Add("Documento PDF", [".pdf"]);
        var selected = await picker.PickSaveFileAsync();
        if (closed || selected is null)
        {
            return;
        }
        var result = await CompileExternalAsync(source, resources, selected.Path, luaEnabled, fastPreview: false,
            compilationGeneration);
        if (!closed && result is not null)
        {
            FileStatus.Text = result.Pdf is null ? result.Detail : "PDF compilado exportado.";
        }
    }
}
