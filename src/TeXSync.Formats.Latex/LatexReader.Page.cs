using TeXSync.Model;

namespace TeXSync.Formats.Latex;

/// <summary>Tamaño de la página y márgenes: las opciones de la clase, <c>geometry</c> y las longitudes de LaTeX.</summary>
internal sealed partial class LatexReader
{
    /// <summary>Medidas de la página según se van dando: papel y lados en puntos.</summary>
    private sealed class PageMeasures
    {
        public (double Width, double Height) Paper { get; set; } = (612, 792);

        public bool Landscape { get; set; }

        public Dictionary<string, double> Sides { get; } = new(StringComparer.Ordinal);

        public PageMeasures With(string options, LatexReader reader)
        {
            foreach (var (key, value) in SplitOptions(options))
            {
                ApplyPaper(key == "paper" ? value : key);
                if (value.Length == 0 || reader.Measure(value) is not { } points)
                {
                    continue;
                }

                foreach (var side in key switch
                {
                    "margin" => ["left", "right", "top", "bottom"],
                    "hmargin" => ["left", "right"],
                    "vmargin" => ["top", "bottom"],
                    "lmargin" or "inner" => ["left"],
                    "rmargin" or "outer" => ["right"],
                    "tmargin" => ["top"],
                    "bmargin" => ["bottom"],
                    "textwidth" => ["width"],
                    "textheight" => ["height"],
                    _ => (string[])[key],
                })
                {
                    Sides[side] = points;
                }
            }

            return this;
        }

        public void ApplyPaper(string option)
        {
            Paper = option switch
            {
                "a4paper" or "a4" => (595.3, 841.9),
                "letterpaper" or "letter" => (612, 792),
                "legalpaper" => (612, 1008),
                "a5paper" => (419.5, 595.3),
                "b5paper" => (498.9, 708.7),
                "executivepaper" => (522, 756),
                _ => Paper,
            };
            Landscape |= option == "landscape";
        }
    }

    private readonly PageMeasures _paper = new();
    private double _textWidth = 345;
    private double _textHeight = 550;
    private PageSetup _page = PageSetup.Default;

    /// <summary>Opciones de la clase: a dos caras y a dos columnas.</summary>
    private bool _twoSided, _twoColumn;

    private PageSetup PageOf(PageMeasures measures)
    {
        var sides = measures.Sides;
        var paper = measures.Paper;
        if (measures.Landscape)
        {
            paper = (Math.Max(paper.Width, paper.Height), Math.Min(paper.Width, paper.Height));
        }

        paper = (sides.GetValueOrDefault("paperwidth", paper.Width), sides.GetValueOrDefault("paperheight", paper.Height));
        var (classWidth, classHeight) = _fontSize switch { 10 => (345d, 550d), 11 => (360, 541), _ => (390, 548) };
        classWidth = _twoColumn ? Math.Min(paper.Width - 144, (2 * classWidth) + 10) : classWidth;
        var width = sides.GetValueOrDefault("width", classWidth);
        var height = sides.GetValueOrDefault("height", classHeight);
        double? Side(string side) => sides.TryGetValue(side, out var value) ? value : null;

        // LaTeX centra la caja de texto de las clases estándar; geometry manda si da los márgenes.
        var left = Side("left") ?? (Side("right") is { } r ? paper.Width - width - r : (paper.Width - width) / 2);
        var right = Side("right") ?? paper.Width - width - left;
        var top = Side("top") ?? (Side("bottom") is { } b ? paper.Height - height - b : (paper.Height - height) / 2);
        var bottom = Side("bottom") ?? paper.Height - height - top;
        (left, right, top, bottom) = (Math.Max(0, left), Math.Max(0, right), Math.Max(0, top), Math.Max(0, bottom));
        var header = Side("headsep") is { } headSep ? top - headSep - sides.GetValueOrDefault("headheight", 12) : Math.Min(36, top / 2);
        var footer = Side("footskip") is { } footSkip ? bottom - footSkip : Math.Max(Math.Min(36, bottom / 2), bottom - 30);
        return new PageSetup(
            Length.FromPoints(paper.Width), Length.FromPoints(paper.Height), paper.Width > paper.Height ? PageOrientation.Landscape : PageOrientation.Portrait,
            new PageMargins(Length.FromPoints(top), Length.FromPoints(right), Length.FromPoints(bottom), Length.FromPoints(left), Length.FromPoints(Math.Max(0, header)), Length.FromPoints(Math.Max(0, footer)), Length.Zero));
    }

    /// <summary>Lo que sigue va en esta página: también cambia lo que miden <c>\textwidth</c> y <c>\textheight</c>.</summary>
    private void Turn(PageSetup page)
    {
        _page = page;
        _textWidth = Math.Max(72, (page.Width - page.Margins.Left - page.Margins.Right).Points);
        _textHeight = Math.Max(72, (page.Height - page.Margins.Top - page.Margins.Bottom).Points);
    }

    /// <summary>
    /// La página de <c>landscape</c>: lscape gira el texto un cuarto de vuelta, así que lo de arriba queda en el margen
    /// izquierdo de la hoja.
    /// </summary>
    private static PageSetup Rotated(PageSetup page)
    {
        var margins = page.Margins;
        return page with
        {
            Width = page.Height,
            Height = page.Width,
            Orientation = page.Height > page.Width ? PageOrientation.Landscape : PageOrientation.Portrait,
            Margins = margins with
            {
                Top = margins.Left,
                Right = margins.Top,
                Bottom = margins.Right,
                Left = margins.Bottom,
                Header = Length.FromPoints(Math.Min(36, margins.Left.Points / 2)),
                Footer = Length.FromPoints(Math.Min(36, margins.Right.Points / 2)),
            },
        };
    }
}
