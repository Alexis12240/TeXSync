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
    private bool editingPreview;
    private static float PageOffset(DocumentPane pane) => pane.View == DocumentView.Word ? 30 : 12;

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
        SetZoom(100);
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
        if (pane.View == DocumentView.Word)
        {
            var left = pane.PdfTransform.M31;
            var width = frame.Width * scale;
            var tickColor = paperMuted.Color;
            drawing.FillRectangle(left, 6, width, 17, paperBackground.Color);
            drawing.DrawLine(left, 23, left + width, 23, tickColor, 1);
            for (var tick = 0; tick * 9 < frame.Width; tick++)
            {
                var x = left + tick * 9 * scale;
                drawing.DrawLine(x, tick % 8 == 0 ? 9 : tick % 4 == 0 ? 13 : 17, x, 23, tickColor, 1);
            }
        }
        drawing.Transform = pane.PdfTransform;
        try
        {
            drawing.FillRectangle(new Rect(0, 0, frame.Width, frame.Height), paperBackground.Color);
            drawing.DrawRectangle(new Rect(0, 0, frame.Width, frame.Height),
                paperBorder.Color, 1 / scale);
            textFormat.FontSize = frame.FontSize;
            foreach (var row in frame.Rows)
            {
                if (row.Text.Length > 0)
                {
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

    private void UpdatePreviewExport(DocumentPane pane)
    {
        var word = pane.View == DocumentView.Word;
        pane.ExportPreview.Tag = word ? ".docx" : ".pdf";
        pane.ExportPreview.IsEnabled = !fileOperation && (word ? ExportWord.IsEnabled : ExportPdf.IsEnabled);
        var name = word ? "Exportar Word" : "Exportar PDF";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pane.ExportPreview, name);
        ToolTipService.SetToolTip(pane.ExportPreview, name);
    }

    private static void MovePage(DocumentPane pane, int direction)
    {
        var target = (long)pane.RequestedPage + direction;
        if (pane.LastPage is { } page && target >= 0 && target < page.Count)
        {
            pane.RequestedPage = (uint)target;
            pane.PdfCanvas.Invalidate();
        }
    }

    private async void OnPreviewPointerPressed(DocumentPane pane, PointerRoutedEventArgs args)
    {
        var pointer = args.GetCurrentPoint(pane.PdfCanvas);
        if (showExample || fileOperation || editingPreview || pane.LastPage is not { } page
            || !pointer.Properties.IsLeftButtonPressed
            || !Matrix3x2.Invert(pane.PdfTransform, out var inverse))
        {
            return;
        }

        var position = Vector2.Transform(
            new Vector2((float)pointer.Position.X, (float)pointer.Position.Y), inverse);
        if (pane.View == DocumentView.Word && BeginFigureDrag(pane, page, position, args))
        {
            return;
        }
        try
        {
            if (document.HitTestPdf(page, position.X, position.Y) is not { } selection)
            {
                return;
            }

            args.Handled = true;
            editingPreview = true;
            var text = new TextBox { Text = selection.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.RequestedTheme,
                Title = "Editar texto de la página",
                Content = text,
                PrimaryButtonText = "Aplicar",
                CloseButtonText = "Cancelar",
                DefaultButton = ContentDialogButton.Primary,
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && !closed)
            {
                UpdateEditors(document.ReplacePdfText(selection, text.Text));
                MarkProjectChanged();
                RefreshPanelsAfterEdit();
            }
        }
        catch (InvalidOperationException error)
        {
            if (!closed)
            {
                FileStatus.Text = error.Message;
            }
        }
        finally
        {
            editingPreview = false;
        }
    }
}
