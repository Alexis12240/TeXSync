using System.Collections.Immutable;
using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

// Presentaciones con diseño: cada objeto de PowerPoint va en un entorno «objeto», en su sitio de la diapositiva (ADR-0047).
internal sealed partial class LatexWriter
{
    /// <summary>Las diapositivas ya colocadas; <c>null</c> si la presentación se escribe como texto seguido.</summary>
    private readonly PlacedSlides? _placed;

    /// <summary>Un objeto escrito: sus opciones, su caja y lo que lleva dentro.</summary>
    private sealed record Piece(string Role, string Options, string Box, string Body);

    /// <summary>Los objetos de una diapositiva, el fondo que comparte con otras y lo que rodea a los dos.</summary>
    private sealed record SlidePieces(string? Backdrop, List<Piece> Pieces, string? Notes, bool Hidden, bool Fragile);

    private readonly List<(SlideSheet Sheet, string Name, List<Piece> Pieces)> _backdrops = [];

    /// <summary>El texto de las diapositivas y, en las definiciones, los fondos y los aspectos que se repiten.</summary>
    private string PlacedBody(PlacedSlides placed)
    {
        UseTikz();
        Define(SlideObjects.Macros);
        var slides = placed.Slides.ConvertAll(Pieces);
        var names = StyleNames(_backdrops.SelectMany(b => b.Pieces).Concat(slides.SelectMany(s => s.Pieces)));
        foreach (var (options, name) in names)
        {
            _definitions.Add("\\estiloobjeto{" + name + "}{" + options + "}");
        }

        foreach (var (_, name, pieces) in _backdrops)
        {
            _definitions.Add("\\nuevofondo{" + name + "}{%\n" + string.Concat(pieces.Select(p => Written(p, names))) + "}");
        }

        return string.Concat(slides.Select(s => Written(s, names) + "\n"));
    }

    /// <summary>El <c>.tex</c> abierto en el que se cambian algunas diapositivas: sus imágenes, sus fondos y sus letras ya están en él.</summary>
    public LatexSource? Placing { get; init; }

    /// <summary>Una diapositiva para un <c>.tex</c> ya abierto, con los aspectos que ese archivo ya tiene con nombre.</summary>
    public string PlacedSlide(int index) => Written(Pieces(_placed!.Slides[index]), Placing!.ObjectStyles);

    /// <summary>Lo que hay que añadir al preámbulo de ese <c>.tex</c> para las diapositivas escritas.</summary>
    public string PlacedNeeds(string preamble)
    {
        var tex = new StringBuilder();
        foreach (var package in MissingPackages(preamble + "\\usepackage{xcolor}")) // Lo carga la clase.
        {
            tex.Append(package).Append('\n');
        }

        foreach (var (font, command) in _fontCommands.Where(f => f.Value.StartsWith("\\fuente", StringComparison.Ordinal) && !preamble.Contains("{" + f.Value + "}", StringComparison.Ordinal)))
        {
            tex.Append("\\newcommand{").Append(command).Append("}{}\\ifPDFTeX\\else\\IfFontExistsTF{").Append(font).Append("}{\\renewfontfamily{").Append(command).Append("}{").Append(font).Append("}}{}\\fi\n");
        }

        foreach (var (_, name, pieces) in _backdrops.Where(b => !preamble.Contains("\\nuevofondo{" + b.Name + "}", StringComparison.Ordinal)))
        {
            tex.Append("\\nuevofondo{").Append(name).Append("}{%\n").AppendJoin(string.Empty, pieces.Select(p => Written(p, Placing!.ObjectStyles))).Append("}\n");
        }

        return tex.ToString();
    }

    private static string Written(SlidePieces slide, Dictionary<string, string> names)
    {
        var tex = new StringBuilder("\\begin{frame}").Append(slide.Hidden ? SlideObjects.HiddenFrame : string.Empty).Append(slide.Fragile ? "[fragile]" : string.Empty).Append('\n');
        tex.Append(slide.Backdrop is { } backdrop ? "\\fondo{" + backdrop + "}\n" : string.Empty);
        tex.AppendJoin(string.Empty, slide.Pieces.Select(p => Written(p, names)));
        return tex.Append(slide.Notes).Append("\\end{frame}\n").ToString();
    }

    private static string Written(Piece piece, Dictionary<string, string> names) =>
        "\\begin{objeto}[" + names.GetValueOrDefault(piece.Options, piece.Options) + "]" + piece.Box + "\n" + (piece.Body.Length > 0 ? piece.Body + "\n" : string.Empty) + "\\end{objeto}\n";

    /// <summary>Un nombre para cada aspecto que se repite: <c>titulo</c>, <c>cuerpo</c>, <c>cuerpo2</c>…</summary>
    private static Dictionary<string, string> StyleNames(IEnumerable<Piece> pieces)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var used = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var group in pieces.GroupBy(p => p.Options, StringComparer.Ordinal).Where(g => g.Count() > 1 && g.Key.Contains(',')).OrderByDescending(g => g.Count()))
        {
            var role = group.First().Role;
            var number = used[role] = used.GetValueOrDefault(role) + 1;
            names[group.Key] = role + (number > 1 ? number.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty);
        }

        return names;
    }

    private SlidePieces Pieces(PlacedSlide slide)
    {
        _fragileSlide = false;
        string? backdrop = null;
        if (slide.Sheet is { } sheet && (sheet.Background is not null || !sheet.Objects.IsEmpty))
        {
            var known = _backdrops.Find(b => ReferenceEquals(b.Sheet, sheet) || (b.Sheet.Background == sheet.Background && b.Sheet.Objects.SequenceEqual(sheet.Objects)));
            if (known.Name is null)
            {
                var pieces = slide.Backdrop.SelectMany(Pieces).ToList();
                known = _backdrops.Find(b => b.Pieces.SequenceEqual(pieces)); // Otra maqueta con el mismo fondo.
                known = known.Name is null ? (sheet, BackdropName(sheet), pieces) : known;
                _backdrops.Add(known.Sheet == sheet ? known : (sheet, known.Name, known.Pieces));
                if (_backdrops.Count(b => b.Name == known.Name) > 1)
                {
                    _backdrops.RemoveAt(_backdrops.Count - 1);
                }
            }

            backdrop = known.Pieces.Count > 0 ? known.Name : null;
        }

        var objects = slide.Objects.SelectMany(Pieces).ToList();
        var notes = slide.Notes is { } text ? "\\note{" + string.Join("\\par\n", text.Split('\n').Select(l => PlainText(l, heading: false).Trim())) + "}\n" : null;
        return new SlidePieces(backdrop, objects, notes, slide.Sheet?.Hidden == true, _fragileSlide);
    }

    /// <summary>El nombre que ya tiene en el <c>.tex</c> abierto, o el siguiente libre.</summary>
    private string BackdropName(SlideSheet sheet)
    {
        var number = _backdrops.Count;
        string name;
        if (Placing is { } source && sheet.Layout is { } own && source.Text.Contains("\\nuevofondo{" + own + "}", StringComparison.Ordinal))
        {
            return own;
        }

        do
        {
            name = "fondo" + (++number).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        while (Placing?.Text.Contains("\\nuevofondo{" + name + "}", StringComparison.Ordinal) == true);
        return name;
    }

    /// <summary>Un objeto colocado, en uno o varios entornos: los contornos con relleno y línea distintos van aparte.</summary>
    private IEnumerable<Piece> Pieces(PlacedObject placed)
    {
        var shape = placed.Shape;
        var (width, height) = (shape.Width.Points, shape.Height.Points);
        var box = "{" + Number(shape.X.Points) + "}{" + Number(shape.Y.Points) + "}{" + Number(width) + "}{" + Number(height) + "}";
        var role = SlideObjects.NameOf(shape.Role);
        var turn = shape.Rotation != 0 ? new[] { "giro=" + Number(shape.Rotation) } : [];

        var body = Content(placed).Trim();
        var isPicture = shape.Picture is not null || shape.Chart is not null;
        var isTable = shape.Blocks is [Table, ..];
        var text = new List<string>();
        if (isPicture)
        {
            text.Add("papel=imagen");
        }
        else if (body.Length > 0)
        {
            text.AddRange(placed.Look.Options(this, isTable));
        }

        if (body.Length > 0 && !isPicture)
        {
            text.Add("margenes={" + string.Join(' ', Insets(shape).Select(Number)) + "}");
            text.Add(shape.TextAnchor switch { ShapeTextAnchor.Center => "vertical=centro", ShapeTextAnchor.Bottom => "vertical=abajo", _ => string.Empty });
        }

        if (shape.Role != SlideRole.None && !isPicture)
        {
            text.Insert(0, "papel=" + role);
        }

        var fill = isPicture ? [] : FillOptions(shape);
        var line = LineOptions(shape);
        var contours = Contours(shape, 0, 0);
        if (shape.Geometry == ShapeGeometry.Line && shape.Paths.IsEmpty)
        {
            fill = [];
        }

        if (shape.FillPicture is { Length: > 0 } resource && Picture(resource, shape.Width, shape.Height, shape.FillCrop, double.MaxValue) is { Length: > 0 } graphic)
        {
            yield return new Piece("imagen", Joined(["papel=imagen", .. Outline(contours[0].Path, shape), .. turn]), box, graphic);
        }

        var simple = contours.TrueForAll(c => (c.Filled || fill.Count == 0) && (c.Stroked || line.Count == 0));
        if ((fill.Count == 0 && line.Count == 0) || (simple && contours.Count == 1))
        {
            var outline = fill.Count + line.Count > 0 || (isPicture && contours.Count == 1) ? Outline(contours[0].Path, shape) : [];
            if (body.Length > 0 || fill.Count + line.Count > 0)
            {
                yield return new Piece(isPicture ? "imagen" : role, Joined([.. text, .. fill, .. line, .. outline, .. turn]), box, body);
            }

            yield break;
        }

        foreach (var (path, filled, stroked) in contours)
        {
            if ((filled && fill.Count > 0) || (stroked && line.Count > 0))
            {
                yield return new Piece("forma", Joined([.. filled ? fill : [], .. stroked ? line : [], "trazo={" + path + "}", .. turn]), box, string.Empty);
            }
        }

        if (body.Length > 0)
        {
            yield return new Piece(role, Joined([.. text, .. turn]), box, body);
        }

        static string Joined(IEnumerable<string> options) => string.Join(',', options.Where(o => o.Length > 0));
    }

    /// <summary>Los márgenes del texto, con los del hueco que le deja su forma: izquierdo, superior, derecho e inferior.</summary>
    private static double[] Insets(Shape shape)
    {
        var inner = shape.TextBox ?? (shape.Geometry == ShapeGeometry.Ellipse && shape.Paths.IsEmpty ? new InnerBox(0.1464, 0.1464, 0.8536, 0.8536) : new InnerBox(0, 0, 1, 1));
        return
        [
            shape.PaddingLeft.Points + (inner.Left * shape.Width.Points), shape.PaddingTop.Points + (inner.Top * shape.Height.Points),
            shape.PaddingRight.Points + ((1 - inner.Right) * shape.Width.Points), shape.PaddingBottom.Points + ((1 - inner.Bottom) * shape.Height.Points),
        ];
    }

    private static List<string> Outline(string path, Shape shape)
    {
        if (shape.Paths.IsEmpty)
        {
            switch (shape.Geometry)
            {
                case ShapeGeometry.Rectangle:
                    return [];
                case ShapeGeometry.RoundedRectangle:
                    return ["redondeo=" + Number(shape.Corner * Math.Min(shape.Width.Points, shape.Height.Points))];
                case ShapeGeometry.Ellipse:
                    return ["elipse"];
            }
        }

        return ["trazo={" + path + "}"];
    }

    private List<string> FillOptions(Shape shape)
    {
        var options = new List<string>();
        if (shape.Gradient is { Stops: [var first, .., var last] } gradient && IsColor(first.Color) && IsColor(last.Color))
        {
            options.Add("relleno=" + first.Color.ToUpperInvariant());
            options.Add("hasta=" + last.Color.ToUpperInvariant());
            options.Add(gradient.Radial ? "radial" : "angulo=" + Number(gradient.Angle));
        }
        else if (shape.Fill is { } fill && IsColor(fill))
        {
            options.Add("relleno=" + fill.ToUpperInvariant());
        }

        if (options.Count > 0 && shape.FillOpacity < 1)
        {
            options.Add("opacidad=" + Number(shape.FillOpacity));
        }

        if (shape.Pattern is not null && options.Count == 0)
        {
            Warn("relleno de trama: en LaTeX no se ve");
        }

        return options;
    }

    private static List<string> LineOptions(Shape shape)
    {
        if (shape.Line is not { } line || !IsColor(line))
        {
            return [];
        }

        var options = new List<string> { "borde=" + line.ToUpperInvariant(), "grosor=" + Number(Math.Max(shape.LineWidth, 0.25)) };
        options.Add(shape.Dash switch
        {
            LineDash.Solid => string.Empty,
            LineDash.Dot or LineDash.ShortDot => "linea=puntos",
            _ => "linea=rayas",
        });
        options.Add((shape.HeadArrow, shape.TailArrow) switch { (true, true) => "flecha=ambas", (true, false) => "flecha=inicio", (false, true) => "flecha=fin", _ => string.Empty });
        return options;
    }

    /// <summary>Lo que lleva dentro: una imagen, un gráfico dibujado o su texto con las órdenes de siempre.</summary>
    private string Content(PlacedObject placed)
    {
        var shape = placed.Shape;
        if (shape.Picture is { Length: > 0 } picture)
        {
            return Picture(picture, shape.Width, shape.Height, shape.Crop, double.MaxValue);
        }

        if (shape.Chart is { } chart)
        {
            if (_painter?.Draw(chart, shape.Width, shape.Height) is not { } png)
            {
                Warn("gráfico sin su imagen: se omite");
                return string.Empty;
            }

            Use("graphicx");
            return "\\includegraphics[width=" + Number(shape.Width.Points) + "bp,height=" + Number(shape.Height.Points) + "bp]{" + NextFigure("png", png) + "}";
        }

        if (shape.Effects is not null)
        {
            Warn("sombras y efectos de una forma: en LaTeX no se ven");
        }

        var insets = Insets(shape);
        var tex = new StringBuilder();
        (_inSlide, _openColumn, _surrounding, _objectFont) = (true, null, placed.Look.Size, placed.Look.Font);
        if (shape.Blocks is [Table table, ..])
        {
            _inSlideTable = true;
            WriteTable(tex, table, inTable: false, double.MaxValue);
            _inSlideTable = false;
        }
        else
        {
            WriteBlocks(tex, shape.Blocks, inTable: false, Math.Max(10, shape.Width.Points - insets[0] - insets[2]));
        }

        (_inSlide, _surrounding, _objectFont) = (false, null, null);
        return tex.ToString().Trim().Replace(SlideObjects.NumberMark, "\\insertframenumber{}", StringComparison.Ordinal);
    }

    /// <summary>La letra del objeto que se está escribiendo.</summary>
    private string? _objectFont;

    /// <summary>La orden de la letra de un objeto, si no es la de la presentación.</summary>
    internal string SlideFont(string? font) => font is null || font.Equals(MainFont, StringComparison.OrdinalIgnoreCase) ? string.Empty : FontCommand(font);
}
