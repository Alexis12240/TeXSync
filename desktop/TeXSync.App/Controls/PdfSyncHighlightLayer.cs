// SPDX-License-Identifier: Apache-2.0
using Microsoft.Graphics.Canvas;
using TeXSync.Interop;
using Windows.Foundation;
using Windows.UI;

namespace TeXSync.App.Controls;

internal sealed class PdfSyncHighlightLayer
{
    internal IReadOnlyList<PdfSyncRect> PinnedHighlight { get; set; } = [];
    internal IReadOnlyList<PdfSyncRect> ForwardPulse { get; set; } = [];
    internal Rect? DragMarquee { get; set; }
    internal float PulseOpacity { get; set; }

    internal void Clear()
    {
        PinnedHighlight = ForwardPulse = [];
        DragMarquee = null;
        PulseOpacity = 0;
    }

    internal void Draw(CanvasDrawingSession drawing, Rect invalidated, Func<PdfSyncRect, Rect?> project)
    {
        DrawRects(PinnedHighlight, Color.FromArgb(92, 255, 216, 40), Color.FromArgb(218, 220, 146, 15));
        if (PulseOpacity > 0)
        {
            DrawRects(ForwardPulse, Color.FromArgb((byte)(82 * PulseOpacity), 57, 153, 255),
                Color.FromArgb((byte)(222 * PulseOpacity), 42, 135, 254));
        }
        if (DragMarquee is { } marquee)
        {
            drawing.FillRectangle(marquee, Color.FromArgb(45, 57, 153, 255));
            drawing.DrawRectangle(marquee, Color.FromArgb(200, 42, 135, 254), 1.25f);
        }

        void DrawRects(IReadOnlyList<PdfSyncRect> matches, Color fill, Color stroke)
        {
            foreach (var match in matches)
            {
                if (project(match) is not { } rect || rect.Right < invalidated.Left || rect.Left > invalidated.Right ||
                    rect.Bottom < invalidated.Top || rect.Top > invalidated.Bottom) continue;
                drawing.FillRoundedRectangle(rect, 2, 2, fill);
                drawing.DrawRoundedRectangle(rect, 2, 2, stroke, 1.25f);
            }
        }
    }
}
