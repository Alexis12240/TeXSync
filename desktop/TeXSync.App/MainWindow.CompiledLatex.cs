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
    private bool allowLua;
    private bool needsLuaConsent;
    private PdfDocument? compiledDocument;
    private InMemoryRandomAccessStream? compiledStream;
    private string? compiledSource;
    private string? attemptedSource;
    private (string Source, uint Line)? compiledSelection;
    private ILookup<uint, LatexSourcePosition> compiledPositions = Array.Empty<LatexSourcePosition>().ToLookup(point => point.Page);
    private string compiledNotice = "";
    private int compilationGeneration;
    private readonly HashSet<string> failedAutomaticPackages = new(StringComparer.Ordinal);

    private async void OnLinkLatexResources(object sender, RoutedEventArgs args)
    {
        var generation = compilationGeneration;
        var selection = await new FolderPicker(AppWindow.Id).PickSingleFolderAsync();
        if (!closed && selection is not null && externalLatex && generation == compilationGeneration)
        {
            externalResources = selection.Path;
            await CompileDraft();
        }
    }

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
        if (enteredSourceMode)
        {
            RenderNavigation();
        }
        attemptedSource = source;
        compilingLatex = true;
        var generation = compilationGeneration;
        var resources = externalResources ?? projectPath;
        var luaEnabled = allowLua;
        compiledNotice = "Compilando LaTeX…";
        foreach (var pane in panes)
        {
            UpdateCodeActions(pane);
            RefreshExternalPreview(pane);
        }
        try
        {
            var result = await CompileExternalAsync(source, resources, null, luaEnabled, fastPreview, generation);
            if (result is null || closed || generation != compilationGeneration || latexDraft != source)
            {
                return;
            }
            compiledNotice = result.Detail;
            missingLatexPackage = result.PackageFile;
            needsLuaConsent = result.NeedsLuaConsent;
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
                    compiledPositions = result.Positions.ToLookup(point => point.Page);
                    compiledNotice = result.Detail;
                    FileStatus.Text = result.Detail.Length == 0 ? "Documento LaTeX compilado." : result.Detail;
                    RenderNavigation();
                    UpdateFooter();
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
        compiledDocument = null;
        compiledStream?.Dispose();
        compiledStream = null;
        compiledSource = attemptedSource = null;
        compiledSelection = null;
        compiledPositions = Array.Empty<LatexSourcePosition>().ToLookup(point => point.Page);
        compiledNotice = "";
        missingLatexPackage = null;
        failedAutomaticPackages.Clear();
        allowLua = needsLuaConsent = false;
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
        RefreshEngineActions();
        var pdf = pane.View == DocumentView.Pdf;
        if (pane.View == DocumentView.Word)
        {
            UpdateWordEditingActions(pane);
        }
        pane.ExternalPdfControls.Visibility = VisibilityFor(compiledDocument is not null);
        pane.ExternalPdfScroll.Visibility = VisibilityFor(compiledDocument is not null);
        pane.ExternalStatus.Text = pdf
            ? (compiledNotice.Length == 0 ? "PDF compilado" : compiledNotice)
            : $"Maquetación LaTeX · lectura. {compiledNotice}".TrimEnd();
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

    private void EditCompiledProse(DocumentPane pane, Image image, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs args)
    {
        if (fileOperation || pane.View is not (DocumentView.Word or DocumentView.PowerPoint) ||
            CompiledLocation(pane, image, args.GetPosition(image)) is not { } target)
        {
            return;
        }
        args.Handled = true;
        HighlightSourceLine(target.Source, target.Line);
        var original = target.Source.Split('\n')[checked((int)target.Line - 1)].Trim();
        try
        {
            document.UpdateLatexProse(target.Source, target.Line, original);
        }
        catch (InvalidOperationException error)
        {
            FileStatus.Text = error.Message;
            return;
        }
        var input = new TextBox { Text = original, Header = "Texto de la línea", TextWrapping = TextWrapping.Wrap,
            MinWidth = 280, MaxWidth = 430, MaxLength = 1024 };
        var apply = new Button { Content = "Actualizar texto" };
        var flyout = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom };
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(input);
        content.Children.Add(apply);
        flyout.Content = content;
        apply.Click += (_, _) =>
        {
            if (latexDraft == target.Source)
            {
                try
                {
                    var updated = document.UpdateLatexProse(target.Source, target.Line, input.Text);
                    flyout.Hide();
                    UpdateExternalDraft(target.Source, updated, "Texto actualizado en LaTeX.");
                }
                catch (InvalidOperationException error)
                {
                    FileStatus.Text = error.Message;
                }
            }
            else
            {
                flyout.Hide();
                FileStatus.Text = "El código cambió. Vuelve a seleccionar la línea.";
            }
        };
        input.TextChanged += (_, _) => apply.IsEnabled = !string.IsNullOrWhiteSpace(input.Text) && input.Text.Trim() != original;
        apply.IsEnabled = false;
        flyout.Opened += (_, _) => input.Focus(FocusState.Programmatic);
        flyout.ShowAt(image, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = args.GetPosition(image) });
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

    private async Task<LatexCompilation?> CompileExternalAsync(string source, string? resources, string? output,
        bool luaEnabled, bool fastPreview, int generation)
    {
        var installedThisRun = new HashSet<string>(StringComparer.Ordinal);
        while (!closed && compilationGeneration == generation && latexDraft == source)
        {
            var result = await Task.Run(() =>
            {
                using var engine = new DocumentSession();
                return engine.CompileLatexSource(source, resources, output, luaEnabled, fastPreview);
            });
            if (closed || compilationGeneration != generation || latexDraft != source)
            {
                return null;
            }
            if (result.PackageFile is not { } package || failedAutomaticPackages.Contains(package) ||
                latexEngine is { CanInstallPackages: false })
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
            var prepared = await Task.Run(() =>
            {
                using var engine = new DocumentSession();
                return engine.InstallLatexPackage(package);
            });
            if (closed || compilationGeneration != generation)
            {
                return null;
            }
            latexEngine = prepared;
            if (prepared.Error is { } error)
            {
                failedAutomaticPackages.Add(package);
                return result with { Detail = $"{result.Detail} {error}" };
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
