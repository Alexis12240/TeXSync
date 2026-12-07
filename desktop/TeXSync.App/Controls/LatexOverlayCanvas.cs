// SPDX-License-Identifier: Apache-2.0
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Text;
using TeXSync.Core.Services;
using TeXSync.Interop;
using Windows.Foundation;
using Windows.UI;

namespace TeXSync.App;

internal readonly record struct LatexOverlayMark(SourceTextRange Range, LatexEditorSeverity Severity);

internal static class LatexOverlayCanvas
{
    internal static void Draw(DocumentPane pane, CanvasControl canvas, CanvasDrawingSession drawing, Color muted, Color accent)
    {
        if (pane.View != DocumentView.Latex || pane.Code.ActualHeight <= 0)
        {
            return;
        }
        var editor = pane.Code;
        var origin = editor.TransformToVisual(canvas).TransformPoint(new Point(0, 0));
        var offset = new Point(
            origin.X + editor.Padding.Left - (pane.CodeScroll?.HorizontalOffset ?? 0),
            origin.Y + editor.Padding.Top - (pane.CodeScroll?.VerticalOffset ?? 0));
        var document = editor.Document;
        var positions = pane.CodeLineStarts;
        const PointOptions coordinates = PointOptions.ClientCoordinates | PointOptions.AllowOffClient;

        // The text host reports unscrolled document positions. Find the first visible logical line.
        var first = 0;
        var limit = positions.Length;
        while (first < limit)
        {
            var middle = first + (limit - first) / 2;
            var at = positions[middle];
            document.GetRange(at, at).GetRect(coordinates | PointOptions.Start, out var bounds, out _);
            if (bounds.Bottom + offset.Y < 0)
            {
                first = middle + 1;
            }
            else
            {
                limit = middle;
            }
        }

        using var font = new CanvasTextFormat
        {
            FontFamily = editor.FontFamily.Source,
            FontSize = (float)editor.FontSize,
            HorizontalAlignment = CanvasHorizontalAlignment.Right,
            VerticalAlignment = CanvasVerticalAlignment.Center,
        };
        for (var line = first; line < positions.Length && line - first < 180; line++)
        {
            if (pane.CodeFold is { } fold && line + 1 >= fold.FirstLine && line + 1 <= fold.LastLine)
            {
                continue;
            }
            var at = positions[line];
            document.GetRange(at, at).GetRect(coordinates | PointOptions.Start, out var box, out _);
            if (box.Top + offset.Y > canvas.ActualHeight)
            {
                break;
            }
            if (box.Bottom + offset.Y > 0 && box.Height > 0)
            {
                drawing.DrawText((line + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    new Rect(0, box.Top + offset.Y, Math.Max(1, origin.X - 9), box.Height), muted, font);
            }
        }

        using var clip = drawing.CreateLayer(1, new Rect(origin.X, origin.Y, editor.ActualWidth, editor.ActualHeight));
        if (pane.SourceHighlight is { } highlight)
        {
            var band = accent;
            band.A = 58;
            DrawRange(highlight.Range, box => drawing.FillRectangle(box, band));
        }
        foreach (var mark in pane.LatexMarks)
        {
            var color = mark.Severity switch
            {
                LatexEditorSeverity.Error => Color.FromArgb(255, 229, 82, 85),
                LatexEditorSeverity.Warning => Color.FromArgb(255, 202, 129, 21),
                _ => accent,
            };
            DrawRange(mark.Range, box =>
            {
                var y = (float)box.Bottom - 1;
                var firstX = (float)Math.Max(box.Left, origin.X);
                var end = (float)Math.Min(box.Right, origin.X + editor.ActualWidth);
                for (var x = firstX; x < end; x += 4)
                {
                    drawing.DrawLine(x, y, Math.Min(x + 2, end), y - 1.5f, color);
                    if (x + 2 < end)
                    {
                        drawing.DrawLine(x + 2, y - 1.5f, Math.Min(x + 4, end), y, color);
                    }
                }
            });
        }

        void DrawRange(SourceTextRange range, Action<Rect> draw)
        {
            var end = range.Start + range.Length;
            var at = range.Start;
            while (at < end)
            {
                var line = Array.BinarySearch(positions, at);
                line = line < 0 ? ~line : line + 1;
                var next = line < positions.Length ? Math.Min(end, positions[line]) : end;
                var textEnd = line < positions.Length && next == positions[line] ? next - 1 : next;
                if (textEnd > at)
                {
                    document.GetRange(at, textEnd).GetRect(coordinates, out var box, out _);
                    if (box.Bottom + offset.Y > 0 && box.Top + offset.Y < canvas.ActualHeight && box.Height > 0)
                    {
                        draw(new Rect(box.X + offset.X, box.Y + offset.Y, Math.Max(5, box.Width), box.Height));
                    }
                }
                at = next;
            }
        }
    }
}
