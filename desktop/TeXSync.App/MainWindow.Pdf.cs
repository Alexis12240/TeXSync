using System.Numerics;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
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
    private uint requestedPage;
    private PdfPreview? lastPage;
    private Matrix3x2 previewTransform;

    private void OnDrawPreview(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (!fileOperation)
        {
            try
            {
                lastPage = document.RenderPdfPage(requestedPage);
            }
            catch (InvalidOperationException error)
            {
                lastPage = null;
                FileStatus.Text = error.Message;
            }
        }
        if (lastPage is not { } frame)
        {
            PageLabel.Text = "";
            PreviousPage.IsEnabled = NextPage.IsEnabled = false;
            return;
        }

        requestedPage = frame.Page;
        PageLabel.Text = $"{frame.Page + 1} de {frame.Count}";
        PreviousPage.IsEnabled = !fileOperation && frame.Page > 0;
        NextPage.IsEnabled = !fileOperation && frame.Page + 1 < frame.Count;

        const float padding = 12;
        var width = (float)sender.ActualWidth;
        var height = (float)sender.ActualHeight;
        var scale = MathF.Min((width - 2 * padding) / frame.Width, (height - 2 * padding) / frame.Height);
        if (scale <= 0)
        {
            previewTransform = default;
            return;
        }

        previewTransform = Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(
            (width - frame.Width * scale) / 2, (height - frame.Height * scale) / 2);
        var drawing = args.DrawingSession;
        var original = drawing.Transform;
        drawing.Transform = previewTransform;
        try
        {
            drawing.FillRectangle(new Rect(0, 0, frame.Width, frame.Height), Colors.White);
            textFormat.FontSize = frame.FontSize;
            foreach (var row in frame.Rows)
            {
                if (row.Text.Length == 0)
                {
                    continue;
                }
                using var line = new CanvasTextLayout(sender, row.Text, textFormat, 0, 0);
                drawing.DrawTextLayout(line, row.X, row.Baseline - line.LineMetrics[0].Baseline, Colors.Black);
            }
        }
        finally
        {
            drawing.Transform = original;
        }
    }

    private void OnPreviousPage(object sender, RoutedEventArgs args)
    {
        if (requestedPage > 0)
        {
            requestedPage--;
            Preview.Invalidate();
        }
    }

    private void OnNextPage(object sender, RoutedEventArgs args)
    {
        if (lastPage is { } page && requestedPage + 1 < page.Count)
        {
            requestedPage++;
            Preview.Invalidate();
        }
    }

    private async void OnPreviewPointerPressed(object sender, PointerRoutedEventArgs args)
    {
        var pointer = args.GetCurrentPoint(Preview);
        if (fileOperation || editingPreview || lastPage is not { } page
            || !pointer.Properties.IsLeftButtonPressed
            || !Matrix3x2.Invert(previewTransform, out var inverse))
        {
            return;
        }

        var position = Vector2.Transform(
            new Vector2((float)pointer.Position.X, (float)pointer.Position.Y), inverse);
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
                XamlRoot = Preview.XamlRoot,
                Title = "Editar texto de la página",
                Content = text,
                PrimaryButtonText = "Aplicar",
                CloseButtonText = "Cancelar",
                DefaultButton = ContentDialogButton.Primary,
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && !closed)
            {
                Editor.Text = document.ReplacePdfText(selection, text.Text);
                Preview.Invalidate();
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
