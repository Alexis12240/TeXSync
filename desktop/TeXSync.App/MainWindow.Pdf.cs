using System.Text;
using System.Numerics;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using TeXSync.Interop;
using TeXSync.Core.Services;
using Microsoft.UI.Dispatching;
using Windows.Foundation;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private readonly CanvasTextFormat textFormat = new()
    {
        FontFamily = "Georgia",
        WordWrapping = CanvasWordWrapping.NoWrap,
    };
    // The current paginated layout uses a fixed 48-point margin.
    private const float PageMargin = 48;
    private bool showWordRuler = true;
    private long pdfPreviewVersion;
    private DispatcherQueueTimer? pdfFollowTimer;
    private (DocumentPane Pane, string Source, uint Line, uint Column, DocumentChange Change)? pdfFollowTarget;

    private static bool IsVisibleCompiledPdf(DocumentPane pane) =>
        pane.View == DocumentView.Pdf && pane.Visibility == Visibility.Visible &&
        pane.CompiledPdfView.Visibility == Visibility.Visible;

    private static DocumentSession.SyncTexSnapshot? LoadCompiledSync(DocumentSession session, LatexCompilation compilation,
        string source)
    {
        if (compilation.SyncTex is not { Length: > 0 } bytes || compilation.SyncInput is not { } file)
        {
            return null;
        }
        try
        {
            return session.LoadSyncTex(bytes, source, file);
        }
        catch (TeXSyncNativeException error) when (error.ResultCode is TsResultCode.InvalidDocument or TsResultCode.InvalidArg)
        {
            return null;
        }
    }

    private void WireCompiledPdf(DocumentPane pane)
    {
        var viewer = pane.CompiledPdfView;
        viewer.ViewerScroll.ViewChanged += (_, args) => OnOpticalZoom(pane, viewer.ViewerScroll, args);
        viewer.RecompileRequested += () => _ = RunWindowAction(() => CompileDraft(fastPreview: false));
        viewer.ResourcesRequested += () => OnLinkLatexResources(viewer, new RoutedEventArgs());
        viewer.EngineRequested += () => _ = RunWindowAction(() => PrepareLatexEngineAsync(
            latexEngine?.CanInstallPackages == true ? missingLatexPackage : null));
        viewer.LuaRequested += () => OnAllowLua(viewer, new RoutedEventArgs());
        viewer.ClearRequested += ClearCrossPanePdfHighlights;
        viewer.RenderFailed += error =>
        {
            if (!closed) viewer.SetCompilationStatus(error.Message, false, true, settings.Editor.SyncTexEnabled);
        };
        viewer.SelectionResolved += match =>
        {
            if (compiledSource is not { } source || source != latexDraft || !settings.Editor.SyncTexEnabled) return;
            pdfFollowTimer?.Stop();
            pdfFollowTarget = null;
            textFocus = pane;
            foreach (var sibling in panes) ClearSourceHighlight(sibling);
            if (match.Span is not { } span)
            {
                FileStatus.Text = $"SyncTeX: {match.File}, línea {match.Line}.";
                return;
            }
            compiledSelection = (source, match.Line);
            var positions = LatexSourceOffsets.Utf16Boundaries(source, [span.StartByte, span.EndByte]);
            if (!positions.TryGetValue(span.StartByte, out var start) || !positions.TryGetValue(span.EndByte, out var end))
                return;
            var change = syncCoordinator.Publish(pane.PaneId);
            pane.HighlightRevision = change.Revision;
            var highlight = new CrossPaneHighlightEvent(source, new SourceTextRange(start, end - start))
            {
                Change = change,
                SourceFile = match.File,
                NodeId = match.NodeId,
            };
            foreach (var sibling in panes.Where(item => item.Visibility == Visibility.Visible && item.View == DocumentView.Latex))
            {
                ReceiveCrossPaneHighlight(sibling, highlight);
            }
        };
        pane.Code.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Escape && !args.Handled)
                ClearCrossPanePdfHighlights();
        };
    }

    private void ClearCrossPanePdfHighlights()
    {
        pdfFollowTimer?.Stop();
        pdfFollowTarget = null;
        compiledSelection = null;
        foreach (var pane in panes)
        {
            pane.CompiledPdfView.Clear();
            ClearSourceHighlight(pane);
        }
    }

    private void QueuePdfFollow(DocumentPane pane)
    {
        if (pane.View != DocumentView.Latex || pane.Code.FocusState == FocusState.Unfocused ||
            latexEditor.IsApplyingPatch || pane.PendingCodeProjection is not null || compiledSource is not { } source ||
            source != latexDraft || source != CodeText(pane)) return;
        var end = Math.Clamp(pane.Code.Document.Selection.StartPosition, 0, source.Length);
        var line = 1u;
        var start = 0;
        for (var i = 0; i < end; i++)
        {
            if (source[i] == '\n')
            {
                line++;
                start = i + 1;
            }
        }
        var column = 1u;
        foreach (var _ in source.AsSpan(start, end - start).EnumerateRunes()) column++;
        QueuePdfFollow(pane, source, line, column);
    }

    private void QueuePdfFollow(DocumentPane pane, string source, uint line, uint column)
    {
        if (closed || !settings.Editor.SyncTexEnabled || source != compiledSource || compiledPdf?.Sync is null ||
            !panes.Any(other => other != pane && IsVisibleCompiledPdf(other) && other.CompiledPdfView.FollowCursor))
            return;
        pdfFollowTarget = (pane, source, line, column, syncCoordinator.Publish(pane.PaneId));
        if (pdfFollowTimer is null)
        {
            pdfFollowTimer = DispatcherQueue.CreateTimer();
            pdfFollowTimer.IsRepeating = false;
            pdfFollowTimer.Interval = TimeSpan.FromMilliseconds(100);
            pdfFollowTimer.Tick += (_, _) => _ = RunWindowAction(FollowPdfCursorAsync);
        }
        pdfFollowTimer.Start();
    }

    private async Task FollowPdfCursorAsync()
    {
        if (pdfFollowTarget is not { } target || compiledPdf is not { Sync: { } sync } snapshot || target.Source != latexDraft)
            return;
        var match = await Task.Run(() => sync.Forward(target.Line, target.Column));
        if (closed || compiledPdf != snapshot || pdfFollowTarget != target || target.Source != latexDraft ||
            !settings.Editor.SyncTexEnabled) return;
        foreach (var pane in panes)
        {
            if (pane != target.Pane && IsVisibleCompiledPdf(pane) && pane.CompiledPdfView.FollowCursor &&
                pane.CompiledPdfView.HasSnapshot(snapshot) &&
                syncCoordinator.ShouldApply(target.Change, pane.PaneId, pane.HighlightRevision))
            {
                pane.HighlightRevision = target.Change.Revision;
                pane.CompiledPdfView.Pulse(match.Rectangles);
            }
        }
    }

    private void SetWordRuler(bool visible) =>
        ChangeSettings(settings with { Editor = settings.Editor with { ShowWordRuler = visible } });

    private bool HasWordRuler(DocumentPane pane) => pane.View == DocumentView.Word && showWordRuler;
    private float PageOffset(DocumentPane pane) => HasWordRuler(pane) ? 30 : 12;

    private float PdfScale(DocumentPane pane, float pageWidth, float pageHeight)
    {
        var width = ((float)pane.PdfScroll.ActualWidth - 28) / pageWidth;
        var height = ((float)pane.PdfScroll.ActualHeight - PageOffset(pane) - 16) / pageHeight;
        return MathF.Max(0, pane.PageFit.SelectedIndex == 1 ? width : MathF.Min(width, height));
    }

    private void OnPageFitChanged(DocumentPane pane)
    {
        if (pane.PdfView.Visibility != Visibility.Visible)
        {
            return;
        }
        finishPreviewEdit?.Invoke(true);
        SelectZoomPane(pane);
        SetZoom(pane, 100);
        pane.ScrollToRequestedPage = true;
        ResizePdf(pane);
    }

    private bool CanLoadPdfPreview(DocumentPane pane) => !closed && !fileOperation && !showExample &&
        !externalLatex && pane.View == DocumentView.Pdf && pane.Visibility == Visibility.Visible &&
        pane.PdfView.Visibility == Visibility.Visible && pane != previewEditingPane;

    private bool IsCurrentPdfPreview(DocumentPane pane) =>
        pane.PdfPreviewVersion == pdfPreviewVersion && pane.LastPage?.Page == pane.RequestedPage;

    private void RequestPdfPreview(DocumentPane pane)
    {
        if (closed)
        {
            return;
        }

        (long Version, uint Page)? target = CanLoadPdfPreview(pane) && !IsCurrentPdfPreview(pane)
            ? (pdfPreviewVersion, pane.RequestedPage)
            : null;
        if (target != pane.PdfPreviewTarget)
        {
            pane.PdfPreviewTarget = target;
            pane.PdfPreviewCancellation?.Cancel();
        }
        UpdatePdfNavigation(pane);
        if (target is not null && pane.PdfPreviewCancellation is null)
        {
            _ = RunWindowAction(() => LoadPdfPreviewAsync(pane));
        }
    }

    private static void CancelPdfPreview(DocumentPane pane)
    {
        pane.PdfPreviewTarget = null;
        pane.PdfPreviewCancellation?.Cancel();
    }

    private async Task LoadPdfPreviewAsync(DocumentPane pane)
    {
        // Each pane has one worker. Later requests replace the target while it finishes its native call.
        while (pane.PdfPreviewTarget is { } target && CanLoadPdfPreview(pane))
        {
            var session = document;
            using var request = new CancellationTokenSource();
            pane.PdfPreviewCancellation = request;
            try
            {
                var pages = await Task.Run(
                    () => session.RenderPdfPages(target.Page, request.Token), request.Token);
                if (CanPublish())
                {
                    pane.PdfPreviewTarget = null;
                    pane.PdfPreviewVersion = target.Version;
                    pane.PdfPages = pages;
                    pane.RequestedPage = pages.Current.Page;
                    CapturePdfFigures(pane, pages);
                    ResizePdf(pane);
                    UpdatePdfNavigation(pane);
                }
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
            }
            catch (Exception error)
            {
                if (CanPublish())
                {
                    ClearPdfPreview(pane);
                    ResizePdf(pane);
                    UpdatePdfNavigation(pane);
                    FileStatus.Text = error.Message;
                }
            }
            finally
            {
                if (!request.IsCancellationRequested && pane.PdfPreviewTarget == target)
                {
                    pane.PdfPreviewTarget = null;
                }
                pane.PdfPreviewCancellation = null;
            }

            bool CanPublish() => !request.IsCancellationRequested && pane.PdfPreviewTarget == target &&
                target.Version == pdfPreviewVersion && target.Page == pane.RequestedPage &&
                ReferenceEquals(session, document) && CanLoadPdfPreview(pane);
        }
    }

    private static void ClearPdfPreview(DocumentPane pane)
    {
        CancelPdfPreview(pane);
        pane.PdfPreviewVersion = null;
        pane.PdfPages = null;
        pane.PdfFigureAssets.Clear();
        pane.FigureStamp = null;
        pane.PdfTransform = default;
        pane.PdfFigures.Children.Clear();
        pane.PreviousFigures.Children.Clear();
        pane.NextFigures.Children.Clear();
    }

    private void UpdatePdfNavigation(DocumentPane pane)
    {
        var frame = pane.LastPage;
        pane.PageLabel.Text = frame is null ? "" : $"Página {frame.Page + 1} de {frame.Count}";
        pane.PreviousPage.IsEnabled = !fileOperation && frame is not null && pane.RequestedPage > 0;
        pane.NextPage.IsEnabled = !fileOperation && frame is not null && pane.RequestedPage + 1 < frame.Count;
    }

    private void ResizePdf(DocumentPane pane)
    {
        if (closed || pane.UpdatingPdfLayout)
        {
            return;
        }

        pane.UpdatingPdfLayout = true;
        try
        {
            var frame = pane.LastPage;
            var pageWidth = frame?.Width ?? 595.28f;
            var pageHeight = frame?.Height ?? 841.89f;
            var scale = PdfScale(pane, pageWidth, pageHeight);
            var width = Math.Max(pane.PdfScroll.ActualWidth - 1, pageWidth * scale + 25);
            var stride = Math.Max(1, pageHeight * scale + PageOffset(pane) + 13);
            pane.PageStride = stride;
            pane.PdfTrack.Width = width;
            pane.PdfTrack.Height = stride * (frame?.Count ?? 1);
            foreach (var surface in new[] { pane.PdfPageHost, pane.PreviousPageSurface, pane.NextPageSurface })
            {
                surface.Width = width;
                surface.Height = stride;
            }

            var drawnPage = frame?.Page ?? 0;
            Canvas.SetTop(pane.PdfPageHost, drawnPage * stride);
            Canvas.SetTop(pane.PreviousPageSurface, Math.Max(0, (double)drawnPage - 1) * stride);
            Canvas.SetTop(pane.NextPageSurface, (drawnPage + 1d) * stride);
            pane.PreviousPageSurface.Visibility = VisibilityFor(pane.PdfPages?.Previous is not null);
            pane.NextPageSurface.Visibility = VisibilityFor(pane.PdfPages?.Next is not null);

            // All pages in the native preview have the same paper size.
            pane.PdfTransform = scale <= 0 ? default : Matrix3x2.CreateScale(scale) *
                Matrix3x2.CreateTranslation(((float)width - pageWidth * scale) / 2, PageOffset(pane));
            UpdatePdfFigures(pane);
            ScrollToPage(pane);
            pane.PdfCanvas.Invalidate();
            pane.PreviousCanvas.Invalidate();
            pane.NextCanvas.Invalidate();
        }
        finally
        {
            pane.UpdatingPdfLayout = false;
        }
    }

    private void DrawPdf(DocumentPane pane, CanvasControl sender, CanvasDrawEventArgs args, PdfPreview? frame)
    {
        var transform = pane.PdfTransform;
        if (!closed && frame is not null && transform.M11 > 0)
        {
            DrawPaper(pane, sender, args, frame, transform.M11, transform);
        }
    }

    private void DrawPaper(DocumentPane pane, CanvasControl sender, CanvasDrawEventArgs args,
        PdfPreview frame, float scale, Matrix3x2 transform)
    {
        var drawing = args.DrawingSession;
        var original = drawing.Transform;
        if (HasWordRuler(pane))
        {
            var left = transform.M31;
            var width = frame.Width * scale;
            var rulerTop = transform.M32 - 18;
            var inset = PageMargin * scale;
            drawing.FillRectangle(left, rulerTop, width, 17, paperBackground.Color);
            drawing.FillRectangle(left, rulerTop, inset, 17, paperBorder.Color);
            drawing.FillRectangle(left + width - inset, rulerTop, inset, 17, paperBorder.Color);
            drawing.DrawRectangle(left, rulerTop, width, 17, paperBorder.Color);
            const float halfCentimeter = 36f / 2.54f;
            using var rulerText = new CanvasTextFormat
            {
                FontFamily = "Segoe UI", FontSize = 8,
                HorizontalAlignment = CanvasHorizontalAlignment.Center,
            };
            var last = (frame.Width - 2 * PageMargin) / halfCentimeter;
            for (var tick = 0; tick <= last; tick++)
            {
                var x = left + inset + tick * halfCentimeter * scale;
                drawing.DrawLine(x, rulerTop + (tick % 2 == 0 ? 9 : 13), x, rulerTop + 16, paperMuted.Color);
                if (tick % (scale >= .65f ? 2 : 4) == 0)
                {
                    drawing.DrawText((tick / 2).ToString(), x, rulerTop, paperMuted.Color, rulerText);
                }
            }
            drawing.DrawLine(left + width - inset, rulerTop, left + width - inset, rulerTop + 17, paperMuted.Color);
        }
        drawing.Transform = transform;
        try
        {
            drawing.FillRectangle(new Rect(0, 0, frame.Width, frame.Height), paperBackground.Color);
            drawing.DrawRectangle(new Rect(0, 0, frame.Width, frame.Height),
                paperBorder.Color, 1 / scale);
            foreach (var cell in frame.Cells)
            {
                drawing.DrawRectangle(cell.X, cell.Y, cell.Width, cell.Height, paperMuted.Color, .5f);
            }
            foreach (var row in frame.Rows)
            {
                if (row.Text.Length > 0)
                {
                    textFormat.FontSize = row.FontSize > 0 ? row.FontSize : frame.FontSize;
                    using var line = new CanvasTextLayout(sender, row.Text, textFormat, 0, 0);
                    drawing.DrawTextLayout(line, row.X, row.Baseline - line.LineMetrics[0].Baseline, paperInk.Color);
                }
            }
        }
        finally
        {
            drawing.Transform = original;
        }
    }

    private void CapturePdfFigures(DocumentPane pane, PdfPreviewPages pages)
    {
        pane.PdfFigureAssets.Clear();
        foreach (var page in new[] { pages.Current, pages.Previous, pages.Next })
        {
            if (page is null)
            {
                continue;
            }
            foreach (var figure in page.Figures)
            {
                var asset = (int)figure.Asset;
                if ((uint)asset < academicElements.Count && academicElements[asset] is AcademicElement.Figure entry &&
                    thumbnails.TryGetValue(asset, out var image))
                {
                    pane.PdfFigureAssets[figure.Asset] = (image, entry.Caption);
                }
            }
        }
    }

    private static void UpdatePdfFigures(DocumentPane pane)
    {
        if (pane.PdfPages is not { } pages || pane.FigureStamp == (pages, pane.PdfTransform))
        {
            return;
        }

        pane.FigureStamp = (pages, pane.PdfTransform);
        PlacePdfFigures(pane, pages.Current, pane.PdfFigures);
        PlacePdfFigures(pane, pages.Previous, pane.PreviousFigures);
        PlacePdfFigures(pane, pages.Next, pane.NextFigures);
    }

    private static void PlacePdfFigures(DocumentPane pane, PdfPreview? frame, Canvas layer)
    {
        layer.Children.Clear();
        var transform = pane.PdfTransform;
        if (frame is null || transform.M11 <= 0)
        {
            return;
        }
        foreach (var figure in frame.Figures)
        {
            if (!pane.PdfFigureAssets.TryGetValue(figure.Asset, out var asset))
            {
                continue;
            }
            var image = new Image { Source = asset.Source, Stretch = Stretch.Fill,
                Width = figure.Width * transform.M11, Height = figure.Height * transform.M11 };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(image, asset.Caption);
            var origin = Vector2.Transform(new Vector2(figure.X, figure.Y), transform);
            Canvas.SetLeft(image, origin.X);
            Canvas.SetTop(image, origin.Y);
            layer.Children.Add(image);
        }
    }

    private void MovePage(DocumentPane pane, int direction)
    {
        finishPreviewEdit?.Invoke(true);
        var target = (long)pane.RequestedPage + direction;
        if (pane.LastPage is { } page && target >= 0 && target < page.Count)
        {
            NavigatePdf(pane, (uint)target);
        }
    }

    private void NavigatePdf(DocumentPane pane, uint page)
    {
        pane.RequestedPage = page;
        pane.ScrollToRequestedPage = true;
        RequestPdfPreview(pane);
        ScrollToPage(pane);
    }

    private void ScrollToPage(DocumentPane pane)
    {
        if (!pane.ScrollToRequestedPage || pane.LastPage?.Page != pane.RequestedPage || pane.PageStride <= 0)
        {
            return;
        }
        var offset = pane.RequestedPage * pane.PageStride * pane.PdfScroll.ZoomFactor;
        pane.PdfScroll.UpdateLayout();
        pane.PdfScroll.ChangeView(null, offset, null, disableAnimation: true);
        pane.ScrollToRequestedPage = false;
    }

    private void TrackPdfScroll(DocumentPane pane)
    {
        if (pane.UpdatingPdfLayout || pane.ScrollToRequestedPage || pane.LastPage is not { } frame ||
            pane.PageStride <= 0 || fileOperation || pane.PdfView.Visibility != Visibility.Visible ||
            externalLatex || pane.FigureDrag is not null)
        {
            return;
        }
        var offset = (pane.PdfScroll.VerticalOffset + pane.PdfScroll.ViewportHeight * .35) / pane.PdfScroll.ZoomFactor;
        var page = (uint)Math.Clamp(Math.Floor(offset / pane.PageStride), 0, frame.Count - 1);
        if (page != pane.RequestedPage)
        {
            finishPreviewEdit?.Invoke(true);
            pane.RequestedPage = page;
            RequestPdfPreview(pane);
        }
    }

    private async Task RevealInsertedFigure()
    {
        if (externalLatex || academicElements.Count == 0 ||
            !panes.Any(pane => pane.PdfView.Visibility == Visibility.Visible ||
                pane.SlidesView.Visibility == Visibility.Visible))
        {
            return;
        }
        var asset = (uint)(academicElements.Count - 1);
        var containsPage = panes.Any(pane => pane.PdfView.Visibility == Visibility.Visible);
        uint? figurePage = containsPage ? await Task.Run<uint?>(() =>
        {
            var frame = document.RenderPdfPage(0);
            for (var index = 0u; index < frame.Count; index++)
            {
                if ((index == 0 ? frame : document.RenderPdfPage(index)).Figures.Any(figure => figure.Asset == asset))
                {
                    return index;
                }
            }
            return null;
        }) : null;
        if (closed)
        {
            return;
        }
        foreach (var pane in panes)
        {
            if (figurePage is { } page && pane.PdfView.Visibility == Visibility.Visible)
            {
                NavigatePdf(pane, page);
                FileStatus.Text = $"Figura insertada en la página {page + 1}.";
            }
            if (pane.SlidesView.Visibility == Visibility.Visible && presentation is { } current)
            {
                var position = academicElements[(int)asset].TextPosition;
                for (var index = current.Starts.Count - 1; index >= 0; index--)
                {
                    if (current.Starts[index] <= position)
                    {
                        pane.SlidePicker.SelectedIndex = index;
                        break;
                    }
                }
            }
        }
    }

    private void OnPreviewPointerPressed(DocumentPane pane, PointerRoutedEventArgs args)
    {
        var pointer = args.GetCurrentPoint(pane.PdfCanvas);
        if (showExample || fileOperation || externalLatex || !pointer.Properties.IsLeftButtonPressed)
        {
            return;
        }
        finishPreviewEdit?.Invoke(true);
        if (!IsCurrentPdfPreview(pane) || pane.LastPage is not { } page ||
            !Matrix3x2.Invert(pane.PdfTransform, out var inverse))
        {
            return;
        }
        var position = Vector2.Transform(new Vector2((float)pointer.Position.X, (float)pointer.Position.Y), inverse);
        if (!IsWithinPage(page, position) ||
            BeginFigureDrag(pane, page, position, args))
        {
            return;
        }

        var canEdit = CanStartPreviewEdit();
        try
        {
            if (pane.View == DocumentView.Pdf)
            {
                var picture = page.Figures.FirstOrDefault(figure => position.X >= figure.X &&
                    position.X <= figure.X + figure.Width && position.Y >= figure.Y &&
                    position.Y <= figure.Y + figure.Height);
                if (picture.Width > 0)
                {
                    LinkSourceSelection(asset: picture.Asset);
                    return;
                }
            }
            var cell = page.Cells.FirstOrDefault(cell => position.X >= cell.X && position.X <= cell.X + cell.Width &&
                position.Y >= cell.Y && position.Y <= cell.Y + cell.Height);
            if (cell.Width > 0 && academicElements[(int)cell.Asset] is AcademicElement.Table table)
            {
                LinkSourceSelection(asset: cell.Asset, row: cell.Row, column: cell.Column);
                if (!canEdit)
                {
                    return;
                }
                var original = table.Rows[(int)cell.Row][(int)cell.Column];
                var cellScale = pane.PdfTransform.M11;
                var cellOrigin = Vector2.Transform(new Vector2(cell.X, cell.Y), pane.PdfTransform);
                var editor = PreviewTextField(original, Math.Max(8, page.FontSize * cellScale), "Celda de tabla");
                editor.Width = cell.Width * cellScale;
                editor.MinHeight = cell.Height * cellScale;
                Canvas.SetLeft(editor, cellOrigin.X);
                Canvas.SetTop(editor, cellOrigin.Y);
                EditTableCell(pane, editor, page.Revision, cell.Asset, cell.Row, cell.Column, original,
                    () => pane.PageTextEdit.Children.Remove(editor));
                pane.PageTextEdit.Children.Add(editor);
                args.Handled = true;
                return;
            }

            var selection = document.HitTestPdf(page, position.X, position.Y);
            if (selection is null && position.X >= PageMargin && position.X <= page.Width - PageMargin)
            {
                selection = document.HitTestPdf(page, PageMargin + 0.5f, position.Y);
            }
            var row = page.Rows.OrderBy(candidate => Math.Abs(candidate.Baseline - page.FontSize / 2 - position.Y)).FirstOrDefault();
            var left = row.X > 0 ? row.X : PageMargin;
            var top = row.Baseline > 0 ? row.Baseline - page.FontSize : PageMargin;
            var appendParagraph = false;
            if (selection is null)
            {
                var rendered = document.Render(page.Width);
                var lastBaseline = page.Rows.Select(row => row.Baseline).DefaultIfEmpty().Max();
                if (rendered.Revision != page.Revision || rendered.Text.Length > 0 &&
                    (page.Page + 1 != page.Count || position.Y < lastBaseline + page.FontSize))
                {
                    return;
                }
                var end = (uint)System.Text.Encoding.UTF8.GetByteCount(rendered.Text);
                selection = new PdfTextSelection(page.Revision, end, end, "");
                appendParagraph = end > 0;
                left = PageMargin;
                top = appendParagraph ? Math.Min(lastBaseline + page.FontSize / 2, page.Height - PageMargin - page.FontSize)
                    : PageMargin;
            }

            var target = selection.Value;
            LinkSourceSelection(target.Start, target.End);
            if (!canEdit)
            {
                return;
            }
            var scale = pane.PdfTransform.M11;
            var origin = Vector2.Transform(new Vector2(left, top), pane.PdfTransform);
            var field = PreviewTextField(target.Text, Math.Max(8, page.FontSize * scale), "Texto de la página");
            field.Width = Math.Max(24, (page.Width - 2 * left) * scale);
            field.MaxHeight = Math.Max(24, (page.Height - top) * scale);
            Canvas.SetLeft(field, origin.X - 4);
            Canvas.SetTop(field, origin.Y - 1);
            StartPreviewEdit(pane, field, target.Text, () => pane.PageTextEdit.Children.Remove(field), value =>
            {
                var replacement = appendParagraph && value.Length > 0 ? "\n" + value : value;
                var changed = document.UpdatePdfText(target, replacement);
                target = new PdfTextSelection(changed.Revision, target.Start,
                    target.Start + (uint)System.Text.Encoding.UTF8.GetByteCount(replacement), replacement);
                return changed.Text;
            }, target.Text.Length, SelectionStart, () =>
            {
                if (field.SelectionLength == 0)
                {
                    LinkSourceSelection(target.Start, target.End);
                    return;
                }
                var start = SelectionStart();
                var length = (uint)System.Text.Encoding.UTF8.GetByteCount(WithLf(field.SelectedText));
                LinkSourceSelection(start, start + length);
            });

            uint SelectionStart() => target.Start + (uint)System.Text.Encoding.UTF8.GetByteCount(
                WithLf(field.Text[..field.SelectionStart])) + (appendParagraph && target.End > target.Start ? 1u : 0u);
            pane.PageTextEdit.Children.Add(field);
            args.Handled = true;
        }
        catch (InvalidOperationException error)
        {
            FileStatus.Text = error.Message;
        }
    }
}
