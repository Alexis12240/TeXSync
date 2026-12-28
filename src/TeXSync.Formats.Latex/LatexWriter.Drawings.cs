using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

// Objetos: imágenes sueltas, cuadros de texto, formas y grupos. Se dibujan con TikZ en puntos de la forma (x hacia la
// derecha, y hacia abajo); los que van delante o detrás del texto se ponen en su sitio de la página.
internal sealed partial class LatexWriter
{
    /// <summary>Lo que sube la primera línea de un párrafo desde su base: desde ahí mide Word los objetos anclados a él.</summary>
    internal const double AnchorAscent = 9;

    /// <summary>
    /// Las capas de detrás y de delante del texto. El objeto se dibuja cuando sale la página en la que quedó su ancla
    /// (la dice el <c>.aux</c> en la segunda compilación), debajo o encima de todo; <c>\Ancla</c> es el punto del texto donde está.
    /// </summary>
    private const string Layers = """
        \makeatletter
        \newcounter{capa}
        \newcommand{\DetrasDelTexto}[1]{\capa@guarda{background}{#1}}
        \newcommand{\DelanteDelTexto}[1]{\capa@guarda{foreground}{#1}}
        \newcommand{\capa@guarda}[2]{\leavevmode\stepcounter{capa}\edef\capa@n{\arabic{capa}}%
          \tikz[remember picture,overlay]\coordinate (capa\capa@n);%
          \expandafter\gdef\csname capa@c@\capa@n\endcsname{#2}%
          \begingroup\edef\capa@x{\endgroup\write\noexpand\@auxout{\string\capa@pagina{\capa@n}{\noexpand\the\noexpand\ReadonlyShipoutCounter}}%
            \noexpand\AddToHook{shipout/#1}{\noexpand\capa@dibuja{\capa@n}}}\capa@x}
        \newcommand{\capa@pagina}[2]{\expandafter\gdef\csname capa@p@#1\endcsname{#2}}
        \newcommand{\capa@dibuja}[1]{\ifcsname capa@p@#1\endcsname\ifnum\csname capa@p@#1\endcsname=\ReadonlyShipoutCounter\relax
          \put(0,0){\def\Ancla{capa#1}\normalfont\normalsize\csname capa@c@#1\endcsname}\fi\fi}
        \makeatother
        """;

    /// <summary>Se escribe un encabezado o un pie: se repite en cada página y ya queda debajo del cuerpo.</summary>
    private bool _inStory;

    /// <summary>Una imagen suelta o una forma en su sitio: dentro de la línea, con el texto alrededor, en su renglón o en una capa.</summary>
    private string Placed(string inline, string body, Length width, Length height, FloatingPlacement? placement, double available)
    {
        if (placement is null)
        {
            return inline;
        }

        if (_inStory || placement.Wrap is TextWrap.InFrontOfText or TextWrap.BehindText)
        {
            return Layer(body, width.Points, height.Points, placement);
        }

        if (InColumns || available < _textWidth * 0.9 || width.Points > available * 0.85)
        {
            Warn("objeto con el texto alrededor en una columna o una tabla: en LaTeX va en línea");
            return inline;
        }

        var left = placement.OffsetX is { } x ? x.Points - (placement.HorizontalFrame == AnchorFrame.Page ? LeftEdge : 0) : 0;
        var side = placement.OffsetX is null ? placement.AlignX : Math.Abs(left + (width.Points / 2) - (_textWidth / 2)) < _textWidth * 0.08 ? PositionAlignment.Center
            : left + (width.Points / 2) < _textWidth / 2 ? PositionAlignment.Start : PositionAlignment.End;
        if (placement.Wrap == TextWrap.TopAndBottom || side == PositionAlignment.Center)
        {
            var environment = side switch { PositionAlignment.Center => "center", PositionAlignment.End or PositionAlignment.Outside => "flushright", _ => "flushleft" };
            return "\\begin{" + environment + "}\n" + inline + "\n\\end{" + environment + "}\n";
        }

        Use("wrapfig");
        var at = side is PositionAlignment.End or PositionAlignment.Outside ? "r" : "l";
        return InFigure
            ? FigureSide + "{" + at + "}{" + Number(width.Points) + "bp}" + inline
            : "\\begin{wrapfigure}{" + at + "}{" + Number(width.Points) + "bp}\n" + inline + "\n\\end{wrapfigure}\n";
    }

    /// <summary>Un dibujo en su sitio de la página, sin ocupar lugar en el texto.</summary>
    private string Layer(string body, double width, double height, FloatingPlacement placement)
    {
        UseTikz();
        var (margins, page) = (_page.Margins, (Width: _page.Width.Points, Height: _page.Height.Points));
        static double Along(double start, double length, double size, Length? offset, PositionAlignment alignment) => start + (offset?.Points ?? alignment switch
        {
            PositionAlignment.Center => (length - size) / 2,
            PositionAlignment.End or PositionAlignment.Outside => length - size,
            _ => 0,
        });

        var left = placement.HorizontalFrame == AnchorFrame.Page ? 0 : LeftEdge;
        var x = Along(left, placement.HorizontalFrame == AnchorFrame.Page ? page.Width : page.Width - left - margins.Right.Points, width, placement.OffsetX, placement.AlignX);
        var anchored = false;
        double y;
        switch (placement.VerticalFrame)
        {
            case AnchorFrame.Page:
                y = Along(0, page.Height, height, placement.OffsetY, placement.AlignY);
                break;
            case AnchorFrame.Margin:
                y = Along(margins.Top.Points, page.Height - margins.Top.Points - margins.Bottom.Points, height, placement.OffsetY, placement.AlignY);
                break;
            case var _ when _inStory:
                y = Along(_inFooter ? page.Height - margins.Footer.Points - BaseLine : margins.Header.Points, 0, 0, placement.OffsetY, PositionAlignment.None);
                break;
            default:
                anchored = true;
                y = (placement.OffsetY?.Points ?? 0) - AnchorAscent;
                break;
        }

        var drawing = "\\begin{tikzpicture}[remember picture,overlay,shift={([xshift=" + Number(x) + "bp,yshift=" + Number(-y) + "bp]current page.north west" + (anchored ? " |- \\Ancla" : string.Empty) + ")},x=1bp,y=-1bp]\n"
            + body + "\\end{tikzpicture}";
        if (_inStory)
        {
            return drawing;
        }

        Define(Layers.ReplaceLineEndings("\n"));
        return (placement.Wrap == TextWrap.BehindText ? "\\DetrasDelTexto{%\n" : "\\DelanteDelTexto{%\n") + drawing + "}";
    }

    private bool _inFooter;

    private void UseTikz()
    {
        Use("tikz");
        Define("\\usetikzlibrary{arrows.meta,babel}");
    }

    /// <summary>Una imagen como parte de un dibujo.</summary>
    private static string PictureNode(string picture, double x, double y) =>
        "\\node[anchor=north west,inner sep=0pt] at (" + Number(x) + "," + Number(y) + ") {" + picture + "};\n";

    private string ShapeContent(Shape shape, double available)
    {
        var body = new StringBuilder();
        Draw(body, shape, 0, 0);
        if (body.Length == 0)
        {
            return string.Empty;
        }

        UseTikz();
        var inline = "\\begin{tikzpicture}[x=1bp,y=-1bp,baseline=(current bounding box.south)]\n\\useasboundingbox (0,0) rectangle (" + Number(shape.Width.Points) + "," + Number(shape.Height.Points) + ");\n" + body + "\\end{tikzpicture}";
        if (shape.Width.Points > available + 1)
        {
            Use("graphicx");
            inline = "\\resizebox{\\linewidth}{!}{" + inline + "}";
        }

        return Placed(inline, body.ToString(), shape.Width, shape.Height, shape.Floating, available);
    }

    /// <summary>Dibuja una forma y las de su grupo con su esquina en (<paramref name="x"/>, <paramref name="y"/>).</summary>
    private void Draw(StringBuilder tex, Shape shape, double x, double y)
    {
        var (width, height) = (shape.Width.Points, shape.Height.Points);
        var before = tex.Length;
        if (shape.Rotation != 0)
        {
            tex.Append(Invariant($"\\begin{{scope}}[rotate around={{{Number(-shape.Rotation)}:({Number(x + (width / 2))},{Number(y + (height / 2))})}},transform shape]\n"));
        }

        var start = tex.Length;
        var contours = Contours(shape, x, y);
        if (shape.Geometry != ShapeGeometry.Line || !shape.Paths.IsEmpty)
        {
            Fill(tex, shape, contours, x, y);
        }

        foreach (var child in shape.Children.Concat(shape.Diagram))
        {
            Draw(tex, child, x + child.X.Points, y + child.Y.Points);
        }

        if (shape.Picture is { } picture && Picture(picture, shape.Width, shape.Height, shape.Crop, double.MaxValue) is { Length: > 0 } graphic)
        {
            tex.Append(PictureNode(graphic, x, y));
        }

        if (shape.Chart is { } chart)
        {
            if (_painter?.Draw(chart, shape.Width, shape.Height) is { } png)
            {
                Use("graphicx");
                tex.Append(PictureNode("\\includegraphics[width=" + Number(width) + "bp,height=" + Number(height) + "bp]{" + NextFigure("png", png) + "}", x, y));
            }
            else
            {
                Warn("gráfico sin su imagen: se omite");
            }
        }

        Text(tex, shape, x, y);
        if (shape.Line is { } line && IsColor(line))
        {
            var arrows = (shape.HeadArrow, shape.TailArrow) switch { (true, true) => "<->,", (true, false) => "<-,", (false, true) => "->,", _ => string.Empty };
            var tip = Math.Max(shape.LineWidth * 3, 4.5);
            foreach (var (path, _, stroked) in contours)
            {
                if (stroked)
                {
                    tex.Append("\\draw[").Append(arrows).Append(arrows.Length > 0 ? ">={Triangle[length=" + Number(tip) + "bp,width=" + Number(tip) + "bp]}," : string.Empty)
                        .Append("draw=").Append(Color(line)).Append(",line width=").Append(Number(Math.Max(shape.LineWidth, 0.25))).Append("bp] ").Append(path).Append(";\n");
                }
            }
        }

        if (tex.Length == start)
        {
            tex.Length = before;
        }
        else if (shape.Rotation != 0)
        {
            tex.Append("\\end{scope}\n");
        }
    }

    /// <summary>Un color como expresión de xcolor, sin tener que darle nombre.</summary>
    private static string Color(string hex)
    {
        var value = Convert.ToInt32(hex, 16);
        return Invariant($"{{rgb,255:red,{value >> 16};green,{(value >> 8) & 255};blue,{value & 255}}}");
    }

    private void Fill(StringBuilder tex, Shape shape, List<(string Path, bool Filled, bool Stroked)> contours, double x, double y)
    {
        string? options = null;
        string? picture = null;
        if (shape.FillPicture is { } resource)
        {
            picture = Picture(resource, shape.Width, shape.Height, null, double.MaxValue);
            if (shape.FillTiled)
            {
                Warn("relleno de imagen en mosaico: en LaTeX se estira a toda la forma");
            }
        }
        else if (shape.Gradient is { Stops: [var first, .., var last] } gradient && IsColor(first.Color) && IsColor(last.Color))
        {
            var middle = gradient.Stops.Length > 2 && gradient.Stops[gradient.Stops.Length / 2].Color is var between && IsColor(between) ? between : null;
            options = gradient.Radial
                ? "inner color=" + Color(first.Color) + ",outer color=" + Color(last.Color)
                : "top color=" + Color(first.Color) + ",bottom color=" + Color(last.Color) + (middle is null ? string.Empty : ",middle color=" + Color(middle)) + ",shading angle=" + Number(90 - gradient.Angle);
        }
        else if (shape.Fill is { } fill && IsColor(fill))
        {
            options = "fill=" + Color(fill);
        }

        foreach (var (path, filled, _) in contours)
        {
            if (filled && picture is { Length: > 0 })
            {
                tex.Append("\\begin{scope}\n\\clip ").Append(path).Append(";\n").Append(PictureNode(picture, x, y)).Append("\\end{scope}\n");
            }
            else if (filled && options is not null)
            {
                tex.Append(options.Contains("color=", StringComparison.Ordinal) ? "\\shade[" : "\\path[").Append(options).Append("] ").Append(path).Append(";\n");
            }
        }
    }

    private void Text(StringBuilder tex, Shape shape, double x, double y)
    {
        if (!shape.Blocks.Any(b => b.PlainText.Trim().Length > 0 || b is Paragraph paragraph && paragraph.Inlines.Any(i => i is Image or Equation or PreservedInline { Shape: not null })))
        {
            return;
        }

        if (shape.Warp != TextWarp.None)
        {
            Warn("texto curvado: en LaTeX va recto");
        }

        // El texto va en el rectángulo de su geometría, como en las páginas: dentro del cuerpo de una flecha, por ejemplo.
        var inscribed = shape.TextBox ?? (shape.Geometry == ShapeGeometry.Ellipse && shape.Paths.IsEmpty ? new InnerBox(0.1464, 0.1464, 0.8536, 0.8536) : new InnerBox(0, 0, 1, 1));
        var (left, top) = (x + shape.PaddingLeft.Points + (inscribed.Left * shape.Width.Points), y + shape.PaddingTop.Points + (inscribed.Top * shape.Height.Points));
        var (right, bottom) = (x + (inscribed.Right * shape.Width.Points) - shape.PaddingRight.Points, y + (inscribed.Bottom * shape.Height.Points) - shape.PaddingBottom.Points);
        var width = Math.Max(10, right - left);

        // Es un texto aparte: no hereda el tamaño del párrafo donde está la forma.
        var (surrounding, story) = (_surrounding, _inStory);
        (_surrounding, _inStory) = (null, false);
        var inner = new StringBuilder();
        WriteBlocks(inner, shape.Blocks, inTable: true, width);
        (_surrounding, _inStory) = (surrounding, story);
        var (anchor, at) = shape.TextAnchor switch
        {
            ShapeTextAnchor.Center => ("west", (top + bottom) / 2),
            ShapeTextAnchor.Bottom => ("south west", bottom),
            _ => ("north west", top),
        };
        tex.Append("\\node[anchor=").Append(anchor).Append(",inner sep=0pt] at (").Append(Number(left)).Append(',').Append(Number(at)).Append(") {\\begin{minipage}{").Append(Number(width)).Append("bp}\\normalfont\\normalsize")
            .Append(shape.Blocks.OfType<Paragraph>().All(p => AlignmentOf(p) != ParagraphAlignment.Justify) ? "\\raggedright" : string.Empty) // Una minipage justifica aunque el documento no lo haga.
            .Append(shape.TextColor is { } color && IsColor(color) ? "\\color[HTML]{" + color.ToUpperInvariant() + "}" : string.Empty)
            .Append('\n').Append(inner.ToString().Trim().Replace("\n\n", "\\par\n", StringComparison.Ordinal)).Append("\n\\end{minipage}};\n");
    }

    /// <summary>Los trazados de una forma como caminos de TikZ.</summary>
    private static List<(string Path, bool Filled, bool Stroked)> Contours(Shape shape, double x, double y)
    {
        var (width, height) = (shape.Width.Points, shape.Height.Points);
        string At(double fx, double fy) =>
            "(" + Number(x + ((shape.FlipHorizontal ? 1 - fx : fx) * width)) + "," + Number(y + ((shape.FlipVertical ? 1 - fy : fy) * height)) + ")";
        if (shape.Paths.IsEmpty)
        {
            switch (shape.Geometry)
            {
                case ShapeGeometry.Line:
                    return [(At(0, 0) + " -- " + At(1, 1), false, true)];
                case ShapeGeometry.Rectangle:
                    return [(At(0, 0) + " rectangle " + At(1, 1), true, true)];
                case ShapeGeometry.RoundedRectangle:
                    return [("[rounded corners=" + Number(Math.Min(width, height) / 6) + "bp] " + At(0, 0) + " rectangle " + At(1, 1), true, true)];
                case ShapeGeometry.Ellipse:
                    return [(At(0.5, 0.5) + " ellipse [x radius=" + Number(width / 2) + "bp,y radius=" + Number(height / 2) + "bp]", true, true)];
            }

            if (ShapeOutlines.Corners(shape.Geometry, width, height) is { IsEmpty: false } corners)
            {
                return [(string.Join(" -- ", corners.Select(c => At(c.X, c.Y))) + " -- cycle", true, true)];
            }
        }

        return [.. shape.Outline().Select(path => (string.Join(' ', path.Steps.Select(s => s.Command switch
        {
            PathCommand.Move => At(s.X, s.Y),
            PathCommand.Curve => ".. controls " + At(s.X1, s.Y1) + " and " + At(s.X2, s.Y2) + " .. " + At(s.X, s.Y),
            PathCommand.Close => "-- cycle",
            _ => "-- " + At(s.X, s.Y),
        })), path.Filled, path.Stroked)).Where(p => p.Item1.Length > 0)];
    }

    // ---------------------------------------------------------------- Dibujos hechos con código de LaTeX

    /// <summary>El código del que sale una imagen: lo lleva ella, el dibujo del que es copia o, si viene de Word o PowerPoint, su PNG.</summary>
    private LatexDrawing? DrawingOf(string resourceId) => _document.Resources.Find(resourceId) is { } resource
        ? resource.Drawing ?? resource.Vector?.Drawing ?? (resource.ContentType == "image/png" ? LatexDrawing.Read(resource.Bytes.Span) : null) : null;

    /// <summary>El código de un dibujo, con otro tamaño si en el documento lo tiene.</summary>
    private string DrawingCode(LatexDrawing drawing, double width, double height)
    {
        foreach (var order in drawing.Preamble)
        {
            if (PackageOrder().Match(order) is { Success: true } package)
            {
                Use(package.Groups["name"].Value);
                foreach (var option in package.Groups["options"].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    Use(package.Groups["name"].Value, option);
                }
            }
            else
            {
                Define(order);
            }
        }

        if (Source is null && drawing.Preamble.Any(o => o.EndsWith("{tikz}", StringComparison.Ordinal) || o.EndsWith("{pgfplots}", StringComparison.Ordinal)))
        {
            Define("\\usetikzlibrary{babel}"); // Con babel en español, «<» y «>» cambian dentro de un dibujo.
        }

        // Dentro de una diapositiva, beamer ya ha leído «&» y «#» cuando llegan al dibujo.
        _fragileSlide |= drawing.Code.AsSpan().ContainsAny('&', '#');

        // Un cambio de menos del 1 % es el redondeo de las unidades de Office.
        if (Math.Abs(width - drawing.Width) <= Math.Max(1, drawing.Width * 0.01) && Math.Abs(height - drawing.Height) <= Math.Max(1, drawing.Height * 0.01))
        {
            return drawing.Code;
        }

        Use("graphicx");
        var code = Resized().Match(drawing.Code) is { Success: true } resized ? resized.Groups["inside"].Value : drawing.Code;
        if (code.StartsWith("\\[", StringComparison.Ordinal) || (code.StartsWith("\\begin{", StringComparison.Ordinal) && !LatexCommands.DrawingEnvironments.Contains(code["\\begin{".Length..Math.Max(code.IndexOf('}'), 7)])))
        {
            // Lo que va en su propio renglón necesita una caja con el ancho que tenía.
            code = "\\begin{minipage}{" + Number(drawing.Width) + "bp}" + code + "\\end{minipage}";
        }

        if (code.Contains('&'))
        {
            Use("adjustbox"); // Como argumento, el «&» de una matriz de TikZ no compila.
            return "\\begin{adjustbox}{width=" + Number(width) + "bp,height=" + Number(height) + "bp}" + code + "\\end{adjustbox}";
        }

        return "\\resizebox{" + Number(width) + "bp}{" + Number(height) + "bp}{" + code + "}";
    }

    [GeneratedRegex(@"^\\usepackage(?:\[(?<options>[^\]]*)\])?\{(?<name>[^{}]+)\}$")]
    private static partial Regex PackageOrder();

    /// <summary>Un dibujo que ya tenía otro tamaño: se le cambia, en vez de ponerle uno encima.</summary>
    [GeneratedRegex(@"^\\resizebox\*?\{[^{}]*\}\{[^{}]*\}\s*\{(?<inside>.*)\}$|^\\begin\{adjustbox\}\{width=[^{}]*\}(?<inside>.*)\\end\{adjustbox\}$", RegexOptions.Singleline)]
    private static partial Regex Resized();
}
