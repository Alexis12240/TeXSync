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

        /// <summary>Manda <c>geometry</c>: lo que no se dice sale de sus proporciones y no de las de la clase.</summary>
        public bool ByGeometry { get; private set; }

        public Dictionary<string, double> Sides { get; } = new(StringComparer.Ordinal);

        /// <summary>Parte de la hoja que ocupa el texto, y del espacio libre, el margen interior y el superior.</summary>
        public double? WidthShare { get; private set; }

        public double? HeightShare { get; private set; }

        public double? InnerShare { get; private set; }

        public double? TopShare { get; private set; }

        public bool IncludesHeader { get; private set; }

        public bool IncludesFooter { get; private set; }

        public PageMeasures With(string options, LatexReader reader)
        {
            ByGeometry = true;
            foreach (var (key, value) in SplitOptions(options))
            {
                var on = value is "" or "true";
                var values = value.Split(',', StringSplitOptions.TrimEntries);
                switch (key)
                {
                    case "paper" or "papername":
                        ApplyPaper(value);
                        break;
                    case "landscape" or "portrait":
                        Landscape = on == (key == "landscape");
                        break;
                    case "twoside":
                        (reader._twoSided, reader._asymmetric) = (on, false);
                        break;
                    case "asymmetric" when on:
                        reader._twoSided = reader._asymmetric = true;
                        break;
                    case "includehead":
                        IncludesHeader = on;
                        break;
                    case "includefoot":
                        IncludesFooter = on;
                        break;
                    case "includeheadfoot" or "includeall":
                        IncludesHeader = IncludesFooter = on;
                        break;
                    case "scale":
                        (WidthShare, HeightShare) = (Factor(values[0]), Factor(values[^1]));
                        break;
                    case "hscale":
                        WidthShare = Factor(value);
                        break;
                    case "vscale":
                        HeightShare = Factor(value);
                        break;
                    case "marginratio" or "ratio":
                        (InnerShare, TopShare) = (Share(values[0]), Share(values[^1]));
                        break;
                    case "hmarginratio" or "hratio":
                        InnerShare = Share(value);
                        break;
                    case "vmarginratio" or "vratio":
                        TopShare = Share(value);
                        break;
                    case "centering" when on:
                        InnerShare = TopShare = 0.5;
                        break;
                    case "hcentering" when on:
                        InnerShare = 0.5;
                        break;
                    case "vcentering" when on:
                        TopShare = 0.5;
                        break;
                    case "lines" when Factor(value) is { } lines:
                        Sides["height"] = ((lines - 1) * reader.NormalLine) + reader.NormalSize;
                        break;
                    case "divide":
                        Divide(values, reader, "left", "width", "right");
                        Divide(values, reader, "top", "height", "bottom");
                        break;
                    case "hdivide":
                        Divide(values, reader, "left", "width", "right");
                        break;
                    case "vdivide":
                        Divide(values, reader, "top", "height", "bottom");
                        break;
                    case "margin":
                        Divide([values[0], values[^1], values[0], values[^1]], reader, "left", "top", "right", "bottom");
                        break;
                    case "hmargin":
                        Divide([values[0], values[^1]], reader, "left", "right");
                        break;
                    case "vmargin":
                        Divide([values[0], values[^1]], reader, "top", "bottom");
                        break;
                    case "total" or "text" or "body":
                        Divide([values[0], values[^1]], reader, "width", "height");
                        break;
                    case "papersize":
                        Divide([values[0], values[^1]], reader, "paperwidth", "paperheight");
                        break;
                    default:
                        ApplyPaper(key);
                        if (value.Length > 0)
                        {
                            Divide([value], reader, key switch
                            {
                                "lmargin" or "inner" => "left",
                                "rmargin" or "outer" => "right",
                                "tmargin" => "top",
                                "bmargin" => "bottom",
                                "textwidth" or "totalwidth" => "width",
                                "textheight" or "totalheight" => "height",
                                "head" => "headheight",
                                "foot" => "footskip",
                                _ => key,
                            });
                        }

                        break;
                }
            }

            return this;
        }

        private static double? Factor(string value) =>
            double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var factor) && factor > 0 ? factor : null;

        /// <summary>«2:3» es que el primer margen se lleva dos quintos del espacio libre.</summary>
        private static double? Share(string ratio) => ratio.Split(':') is [var a, var b] && Factor(a) is { } first && Factor(b) is { } second ? first / (first + second) : null;

        private void Divide(string[] values, LatexReader reader, params ReadOnlySpan<string> sides)
        {
            for (var i = 0; i < Math.Min(values.Length, sides.Length); i++)
            {
                if (reader.Measure(values[i]) is { } points && values[i] != "*")
                {
                    Sides[sides[i]] = points;
                }
            }
        }

        public void ApplyPaper(string option)
        {
            if (PaperSize.OfLatex(option) is { } paper)
            {
                Paper = (paper.Width * 72 / 25.4, paper.Height * 72 / 25.4);
                Sides.Remove("paperwidth");
                Sides.Remove("paperheight");
            }

            Landscape |= option == "landscape";
        }
    }

    private readonly PageMeasures _paper = new();

    /// <summary>De la última página que se midió: lo que separa el encabezado del texto y la línea del pie del final del texto.</summary>
    private double _headSep = 25, _footSkip = 30;

    private double _textWidth = 345;
    private double _textHeight = 550;
    private PageSetup _page = PageSetup.Default;

    /// <summary>Opciones de la clase: a dos caras y a dos columnas.</summary>
    private bool _twoSided, _twoColumn;

    /// <summary>A dos caras, pero con los márgenes siempre en el mismo lado.</summary>
    private bool _asymmetric;

    private bool _gutterAtTop;

    private PageSetup PageOf(PageMeasures measures)
    {
        var sides = measures.Sides;
        double? Side(string side) => sides.TryGetValue(side, out var value) ? value : null;
        var paper = (Width: Side("paperwidth") ?? measures.Paper.Width, Height: Side("paperheight") ?? measures.Paper.Height);
        paper = measures.Landscape ? (paper.Height, paper.Width) : paper;
        var (classWidth, classHeight) = _fontSize switch { 10 => (345d, 550d), 11 => (360, 541), _ => (390, 548) };
        classWidth = _twoColumn ? Math.Min(paper.Width - 144, (2 * classWidth) + 10) : classWidth;

        // La encuadernación por arriba, y la que no cambia de lado, se escriben como una hoja útil más pequeña.
        var atTop = Math.Max(0, Side("layoutvoffset") ?? 0);
        _gutterAtTop |= atTop > 0;
        var gutter = atTop > 0 ? atTop : Math.Max(0, Side("bindingoffset") ?? Side("layouthoffset") ?? 0);
        var (sheetWidth, sheetHeight) = (paper.Width - (atTop > 0 ? 0 : gutter), paper.Height - atTop);

        // geometry deja libre tres décimas de la hoja si no se dan las medidas; las clases tienen las suyas y centran el texto.
        var mirrored = _twoSided && !_asymmetric;
        var (width, height) = measures.ByGeometry
            ? (Side("width") ?? measures.WidthShare * sheetWidth, Side("height") ?? measures.HeightShare * sheetHeight)
            : (Side("width") ?? classWidth, Side("height") ?? classHeight);
        var (left, right) = Free(sheetWidth, Side("left"), width, Side("right"), measures.InnerShare, _twoSided && (measures.ByGeometry || mirrored) ? 0.4 : 0.5);
        var (top, bottom) = Free(sheetHeight, Side("top"), height, Side("bottom"), measures.TopShare, measures.ByGeometry ? 0.4 : 0.5);
        var isKoma = _class.StartsWith("scr", StringComparison.Ordinal);
        var (headHeight, headSep, footSkip) = (Side("headheight") ?? 12, Side("headsep") ?? (isKoma ? NormalLine : _class is "book" ? BySize(18, 20, 20) : 25), Side("footskip") ?? (isKoma ? 3.5 * NormalLine : 30));
        (_headSep, _footSkip) = (headSep, footSkip);
        top += measures.IncludesHeader ? headHeight + headSep : 0;
        bottom += measures.IncludesFooter ? footSkip : 0;

        // Las longitudes de LaTeX se miden desde una pulgada del borde.
        if (Side("oddsidemargin") is { } odd)
        {
            var text = paper.Width - gutter - left - right;
            left = 72 + odd - gutter;
            right = mirrored && Side("evensidemargin") is { } even ? 72 + even : paper.Width - gutter - left - text;
        }

        if (Side("topmargin") is { } above)
        {
            var text = paper.Height - top - bottom;
            top = 72 + above + headHeight + headSep;
            bottom = paper.Height - top - text;
        }

        (left, right, top, bottom) = (Math.Max(0, left), Math.Max(0, right), Math.Max(0, top), Math.Max(0, bottom));
        var header = Side("headsep") is not null || Side("topmargin") is not null ? top - headSep - headHeight : Math.Min(36, top / 2);
        var footer = Side("footskip") is not null ? bottom - footSkip : Math.Max(Math.Min(36, bottom / 2), bottom - 30);
        return new PageSetup(
            Length.FromPoints(paper.Width), Length.FromPoints(paper.Height), paper.Width > paper.Height ? PageOrientation.Landscape : PageOrientation.Portrait,
            new PageMargins(Length.FromPoints(top), Length.FromPoints(right), Length.FromPoints(bottom), Length.FromPoints(left), Length.FromPoints(Math.Max(0, header)), Length.FromPoints(Math.Max(0, footer)), Length.FromPoints(gutter)));
    }

    /// <summary>
    /// Los dos márgenes de una dirección, como los completa <c>geometry</c>: lo que falta sale de las otras medidas y, si no
    /// bastan, de la proporción entre los márgenes.
    /// </summary>
    /// <param name="given">Proporción que se pidió para el primero; <c>null</c> si vale la normal, <paramref name="usual"/>.</param>
    private static (double First, double Second) Free(double sheet, double? first, double? text, double? second, double? given, double usual) => (first, text, second, given) switch
    {
        ({ } a, _, { } b, _) => (a, b),
        ({ } a, { } t, null, _) => (a, sheet - t - a),
        (null, { } t, { } b, _) => (sheet - t - b, b),
        ({ } a, null, null, { } share) => (a, a * (1 - share) / share),
        (null, null, { } b, { } share) => (b * share / (1 - share), b),
        ({ } a, null, null, null) => (a, sheet * 0.3 * usual),
        (null, null, { } b, null) => (sheet * 0.3 * usual, b),
        _ when (sheet - (text ?? sheet * 0.7)) is var free => (free * (given ?? usual), free * (1 - (given ?? usual))),
        _ => (0, 0),
    };

    /// <summary>Lo que sigue va en esta página: también cambia lo que miden <c>\textwidth</c> y <c>\textheight</c>.</summary>
    private void Turn(PageSetup page)
    {
        _page = page;
        _textWidth = Math.Max(72, page.TextWidth(new PageBinding(GutterAtTop: _gutterAtTop)).Points);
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
