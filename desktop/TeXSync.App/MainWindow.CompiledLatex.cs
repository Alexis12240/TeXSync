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
            pane.ExternalImage.Source = null;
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
        pane.ExternalPdfControls.Visibility = VisibilityFor(pdf);
        pane.ExternalPdfScroll.Visibility = VisibilityFor(pdf);
        pane.ExternalShowPdf.Visibility = VisibilityFor(!pdf);
        pane.ExternalStatus.Text = pdf
            ? (compiledNotice.Length == 0 ? "PDF compilado" : compiledNotice)
            : "Esta fuente completa se muestra en el PDF compilado.";
        if (pdf)
        {
            RenderExternalPage(pane);
        }
    }

    private async void RenderExternalPage(DocumentPane pane)
    {
        if (compiledDocument is not { PageCount: > 0 } document)
        {
            pane.ExternalImage.Source = null;
            pane.ExternalPageLabel.Text = "";
            pane.ExternalPreviousPage.IsEnabled = pane.ExternalNextPage.IsEnabled = false;
            return;
        }
        var number = (uint)Math.Clamp(pane.ExternalPageNumber, 0, (int)document.PageCount - 1);
        pane.ExternalPageNumber = (int)number;
        var request = ++pane.ExternalPageRequest;
        pane.ExternalPageLabel.Text = $"Página {number + 1} de {document.PageCount}";
        pane.ExternalPreviousPage.IsEnabled = number > 0;
        pane.ExternalNextPage.IsEnabled = number + 1 < document.PageCount;
        try
        {
            using var page = document.GetPage(number);
            using var stream = new InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(stream, new PdfPageRenderOptions { DestinationWidth = 1250 });
            var bitmap = new BitmapImage();
            stream.Seek(0);
            await bitmap.SetSourceAsync(stream);
            if (!closed && pane.ExternalPageRequest == request && compiledDocument == document)
            {
                pane.ExternalImage.Source = bitmap;
            }
        }
        catch (Exception error) when (error is ObjectDisposedException or System.Runtime.InteropServices.COMException)
        {
            if (!closed && pane.ExternalPageRequest == request && compiledDocument == document)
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
