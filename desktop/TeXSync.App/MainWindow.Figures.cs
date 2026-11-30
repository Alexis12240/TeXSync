using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TeXSync.Interop;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private bool BeginFigureDrag(DocumentPane pane, PdfPreview page, Vector2 position, PointerRoutedEventArgs args)
    {
        foreach (var figure in page.Figures)
        {
            if (position.X < figure.X || position.X > figure.X + figure.Width ||
                position.Y < figure.Y || position.Y > figure.Y + figure.Height)
            {
                continue;
            }
            args.Handled = true;
            LinkSourceSelection(asset: figure.Asset);
            if (latexDraft is not null)
            {
                FileStatus.Text = "Aplica el borrador LaTeX antes de mover la figura.";
                return true;
            }
            if (pane.PdfCanvas.CapturePointer(args.Pointer))
            {
                pane.FigureDrag = (args.Pointer.PointerId, page, figure, PointerOnPage(pane, args));
            }
            return true;
        }
        return false;
    }

    private static Vector2 PointerOnPage(DocumentPane pane, PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(pane.PdfCanvas).Position;
        return new Vector2((float)point.X, (float)point.Y);
    }

    private static void MoveFigurePointer(DocumentPane pane, PointerRoutedEventArgs args)
    {
        if (pane.FigureDrag is not { } drag || drag.Pointer != args.Pointer.PointerId)
        {
            return;
        }
        args.Handled = true;
        var point = PointerOnPage(pane, args);
        if (Vector2.DistanceSquared(point, drag.Start) < 16 ||
            !Matrix3x2.Invert(pane.PdfTransform, out var inverse) ||
            !IsWithinPage(drag.Page, Vector2.Transform(point, inverse)))
        {
            pane.FigureDropGuide.Visibility = Visibility.Collapsed;
            return;
        }
        const float inset = 12;
        pane.FigureDropGuide.Width = Math.Max(0, drag.Page.Width * pane.PdfTransform.M11 - 2 * inset);
        Canvas.SetLeft(pane.FigureDropGuide, pane.PdfTransform.M31 + inset);
        Canvas.SetTop(pane.FigureDropGuide, point.Y);
        pane.FigureDropGuide.Visibility = Visibility.Visible;
    }

    private async Task ReleaseFigurePointerAsync(DocumentPane pane, PointerRoutedEventArgs args)
    {
        if (pane.FigureDrag is not { } drag || drag.Pointer != args.Pointer.PointerId)
        {
            return;
        }
        var pointer = PointerOnPage(pane, args);
        CancelFigureDrag(pane);
        pane.PdfCanvas.ReleasePointerCapture(args.Pointer);
        args.Handled = true;
        if (Vector2.DistanceSquared(pointer, drag.Start) < 16 || pane.View != DocumentView.Word ||
            pane.RequestedPage != drag.Page.Page || latexDraft is not null ||
            !Matrix3x2.Invert(pane.PdfTransform, out var inverse))
        {
            return;
        }
        var position = Vector2.Transform(pointer, inverse);
        if (!IsWithinPage(drag.Page, position))
        {
            return;
        }
        await RunFileOperation(async () =>
        {
            var revision = document.MoveFigure(drag.Page, drag.Figure.Asset, position.X, position.Y);
            if (revision != drag.Page.Revision)
            {
                await AcademicChanged("Figura reubicada.", reuseThumbnails: true);
                LinkSourceSelection(asset: drag.Figure.Asset);
                await SaveProjectAssets();
            }
        });
    }

    private static bool IsWithinPage(PdfPreview page, Vector2 point) =>
        float.IsFinite(point.X) && float.IsFinite(point.Y) &&
        point.X >= 0 && point.X <= page.Width && point.Y >= 0 && point.Y <= page.Height;

    private static void CancelFigureDrag(DocumentPane pane)
    {
        pane.FigureDrag = null;
        pane.FigureDropGuide.Visibility = Visibility.Collapsed;
    }
}
