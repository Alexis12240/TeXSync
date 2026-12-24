using System.Globalization;
using System.Xml.Linq;

namespace TeXSync.Formats.OpenXml;

/// <summary>
/// Compone el dibujo de un SmartArt guardado sin él, como los de Office 2007: los datos ya traen el árbol de elementos que se
/// ven (<c>type="pres"</c>), y la definición de su diseño, cómo se colocan y de qué tamaño son. Entiende las filas y columnas
/// (<c>lin</c>) y los ciclos (<c>cycle</c>); de otro diseño no compone nada.
/// </summary>
internal sealed class DiagramComposer
{
    /// <summary>
    /// Atributo de una forma cuyo texto toma el mayor tamaño con el que caben las de su mismo nombre: el tope, el margen por
    /// punto, el margen fijo y el nombre.
    /// </summary>
    public const string FitAttribute = "texsyncFit";

    private const double PointsPerMillimeter = 72 / 25.4;
    private const double EmuPerPoint = 12_700;

    /// <summary>Lo que ocupa la flecha entre dos nodos de un ciclo, del hueco que los separa (medido en PowerPoint 16).</summary>
    private const double ConnectorShare = 0.53;

    private static readonly XNamespace Dgm = DiagramDrawing.Uri;
    private static readonly XNamespace Dsp = "http://schemas.microsoft.com/office/drawing/2008/diagram";
    private static readonly XNamespace A = OfficeNames.Drawing;

    private readonly Dictionary<string, XElement> _points;
    private readonly ILookup<string, string> _children;
    private readonly Dictionary<string, XElement> _layouts;
    private readonly XElement _colors;
    private readonly XElement _styles;
    private readonly DrawingReader _reader;

    /// <summary>Medidas en puntos que las reglas dan a cada elemento (<c>w</c>, <c>h</c>, <c>userH</c>...).</summary>
    private readonly Dictionary<(string Item, string Kind), double> _values = [];

    /// <summary>Tamaño de letra más grande de los elementos de cada nombre.</summary>
    private readonly Dictionary<string, double> _fonts = new(StringComparer.Ordinal);

    private readonly List<XElement> _shapes = [];

    /// <summary>Lo que encogen los huecos de las filas, todos igual; <c>null</c> mientras se averigua.</summary>
    private double? _gaps;

    /// <summary>Lo que encogen todos los altos.</summary>
    private double _heights = 1;

    /// <summary>Un elemento que se ve: su punto en los datos, su definición y lo que contiene.</summary>
    private sealed record Item(string Id, string Name, XElement Settings, XElement Layout, List<Item> Children);

    private DiagramComposer(XElement data, XElement layout, XElement colors, XElement styles, IReadOnlyDictionary<string, string> theme)
    {
        _points = data.Element(Dgm + "ptLst")!.Elements(Dgm + "pt").ToDictionary(p => (string)p.Attribute("modelId")!, StringComparer.Ordinal);
        _children = (data.Element(Dgm + "cxnLst")?.Elements(Dgm + "cxn") ?? []).Where(c => (string?)c.Attribute("type") is "presParOf" or "parOf" or null)
            .OrderBy(c => Measures.Integer((string?)c.Attribute("srcOrd")) ?? 0)
            .ToLookup(c => (string?)c.Attribute("srcId") ?? string.Empty, c => (string?)c.Attribute("destId") ?? string.Empty, StringComparer.Ordinal);
        _layouts = layout.Descendants(Dgm + "layoutNode").GroupBy(n => (string?)n.Attribute("name") ?? string.Empty).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        (_colors, _styles) = (colors, styles);
        _reader = new DrawingReader(theme, (_, _) => null, (_, shape) => shape);
    }

    /// <summary>El dibujo del SmartArt en un marco de ese tamaño, en puntos; <c>null</c> si su diseño no es de los que se entienden.</summary>
    public static XElement? Compose(XElement data, XElement layout, XElement colors, XElement styles, IReadOnlyDictionary<string, string> theme, double width, double height)
    {
        if (data.Element(Dgm + "ptLst") is null)
        {
            return null;
        }

        var composer = new DiagramComposer(data, layout, colors, styles, theme);
        return composer.Root() is { } root && composer.Place(root, width, height)
            ? new XElement(Dsp + "drawing", new XElement(Dsp + "spTree", composer._shapes))
            : null;
    }

    private Item? Root()
    {
        var inside = _children.SelectMany(g => g).ToHashSet(StringComparer.Ordinal);
        var id = _points.FirstOrDefault(p => (string?)p.Value.Attribute("type") == "pres" && !inside.Contains(p.Key)).Key;
        return id is null ? null : Read(id, 0);
    }

    private Item? Read(string id, int depth) =>
        depth <= 40 && _points.TryGetValue(id, out var point) && point.Element(Dgm + "prSet") is { } settings
        && (string?)settings.Attribute("presName") is { } name && _layouts.TryGetValue(name, out var layout)
            ? new Item(id, name, settings, layout, [.. _children[id].Select(c => Read(c, depth + 1)).OfType<Item>()])
            : null;

    private bool Place(Item root, double width, double height)
    {
        // Primero con los huecos del diseño, para saber cuánto encogen; luego, con ese hueco en todas las filas.
        var gaps = 1d;
        _values[(root.Id, "w")] = width;
        _values[(root.Id, "h")] = height;
        if (!Measure(root, 1, ref gaps))
        {
            return false;
        }

        _values.Clear();
        _values[(root.Id, "w")] = width;
        _values[(root.Id, "h")] = height;
        _gaps = gaps;
        Measure(root, 1, ref gaps);

        var natural = Height(root);
        _heights = natural > height ? height / natural : 1;
        Draw(root, 0, 0, width, height);
        return _shapes.Count > 0;
    }

    // Lo que dice la definición.

    /// <summary>Los elementos con ese nombre de la definición, dentro de la rama que se cumple de cada <c>choose</c>.</summary>
    private List<XElement> Chosen(Item item, string name)
    {
        var found = new List<XElement>();
        Visit(item.Layout);
        return found;

        void Visit(XElement parent)
        {
            foreach (var element in parent.Elements())
            {
                if (element.Name == Dgm + name)
                {
                    found.Add(element);
                }
                else if (element.Name == Dgm + "choose" && (element.Elements(Dgm + "if").FirstOrDefault(i => Holds(item, i)) ?? element.Element(Dgm + "else")) is { } branch)
                {
                    Visit(branch);
                }
            }
        }
    }

    private bool Holds(Item item, XElement condition)
    {
        var expected = (string?)condition.Attribute("val") ?? string.Empty;
        var compare = (string?)condition.Attribute("op");
        if ((string?)condition.Attribute("func") == "var")
        {
            var name = (string?)condition.Attribute("arg") ?? string.Empty;
            var value = (string?)item.Settings.Element(Dgm + "presLayoutVars")?.Element(Dgm + name)?.Attribute("val") ?? "norm";
            return compare == "neq" != (value == expected);
        }

        if ((string?)condition.Attribute("func") != "cnt" || !double.TryParse(expected, NumberStyles.Float, CultureInfo.InvariantCulture, out var limit))
        {
            return false;
        }

        // Cuántos elementos hay siguiendo los ejes: «par ch», él y sus hermanos.
        List<string> found = [(string?)item.Settings.Attribute("presAssocID") ?? string.Empty];
        var axes = ((string?)condition.Attribute("axis") ?? "none").Split(' ');
        var types = ((string?)condition.Attribute("ptType") ?? "all").Split(' ');
        for (var i = 0; i < axes.Length; i++)
        {
            var type = i < types.Length ? types[i] : "all";
            var from = found;
            IEnumerable<string> next = axes[i] switch
            {
                "ch" => from.SelectMany(f => _children[f]),
                "par" => _children.Where(g => g.Any(from.Contains)).Select(g => g.Key),
                "self" => from,
                _ => [],
            };
            found = [.. next.Where(p => _points.TryGetValue(p, out var point) && ((string?)point.Attribute("type") ?? "node") is var kind && kind != "pres" && (type == "all" || type == kind))];
        }

        return compare switch
        {
            "gt" => found.Count > limit,
            "gte" => found.Count >= limit,
            "lt" => found.Count < limit,
            "lte" => found.Count <= limit,
            "neq" => found.Count != limit,
            _ => found.Count == limit,
        };
    }

    private string Kind(Item item) => (string?)Chosen(item, "alg").FirstOrDefault()?.Attribute("type") ?? string.Empty;

    private string? Parameter(Item item, string type) =>
        (string?)Chosen(item, "alg").FirstOrDefault()?.Elements(Dgm + "param").FirstOrDefault(p => (string?)p.Attribute("type") == type)?.Attribute("val");

    private bool IsRow(Item item) => Kind(item) == "lin" && Parameter(item, "linDir") is null or "fromL" or "fromR";

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    private static double? Number(XElement element, string attribute) => Number((string?)element.Attribute(attribute));

    /// <summary>Lo que se ha cambiado a mano el tamaño de un elemento.</summary>
    private static double Custom(Item item, string name) => Number(item.Settings, name) is { } scale and > 0 ? scale / 100_000 : 1;

    // Tamaños.

    private double Value(Item item, string kind) => _values.GetValueOrDefault((item.Id, kind));

    /// <summary>Da su tamaño a lo que contiene un elemento, de fuera adentro; falso si algo no se entiende.</summary>
    /// <param name="shrunk">Lo que han encogido ya las filas de fuera.</param>
    /// <param name="least">Lo que más encoge un hueco.</param>
    private bool Measure(Item item, double shrunk, ref double least)
    {
        foreach (var constraint in Chosen(item, "constrLst").SelectMany(c => c.Elements(Dgm + "constr")))
        {
            Constrain(item, constraint);
        }

        switch (Kind(item))
        {
            case "tx" or "sp" or "conn":
                return true;
            case "cycle":
                return item.Children.TrueForAll(c => Kind(c) is "tx" or "conn");
            case "lin":
                break;
            default:
                return false;
        }

        if (IsRow(item))
        {
            var gaps = item.Children.Where(c => Kind(c) == "sp").ToList();
            var rest = item.Children.Except(gaps).ToList();
            gaps.ForEach(g => _values[(g.Id, "w")] = Value(g, "w") * (_gaps ?? 1));
            var (width, spaces, needed) = (Value(item, "w"), gaps.Sum(g => Value(g, "w")), rest.Sum(c => Value(c, "w")));
            if (needed > 0 && needed + spaces > width)
            {
                var share = _gaps is null ? width / (needed + spaces) : Math.Max(width - spaces, 0) / needed;
                rest.ForEach(c => _values[(c.Id, "w")] = Value(c, "w") * share);
                shrunk *= share;
            }

            if (gaps.Count > 0)
            {
                least = Math.Min(least, shrunk);
            }
        }

        foreach (var child in item.Children)
        {
            if (!Measure(child, shrunk, ref least))
            {
                return false;
            }
        }

        return true;
    }

    private void Constrain(Item item, XElement constraint)
    {
        var type = (string?)constraint.Attribute("type") ?? string.Empty;
        var value = Number(constraint, "val") * (type == "primFontSz" ? 1 : PointsPerMillimeter);
        if ((string?)constraint.Attribute("refType") is { } reference)
        {
            // Las de letra son «no mayor que»: los de dentro ya salen más pequeños por su caja.
            var from = type == "primFontSz" ? null : Targets(item, constraint, "refFor", "refForName", "refPtType").FirstOrDefault();
            value = from is not null && _values.TryGetValue((from.Id, reference), out var known) ? known * (Number(constraint, "fact") ?? 1) : null;
        }

        if (value is not { } result)
        {
            return;
        }

        foreach (var target in Targets(item, constraint, "for", "forName", "ptType"))
        {
            if (type == "primFontSz")
            {
                _fonts[target.Name] = result;
            }
            else if (constraint.Attribute("for") is not null || !_values.ContainsKey((target.Id, type)))
            {
                // Lo que un elemento dice de sí mismo solo vale si no lo ha dicho quien lo contiene.
                _values[(target.Id, type)] = result;
            }
        }
    }

    /// <summary>A qué elementos se refiere una regla: a él, a los que contiene o a todos los de dentro, de un nombre o de una clase.</summary>
    private IEnumerable<Item> Targets(Item item, XElement constraint, string scope, string name, string type)
    {
        var (named, kind) = ((string?)constraint.Attribute(name), (string?)constraint.Attribute(type));
        var items = (string?)constraint.Attribute(scope) switch { "ch" => item.Children, "des" => Inside(item), _ => [item] };
        return items.Where(i => (named is null or "" || i.Name == named) && (kind is null or "all" || TypeOf(i) == kind));

        static IEnumerable<Item> Inside(Item item) => item.Children.SelectMany(c => Inside(c).Prepend(c));
        string TypeOf(Item i) => (string?)Shown(i)?.Attribute("type") ?? "node";
    }

    /// <summary>El elemento de los datos que muestra uno de los que se ven.</summary>
    private XElement? Shown(Item item) => _points.GetValueOrDefault((string?)item.Settings.Attribute("presAssocID") ?? string.Empty);

    /// <summary>Alto de un elemento con todo lo que contiene, antes de encoger el dibujo.</summary>
    private double Height(Item item) => Kind(item) switch
    {
        "lin" when IsRow(item) => item.Children.Select(Height).DefaultIfEmpty(0).Max(),
        "lin" => item.Children.Sum(Height),
        "cycle" => 0,
        _ => Value(item, "h") * Custom(item, "custScaleY"),
    };

    // Dibujo.

    private void Draw(Item item, double x, double y, double width, double height)
    {
        switch (Kind(item))
        {
            case "tx":
                Add(item, x, y, width, height, 0);
                break;
            case "cycle":
                Cycle(item, x, y, width, height);
                break;
            case "lin" when IsRow(item):
                var left = x + ((width - item.Children.Sum(c => Value(c, "w") * Custom(c, "custScaleX"))) / 2);
                foreach (var child in Parameter(item, "linDir") == "fromR" ? Enumerable.Reverse(item.Children) : item.Children)
                {
                    var wide = Value(child, "w") * Custom(child, "custScaleX");
                    Draw(child, left, y, wide, Height(child) * _heights);
                    left += wide;
                }

                break;
            case "lin":
                foreach (var child in Parameter(item, "linDir") == "fromB" ? Enumerable.Reverse(item.Children) : item.Children)
                {
                    var (wide, tall) = (Math.Min(Value(child, "w") * Custom(child, "custScaleX"), width), Height(child) * _heights);
                    Draw(child, x + ((width - wide) / 2), y, wide, tall);
                    y += tall;
                }

                break;
        }
    }

    /// <summary>Los nodos en círculo, tan grandes como quepan, y una flecha en el hueco entre cada dos.</summary>
    private void Cycle(Item item, double x, double y, double width, double height)
    {
        var nodes = item.Children.Where(c => Kind(c) == "tx").ToList();
        var links = item.Children.Where(c => Kind(c) == "conn").ToList();
        if (nodes.Count == 0)
        {
            return;
        }

        // Con nodos de lado 1: el hueco entre dos y, de él, el radio.
        var (start, span) = (Number(Parameter(item, "stAng")) ?? 0, Number(Parameter(item, "spanAng")) ?? 360);
        var side = Value(nodes[0], "w");
        var gap = side > 0 && _values.TryGetValue((item.Id, "sibSp"), out var space) ? space / side : 0.5;
        var radius = nodes.Count == 1 ? 0 : (1 + gap) / (2 * Math.Sin(Math.PI / nodes.Count));
        var steps = Math.Abs(span) >= 360 ? nodes.Count : Math.Max(nodes.Count - 1, 1);
        (double X, double Y)[] centers = [.. nodes.Select((_, i) => (start + (i * span / steps)) * Math.PI / 180).Select(a => (radius * Math.Sin(a), -radius * Math.Cos(a)))];
        var (minX, maxX, minY, maxY) = (centers.Min(c => c.X), centers.Max(c => c.X), centers.Min(c => c.Y), centers.Max(c => c.Y));
        var scale = Math.Min(width / (maxX - minX + 1), height / (maxY - minY + 1));
        var (ox, oy) = (x + (width / 2) - ((minX + maxX) / 2 * scale), y + (height / 2) - ((minY + maxY) / 2 * scale));
        for (var i = 0; i < nodes.Count; i++)
        {
            var (cx, cy) = (ox + (centers[i].X * scale), oy + (centers[i].Y * scale));
            var (w, h) = (scale * Custom(nodes[i], "custScaleX"), scale * Custom(nodes[i], "custScaleY"));
            Add(nodes[i], cx - (w / 2), cy - (h / 2), w, h, 0);
            if (i < links.Count && nodes.Count > 1)
            {
                var next = centers[(i + 1) % nodes.Count];
                var (mx, my) = ((cx + ox + (next.X * scale)) / 2, (cy + oy + (next.Y * scale)) / 2);
                var length = gap * scale * ConnectorShare;
                var thick = side > 0 && Value(links[i], "w") > 0 ? Value(links[i], "w") * 1.35 / side * scale : scale * 0.3375;
                Add(links[i], mx - (length / 2), my - (thick / 2), length, thick, Math.Atan2(next.Y - centers[i].Y, next.X - centers[i].X) * 180 / Math.PI);
            }
        }
    }

    private void Add(Item item, double x, double y, double width, double height, double angle)
    {
        if (Chosen(item, "shape").FirstOrDefault() is not { } shape || (string?)shape.Attribute("type") is not { Length: > 0 } type)
        {
            return;
        }

        // Una flecha entre dos nodos tiene la caña de seis décimas de su ancho.
        var guides = (shape.Element(Dgm + "adjLst")?.Elements(Dgm + "adj") ?? []).Select(a => ((string?)a.Attribute("idx") ?? "1", Number(a, "val") ?? 0)).ToList();
        var (geometry, names) = type == "conn" ? ("rightArrow", [("adj1", 0.6), ("adj2", 0.5)])
            : (type, guides.Count == 1 ? [("adj", guides[0].Item2)] : guides.ConvertAll(g => ("adj" + g.Item1, g.Item2)));

        var label = (string?)item.Settings.Attribute("presStyleLbl");
        var style = Labelled(_styles)?.Element(Dgm + "style");
        var colors = Labelled(_colors);
        var (index, count) = ((int)(Measures.Integer((string?)item.Settings.Attribute("presStyleIdx")) ?? 0), (int)(Measures.Integer((string?)item.Settings.Attribute("presStyleCnt")) ?? 1));
        var line = (Measures.Integer((string?)style?.Element(A + "lnRef")?.Attribute("idx")) ?? 0) == 0 ? null : Color(colors?.Element(Dgm + "linClrLst"), index, count);
        var element = new XElement(Dsp + "sp", new XAttribute("modelId", item.Id),
            new XElement(Dsp + "spPr",
                new XElement(A + "xfrm", angle == 0 ? null : new XAttribute("rot", (long)Math.Round(((angle % 360) + 360) % 360 * 60_000)),
                    new XElement(A + "off", new XAttribute("x", Emu(x)), new XAttribute("y", Emu(y))),
                    new XElement(A + "ext", new XAttribute("cx", Emu(width)), new XAttribute("cy", Emu(height)))),
                new XElement(A + "prstGeom", new XAttribute("prst", geometry), new XElement(A + "avLst",
                    names.Select(g => new XElement(A + "gd", new XAttribute("name", g.Item1), new XAttribute("fmla", $"val {Whole(g.Item2 * 100_000)}"))))),
                Solid(Color(colors?.Element(Dgm + "fillClrLst"), index, count)),
                new XElement(A + "ln", Solid(line))),
            style is null ? null : new XElement(Dsp + "style", style.Elements()));
        if (Kind(item) == "tx")
        {
            // Las esquinas redondeadas le quitan sitio al texto: lo que se mete la curva a 45 grados.
            var inset = geometry == "roundRect" ? names.Select(g => g.Item2).FirstOrDefault(0.16667) * Math.Min(width, height) * (1 - Math.Sqrt(0.5)) : 0;
            element.Add(Text(item));
            element.SetAttributeValue(FitAttribute, string.Create(CultureInfo.InvariantCulture, $"{Largest(item)} {Margin(item)} {inset} {item.Name}"));
        }

        _shapes.Add(element);

        XElement? Labelled(XElement definition) => definition.Elements(Dgm + "styleLbl").FirstOrDefault(s => (string?)s.Attribute("name") == label);
        static string Whole(double value) => ((long)Math.Round(value)).ToString(CultureInfo.InvariantCulture);
        static string Emu(double points) => Whole(points * EmuPerPoint);
        static XElement Solid(string? color) => color is null ? new XElement(A + "noFill") : new XElement(A + "solidFill", new XElement(A + "srgbClr", new XAttribute("val", color)));
    }

    /// <summary>El color que le toca de una lista: por turno o, si la recorre (<c>span</c>, lo normal), entre los que la forman.</summary>
    private string? Color(XElement? list, int index, int count)
    {
        string[] colors = [.. (list?.Elements() ?? []).Select(_reader.Color).OfType<string>()];
        if (colors.Length < 2 || count < 2)
        {
            return colors.FirstOrDefault();
        }

        if ((string?)list!.Attribute("meth") == "repeat")
        {
            return colors[index % colors.Length];
        }

        var position = Math.Clamp(index / (double)(count - 1), 0, 1) * (colors.Length - 1);
        var from = Math.Min((int)position, colors.Length - 2);
        return DrawingReader.Between(colors[from], colors[from + 1], position - from);
    }

    /// <summary>El tamaño de letra del que se parte: el de su regla o el que le ponen de fuera.</summary>
    private double Largest(Item item) => Chosen(item, "ruleLst").SelectMany(r => r.Elements(Dgm + "rule")).Where(r => (string?)r.Attribute("type") == "primFontSz")
        .Select(r => Number(r, "val")).FirstOrDefault(v => v > 5) ?? _fonts.GetValueOrDefault(item.Name, 65);

    /// <summary>Margen del texto por cada punto de su tamaño: el del diseño o el que pone Office.</summary>
    private double Margin(Item item) => Chosen(item, "constrLst").SelectMany(c => c.Elements(Dgm + "constr"))
        .Where(c => (string?)c.Attribute("type") == "lMarg" && (string?)c.Attribute("refType") == "primFontSz").Select(c => Number(c, "fact")).FirstOrDefault() ?? 0.3;

    /// <summary>Los párrafos del elemento que muestra, centrados y con el interlineado y el espacio que les pone Office.</summary>
    private XElement Text(Item item)
    {
        var body = new XElement(Dsp + "txBody", new XElement(A + "bodyPr", new XAttribute("anchor", "ctr")));
        foreach (var paragraph in Shown(item)?.Element(Dgm + "t")?.Elements(A + "p") ?? [])
        {
            var copy = new XElement(paragraph);
            if (copy.Element(A + "pPr") is null)
            {
                copy.AddFirst(new XElement(A + "pPr", new XAttribute("algn", "ctr"),
                    new XElement(A + "lnSpc", new XElement(A + "spcPct", new XAttribute("val", 90_000))),
                    new XElement(A + "spcAft", new XElement(A + "spcPct", new XAttribute("val", 35_000)))));
            }

            body.Add(copy);
        }

        return body;
    }
}
