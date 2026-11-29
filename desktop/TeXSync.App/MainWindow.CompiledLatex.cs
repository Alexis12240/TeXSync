using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.Storage.Pickers;
using TeXSync.Interop;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private bool externalLatex;
    private string? savedExternalSource;
    private string? externalResources;
    private bool compilingLatex;
    private PdfDocument? compiledDocument;
    private InMemoryRandomAccessStream? compiledStream;
    private string? compiledSource;
    private string compiledNotice = "";
    private int compilationGeneration;

    private static bool IsCompleteSource(string source) =>
        source.Contains(@"\documentclass", StringComparison.Ordinal) &&
        source.Contains(@"\begin{document}", StringComparison.Ordinal) &&
        source.Contains(@"\end{document}", StringComparison.Ordinal);

    private async Task CompileDraft()
    {
        if (latexDraft is not { } source || compilingLatex || closed)
        {
            return;
        }
        externalLatex = true;
        compilingLatex = true;
        var generation = compilationGeneration;
        var resources = externalResources ?? projectPath;
        compiledNotice = "Compilando LaTeX…";
        foreach (var pane in panes)
        {
            UpdateCodeActions(pane);
            RefreshExternalPreview(pane);
        }
        try
        {
            var result = await Task.Run(() =>
            {
                using var engine = new DocumentSession();
                return engine.CompileLatexSource(source, resources);
            });
            if (closed || generation != compilationGeneration || latexDraft != source)
            {
                return;
            }
            compiledNotice = result.Detail;
            if (result.Pdf is { } bytes)
            {
                var stream = new InMemoryRandomAccessStream();
                try
                {
                    using var writer = new DataWriter(stream);
                    writer.WriteBytes(bytes);
                    await writer.StoreAsync();
                    writer.DetachStream();
                    stream.Seek(0);
                    var rendered = await PdfDocument.LoadFromStreamAsync(stream);
                    if (closed || generation != compilationGeneration || latexDraft != source)
                    {
                        return;
                    }
                    compiledDocument = rendered;
                    compiledStream?.Dispose();
                    compiledStream = stream;
                    stream = null;
                    compiledSource = source;
                    compiledNotice = result.Detail;
                    FileStatus.Text = result.Detail.Length == 0 ? "Documento LaTeX compilado." : result.Detail;
                }
                finally
                {
                    stream?.Dispose();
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
        compiledDocument = null;
        compiledStream?.Dispose();
        compiledStream = null;
        compiledSource = null;
        compiledNotice = "";
        foreach (var pane in panes)
        {
            pane.ExternalPageNumber = 0;
            pane.ExternalDocument = null;
            pane.ExternalPages.ItemsSource = null;
            pane.ExternalSourceView.Visibility = Visibility.Collapsed;
        }
    }

    private void RefreshExternalPreview(DocumentPane pane)
    {
        pane.ExternalSourceView.Visibility = VisibilityFor(externalLatex && !showExample && pane.View != DocumentView.Latex);
        if (pane.ExternalSourceView.Visibility != Visibility.Visible)
        {
            return;
        }
        var pdf = pane.View == DocumentView.Pdf;
        pane.ExternalPdfControls.Visibility = VisibilityFor(compiledDocument is not null);
        pane.ExternalPdfScroll.Visibility = VisibilityFor(compiledDocument is not null);
        pane.ExternalShowPdf.Visibility = VisibilityFor(!pdf);
        pane.ExternalStatus.Text = pdf
            ? (compiledNotice.Length == 0 ? "PDF compilado" : compiledNotice)
            : $"Vista de lectura del LaTeX compilado. {compiledNotice}".TrimEnd();
        if (pane.ExternalDocument != compiledDocument)
        {
            pane.ExternalDocument = compiledDocument;
            pane.ExternalPages.ItemsSource = compiledDocument is { } document
                ? Enumerable.Range(0, (int)document.PageCount).ToArray() : null;
            SizeExternalPages(pane);
        }
        TrackExternalScroll(pane);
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

    private async void LoadExternalPage(DocumentPane pane, Image image, int number)
    {
        if (pane.ExternalDocument is not { } document)
        {
            return;
        }
        try
        {
            using var page = document.GetPage((uint)number);
            using var stream = new InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(stream, new PdfPageRenderOptions { DestinationWidth = 1250 });
            var bitmap = new BitmapImage();
            stream.Seek(0);
            await bitmap.SetSourceAsync(stream);
            if (!closed && pane.ExternalDocument == document &&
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

    private async Task ExportCompiledLatex()
    {
        if (latexDraft is not { } source)
        {
            return;
        }
        var resources = externalResources ?? projectPath;
        var picker = new FileSavePicker(AppWindow.Id) { SuggestedFileName = SuggestedName(".pdf") };
        picker.FileTypeChoices.Add("Documento PDF", [".pdf"]);
        var selected = await picker.PickSaveFileAsync();
        if (closed || selected is null)
        {
            return;
        }
        var result = await Task.Run(() =>
        {
            using var engine = new DocumentSession();
            return engine.CompileLatexSource(source, resources, selected.Path);
        });
        if (!closed)
        {
            FileStatus.Text = result.Pdf is null ? result.Detail : "PDF compilado exportado.";
        }
    }
}
