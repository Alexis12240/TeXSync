using System.Numerics;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using TeXSync.Interop;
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
    private void SetWordRuler(bool visible)
    {
        showWordRuler = visible;
        foreach (var pane in panes.Where(pane => pane.View == DocumentView.Word))
        {
            ResizePdf(pane);
            pane.PdfCanvas.Invalidate();
        }
    }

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
        ResizePdf(pane);
        pane.PdfScroll.ChangeView(0, 0, 1, disableAnimation: true);
        pane.PdfCanvas.Invalidate();
    }

    private void ResizePdf(DocumentPane pane)
    {
        var pageWidth = pane.LastPage?.Width ?? 595.28f;
        var pageHeight = pane.LastPage?.Height ?? 841.89f;
        var scale = PdfScale(pane, pageWidth, pageHeight);
        pane.PdfCanvas.Width = Math.Max(pane.PdfScroll.ActualWidth - 1, pageWidth * scale + 25);
        pane.PdfCanvas.Height = Math.Max(pane.PdfScroll.ActualHeight - 1, pageHeight * scale + PageOffset(pane) + 13);
    }

    private void DrawPdf(DocumentPane pane, CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (!fileOperation && !showExample)
        {
            try
            {
                pane.LastPage = document.RenderPdfPage(pane.RequestedPage);
            }
            catch (InvalidOperationException error)
            {
                pane.LastPage = null;
                FileStatus.Text = error.Message;
            }
        }
        if (pane.LastPage is not { } frame)
        {
            pane.PdfFigures.Children.Clear();
            pane.FigureStamp = null;
            pane.PageLabel.Text = "";
            pane.PreviousPage.IsEnabled = pane.NextPage.IsEnabled = false;
            return;
        }

        pane.RequestedPage = frame.Page;
        pane.PageLabel.Text = $"Página {frame.Page + 1} de {frame.Count}";
        pane.PreviousPage.IsEnabled = !fileOperation && frame.Page > 0;
        pane.NextPage.IsEnabled = !fileOperation && frame.Page + 1 < frame.Count;
        var scale = PdfScale(pane, frame.Width, frame.Height);
        if (scale <= 0)
        {
            pane.PdfTransform = default;
            return;
        }

        pane.PdfTransform = Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(
            ((float)sender.ActualWidth - frame.Width * scale) / 2, PageOffset(pane));
        PlacePdfFigures(pane, frame, scale);
        var drawing = args.DrawingSession;
        var original = drawing.Transform;
        if (HasWordRuler(pane))
        {
            var left = pane.PdfTransform.M31;
            var width = frame.Width * scale;
            var rulerTop = pane.PdfTransform.M32 - 18;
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
        drawing.Transform = pane.PdfTransform;
        try
        {
            drawing.FillRectangle(new Rect(0, 0, frame.Width, frame.Height), paperBackground.Color);
            drawing.DrawRectangle(new Rect(0, 0, frame.Width, frame.Height),
                paperBorder.Color, 1 / scale);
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

    private void PlacePdfFigures(DocumentPane pane, PdfPreview frame, float scale)
    {
        var stamp = (frame.Revision, frame.Page, pane.PdfTransform);
        if (pane.FigureStamp == stamp)
        {
            return;
        }
        pane.FigureStamp = stamp;
        pane.PdfFigures.Children.Clear();
        foreach (var figure in frame.Figures)
        {
            if (!thumbnails.TryGetValue((int)figure.Asset, out var source))
            {
                continue;
            }
            var image = new Image { Source = source, Stretch = Stretch.Fill,
                Width = figure.Width * scale, Height = figure.Height * scale };
            if (academicElements[(int)figure.Asset] is AcademicElement.Figure asset)
            {
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(image, asset.Caption);
            }
            var origin = Vector2.Transform(new Vector2(figure.X, figure.Y), pane.PdfTransform);
            Canvas.SetLeft(image, origin.X);
            Canvas.SetTop(image, origin.Y);
            pane.PdfFigures.Children.Add(image);
        }
    }

    private void MovePage(DocumentPane pane, int direction)
    {
        finishPreviewEdit?.Invoke(true);
        var target = (long)pane.RequestedPage + direction;
        if (pane.LastPage is { } page && target >= 0 && target < page.Count)
        {
            pane.RequestedPage = (uint)target;
            pane.PdfCanvas.Invalidate();
        }
    }

    private void OnPreviewPointerPressed(DocumentPane pane, PointerRoutedEventArgs args)
    {
        var pointer = args.GetCurrentPoint(pane.PdfCanvas);
        if (showExample || fileOperation || !pointer.Properties.IsLeftButtonPressed)
        {
            return;
        }
        if (finishPreviewEdit is not null)
        {
            finishPreviewEdit.Invoke(true);
            return;
        }
        if (pane.LastPage is not { } page || !Matrix3x2.Invert(pane.PdfTransform, out var inverse))
        {
            return;
        }
        var position = Vector2.Transform(new Vector2((float)pointer.Position.X, (float)pointer.Position.Y), inverse);
        if (!IsWithinPage(page, position) ||
            pane.View == DocumentView.Word && BeginFigureDrag(pane, page, position, args) ||
            !CanStartPreviewEdit())
        {
            return;
        }

        try
        {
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
            }, target.Text.Length, () => target.Start + (uint)System.Text.Encoding.UTF8.GetByteCount(
                WithLf(field.Text[..field.SelectionStart])) + (appendParagraph && target.End > target.Start ? 1u : 0u));
            pane.PageTextEdit.Children.Add(field);
            args.Handled = true;
        }
        catch (InvalidOperationException error)
        {
            FileStatus.Text = error.Message;
        }
    }
}
