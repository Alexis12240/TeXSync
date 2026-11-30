// SPDX-License-Identifier: Apache-2.0
namespace TeXSync.Core.Services;

public readonly record struct PdfPageSize(double Width, double Height);
public readonly record struct PdfPageBounds(double X, double Y, double Width, double Height)
{
    public double Bottom => Y + Height;
    public bool Contains(double x, double y) => x >= X && x <= X + Width && y >= Y && y <= Bottom;
}

public readonly record struct PdfScrollAnchor(int PageIndex, double NormalizedOffsetY);

public sealed class PdfViewportLayout
{
    private const double Gap = 12;
    private readonly PdfPageBounds[] pages;
    private readonly double[] rowStarts;
    private readonly int columns;

    public PdfViewportLayout(IReadOnlyList<PdfPageSize> sizes, double viewportWidth, double viewportHeight,
        bool fitPage, bool facingPages)
    {
        columns = facingPages ? 2 : 1;
        pages = new PdfPageBounds[sizes.Count];
        rowStarts = new double[(sizes.Count + columns - 1) / columns];
        Width = Math.Max(1, viewportWidth);
        var top = Gap;
        for (var i = 0; i < pages.Length; i += columns)
        {
            var count = Math.Min(columns, pages.Length - i);
            var first = sizes[i];
            var second = count == 2 ? sizes[i + 1] : default;
            var maxHeight = Math.Max(first.Height, second.Height);
            var scale = Math.Max(.01, (Width - Gap * (count + 1)) / (first.Width + second.Width));
            if (fitPage) scale = Math.Min(scale, Math.Max(.01, (viewportHeight - Gap * 2) / maxHeight));
            var left = (Width - (first.Width + second.Width) * scale - (count - 1) * Gap) / 2;
            rowStarts[i / columns] = top;
            pages[i] = new(left, top, first.Width * scale, first.Height * scale);
            if (count == 2)
            {
                pages[i + 1] = new(left + pages[i].Width + Gap, top, second.Width * scale, second.Height * scale);
            }
            top += maxHeight * scale + Gap;
        }
        Height = top;
    }

    public int Count => pages.Length;
    public double Width { get; }
    public double Height { get; }
    public PdfPageBounds this[int page] => pages[page];

    public int PageAt(double x, double y)
    {
        var page = FirstPageInRow(y);
        if (page < 0) return -1;
        for (var index = page; index < Math.Min(Count, page + columns); index++)
        {
            if (pages[index].Contains(x, y)) return index;
        }
        return -1;
    }

    public int FirstPageInRow(double y)
    {
        if (Count == 0) return -1;
        var row = Array.BinarySearch(rowStarts, y);
        return Math.Max(0, row >= 0 ? row : ~row - 1) * columns;
    }

    public (int First, int End) PageRange(double y, double height, int extraRows = 0)
    {
        if (Count == 0) return (0, 0);
        return (Math.Max(0, FirstPageInRow(y) - columns * extraRows),
            Math.Min(Count, FirstPageInRow(y + height) + columns * (1 + extraRows)));
    }

    public PdfScrollAnchor Capture(double y)
    {
        if (Count == 0) return default;
        var page = FirstPageInRow(y);
        return new(page, (y - pages[page].Y) / pages[page].Height);
    }

    public double Restore(PdfScrollAnchor anchor)
    {
        if (Count == 0) return 0;
        var page = pages[Math.Clamp(anchor.PageIndex, 0, Count - 1)];
        return Math.Max(0, page.Y + page.Height * anchor.NormalizedOffsetY);
    }

    public static uint RasterBucket(PdfPageBounds bounds, double rasterizationScale, double zoom)
    {
        var scale = Math.Min(rasterizationScale * zoom, 4096 / Math.Max(bounds.Width, bounds.Height));
        var limit = Math.Floor(4096 * bounds.Width / Math.Max(bounds.Width, bounds.Height));
        var width = Math.Ceiling(bounds.Width * scale / 64) * 64;
        return (uint)Math.Max(1, Math.Min(width, limit));
    }
}
