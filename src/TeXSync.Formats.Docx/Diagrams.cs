using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Texto de los SmartArt. Word guarda el diagrama en sus datos (<c>dgm:dataModel</c>: un punto por elemento, con su
/// texto) y lo dibuja en otra parte (<c>dsp:drawing</c>): cada forma dice qué punto de presentación es y las conexiones
/// <c>presOf</c> de los datos dicen de qué elementos sale su texto, en su orden. Cambiar un texto es cambiarlo en los dos.
/// </summary>
internal static partial class Diagrams
{
    private static readonly XNamespace Dgm = "http://schemas.openxmlformats.org/drawingml/2006/diagram";
    private static readonly XNamespace Dsp = "http://schemas.microsoft.com/office/drawing/2008/diagram";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";

    /// <summary>Las formas del dibujo que se leen como formas del modelo: las que tienen tamaño, en su orden.</summary>
    public static IEnumerable<XElement> Shapes(XElement drawing) =>
        drawing.Descendants(Dsp + "sp").Where(sp => sp.Element(Dsp + "spPr")?.Element(A + "xfrm")?.Element(A + "ext") is { } ext && ext.Attribute("cx") is not null && ext.Attribute("cy") is not null);

    /// <summary>Los párrafos con texto de un cuerpo de texto (los que se leen).</summary>
    public static IEnumerable<XElement> Paragraphs(XElement? body) =>
        (body?.Elements(A + "p") ?? []).Where(p => string.Concat(p.Elements(A + "r").Select(r => r.Element(A + "t")?.Value)).Length > 0);

    /// <summary>
    /// De dónde sale cada párrafo con texto de cada forma de <see cref="Shapes"/>: el punto de los datos y el número de
    /// su párrafo con texto. <c>null</c> en una forma cuyo texto no cuadra con el de sus elementos.
    /// </summary>
    public static List<List<(XElement Point, int Paragraph)>?> Links(XElement drawing, XElement? data)
    {
        var points = data?.Element(Dgm + "ptLst")?.Elements(Dgm + "pt").Where(p => p.Attribute("modelId") is not null)
            .GroupBy(p => (string)p.Attribute("modelId")!).ToDictionary(g => g.Key, g => g.First()) ?? [];
        var sources = data?.Element(Dgm + "cxnLst")?.Elements(Dgm + "cxn").Where(c => (string?)c.Attribute("type") == "presOf")
            .GroupBy(c => (string?)c.Attribute("destId") ?? string.Empty)
            .ToDictionary(g => g.Key, g => g.OrderBy(c => int.TryParse((string?)c.Attribute("srcOrd"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0)
                .Select(c => points.GetValueOrDefault((string?)c.Attribute("srcId") ?? string.Empty)).ToList()) ?? [];
        var links = new List<List<(XElement, int)>?>();
        foreach (var sp in Shapes(drawing))
        {
            var count = Paragraphs(sp.Element(Dsp + "txBody")).Count();
            var from = sources.GetValueOrDefault((string?)sp.Attribute("modelId") ?? string.Empty) ?? [];
            var link = new List<(XElement, int)>();
            foreach (var point in from)
            {
                if (point is null)
                {
                    link = null;
                    break;
                }

                link.AddRange(Paragraphs(point.Element(Dgm + "t")).Select((_, k) => (point, k)));
            }

            links.Add(link is not null && link.Count == count ? link : null);
        }

        return links;
    }

    /// <summary>
    /// Los datos y el dibujo de un SmartArt con los textos cambiados: cada cambio dice la forma (de <see cref="Shapes"/>),
    /// su párrafo con texto y el texto nuevo. <c>null</c> si las partes no se entienden; los cambios que no cuadran se omiten.
    /// </summary>
    public static (byte[] Data, byte[] Drawing)? Rewrite(byte[] data, byte[] drawing, IReadOnlyList<(int Shape, int Paragraph, string Text)> changes)
    {
        if (Load(data) is not { } model || Load(drawing) is not { } picture)
        {
            return null;
        }

        var shapes = Shapes(picture.Root!).ToList();
        var links = Links(picture.Root!, model.Root);
        foreach (var (shape, paragraph, text) in changes)
        {
            if (shape < shapes.Count && links[shape] is { } link && paragraph < link.Count)
            {
                var (point, index) = link[paragraph];
                SetText(Paragraphs(point.Element(Dgm + "t")).ElementAt(index), text);
                SetText(Paragraphs(shapes[shape].Element(Dsp + "txBody")).ElementAt(paragraph), text);
            }
        }

        return (Bytes(model), Bytes(picture));
    }

    /// <summary>
    /// Los elementos de primer nivel de un SmartArt cuyo número se sabe cambiar: los hijos directos del documento, sin
    /// hijos propios y con un párrafo de texto cada uno. Cada uno con su conexión, sus puntos de transición y sus puntos
    /// de presentación (los de su forma y los de sus transiciones, como las flechas).
    /// </summary>
    private sealed record Item(XElement Point, XElement Link, XElement? ParTrans, XElement? SibTrans, List<XElement> Nodes, List<XElement> Arrows);

    private static List<Item>? ItemsOf(XElement data)
    {
        var points = data.Element(Dgm + "ptLst")?.Elements(Dgm + "pt").ToList() ?? [];
        var connections = data.Element(Dgm + "cxnLst")?.Elements(Dgm + "cxn").ToList() ?? [];
        var byId = points.Where(p => p.Attribute("modelId") is not null).GroupBy(p => (string)p.Attribute("modelId")!).ToDictionary(g => g.Key, g => g.First());
        if (points.Where(p => (string?)p.Attribute("type") == "doc").ToList() is not [var document])
        {
            return null;
        }

        static bool IsParent(XElement c) => (string?)c.Attribute("type") is null or "parOf";
        var links = connections.Where(IsParent).ToList();
        var top = links.Where(c => (string?)c.Attribute("srcId") == (string?)document.Attribute("modelId"))
            .OrderBy(c => Order(c, "srcOrd")).ToList();
        var nodes = points.Where(p => (string?)p.Attribute("type") is null or "node").ToList();
        if (top.Count == 0 || top.Count != links.Count || nodes.Count != top.Count)
        {
            return null;
        }

        var items = new List<Item>();
        foreach (var link in top)
        {
            if (byId.GetValueOrDefault((string?)link.Attribute("destId") ?? string.Empty) is not { } point || !nodes.Contains(point) || Paragraphs(point.Element(Dgm + "t")).Count() != 1)
            {
                return null;
            }

            var parTrans = byId.GetValueOrDefault((string?)link.Attribute("parTransId") ?? string.Empty);
            var sibTrans = byId.GetValueOrDefault((string?)link.Attribute("sibTransId") ?? string.Empty);
            var transitions = new[] { parTrans, sibTrans }.OfType<XElement>().Select(p => (string?)p.Attribute("modelId")).ToHashSet();
            var presentation = points.Where(p => (string?)p.Attribute("type") == "pres").ToList();
            items.Add(new Item(point, link, parTrans, sibTrans,
                [.. presentation.Where(p => (string?)p.Element(Dgm + "prSet")?.Attribute("presAssocID") == (string?)point.Attribute("modelId"))],
                [.. presentation.Where(p => transitions.Contains((string?)p.Element(Dgm + "prSet")?.Attribute("presAssocID")))]));
        }

        return items;
    }

    private static int Order(XElement connection, string name) =>
        int.TryParse((string?)connection.Attribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

    /// <summary>
    /// El elemento de cada forma de <see cref="Shapes"/> si el número de elementos se sabe cambiar: cada forma es de uno,
    /// por orden, y cada uno tiene una sola forma con su texto. <c>null</c> si no.
    /// </summary>
    public static List<int>? Items(XElement drawing, XElement? data)
    {
        if (data is null || ItemsOf(data) is not { } items)
        {
            return null;
        }

        var owners = new Dictionary<string, (int Item, bool Node)>();
        foreach (var (item, index) in items.Select((item, index) => (item, index)))
        {
            item.Nodes.ForEach(p => owners[(string)p.Attribute("modelId")!] = (index, true));
            item.Arrows.ForEach(p => owners[(string)p.Attribute("modelId")!] = (index, false));
        }

        var links = Links(drawing, data);
        var result = new List<int>();
        var texts = new int[items.Count];
        foreach (var (sp, k) in Shapes(drawing).Select((sp, k) => (sp, k)))
        {
            if (!owners.TryGetValue((string?)sp.Attribute("modelId") ?? string.Empty, out var owner) || (result.Count > 0 && owner.Item < result[^1]))
            {
                return null;
            }

            var count = Paragraphs(sp.Element(Dsp + "txBody")).Count();
            if (owner.Node != (count > 0) || (count > 0 && !(links[k] is [(var point, 0)] && point == items[owner.Item].Point)))
            {
                return null;
            }

            texts[owner.Item] += count;
            result.Add(owner.Item);
        }

        return texts.All(t => t == 1) ? result : null;
    }

    /// <summary>
    /// Los datos y el dibujo de un SmartArt con otro número de elementos: <paramref name="after"/> son sus formas como
    /// las dejó el modelo (con su elemento, su sitio y su texto). Los elementos nuevos copian el último (sus puntos, su
    /// conexión, sus presentaciones y sus formas, con otros identificadores); los que sobran se quitan con todo lo suyo.
    /// <c>null</c> si las partes no son como las que se leyeron.
    /// </summary>
    public static (byte[] Data, byte[] Drawing)? Resize(byte[] data, byte[] drawing, IReadOnlyList<Shape> after)
    {
        if (Load(data) is not { } model || Load(drawing) is not { } picture || ItemsOf(model.Root!) is not { } items
            || Items(picture.Root!, model.Root) is null || after.Any(s => s.DiagramItem is null))
        {
            return null;
        }

        var groups = after.GroupBy(s => s.DiagramItem!.Value).OrderBy(g => g.Key).Select(g => g.ToList()).ToList();
        var n = items.Count;
        var m = groups.Count;
        var shapes = Shapes(picture.Root!).ToList();
        var points = model.Root!.Element(Dgm + "ptLst")!;
        var connections = model.Root!.Element(Dgm + "cxnLst")!;
        var cxns = connections.Elements(Dgm + "cxn").ToList();
        string Id(XElement e) => (string)e.Attribute("modelId")!;
        List<XElement> ShapesOf(IEnumerable<XElement> presentation)
        {
            var ids = presentation.Select(Id).ToHashSet();
            return [.. shapes.Where(sp => ids.Contains((string?)sp.Attribute("modelId") ?? string.Empty))];
        }

        // Lo que se quita: todo lo de los elementos que sobran y las flechas que no van en su sitio.
        var removed = new HashSet<string>();
        void Remove(IEnumerable<XElement> presentation)
        {
            foreach (var p in presentation.ToList())
            {
                removed.Add(Id(p));
                p.Remove();
            }
        }

        // El punto de presentación clonado de cada uno de la plantilla, y su orden dentro de su elemento.
        var newPoints = new List<XElement>();
        var newPresentation = new List<XElement>();
        var newConnections = new List<XElement>();
        var place = new Dictionary<string, (int Item, int Rank)>();
        foreach (var (item, j) in items.Select((item, j) => (item, j)))
        {
            Rank(item.Nodes.Concat(item.Arrows), j);
        }

        void Rank(IEnumerable<XElement> presentation, int j)
        {
            var parents = cxns.Where(c => (string?)c.Attribute("type") == "presParOf").ToList();
            var orders = presentation.Select(p => (Id(p), parents.FirstOrDefault(c => (string?)c.Attribute("destId") == Id(p)) is { } c ? Order(c, "srcOrd") : 0)).ToList();
            var low = orders.Count == 0 ? 0 : orders.Min(o => o.Item2);
            orders.ForEach(o => place[o.Item1] = (j, o.Item2 - low));
        }

        void Clone(List<XElement> presentation, Dictionary<string, string> map, int j)
        {
            foreach (var p in presentation)
            {
                map[Id(p)] = NewId();
            }

            var clones = new List<XElement>();
            foreach (var p in presentation)
            {
                var copy = new XElement(p);
                copy.SetAttributeValue("modelId", map[Id(p)]);
                if (copy.Element(Dgm + "prSet") is { } prSet && map.TryGetValue((string?)prSet.Attribute("presAssocID") ?? string.Empty, out var assoc))
                {
                    prSet.SetAttributeValue("presAssocID", assoc);
                }

                clones.Add(copy);
                var rank = place.TryGetValue(Id(p), out var r) ? r.Rank : 0;
                place[map[Id(p)]] = (j, rank);
            }

            var inside = presentation.Select(Id).ToHashSet();
            foreach (var c in cxns.Where(c => (string?)c.Attribute("type") is "presOf" or "presParOf"
                && (inside.Contains((string?)c.Attribute("destId") ?? string.Empty) || inside.Contains((string?)c.Attribute("srcId") ?? string.Empty))))
            {
                var copy = new XElement(c);
                copy.SetAttributeValue("modelId", NewId());
                foreach (var name in new[] { "srcId", "destId" })
                {
                    if (map.TryGetValue((string?)copy.Attribute(name) ?? string.Empty, out var to))
                    {
                        copy.SetAttributeValue(name, to);
                    }
                }

                newConnections.Add(copy);
            }

            newPresentation.AddRange(clones);
        }

        var drawn = new List<XElement>();
        for (var j = 0; j < m; j++)
        {
            var arrowsFrom = j < n && (j == m - 1) == (j == n - 1) ? j : j == m - 1 ? n - 1 : n >= 2 ? Math.Min(j, n - 2) : -1;
            var node = groups[j].First(s => !s.TextLocked && s.Blocks.OfType<Paragraph>().Any());
            var text = node.Blocks.OfType<Paragraph>().First().PlainText;
            XElement point;
            XElement? parTrans, sibTrans;
            List<XElement> nodeShapes;
            var map = new Dictionary<string, string>();
            if (j < n)
            {
                (point, parTrans, sibTrans) = (items[j].Point, items[j].ParTrans, items[j].SibTrans);
                nodeShapes = ShapesOf(items[j].Nodes);
                items[j].Link.SetAttributeValue("srcOrd", j.ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                var template = items[n - 1];
                point = new XElement(template.Point);
                point.SetAttributeValue("modelId", map[Id(template.Point)] = NewId());
                point.Element(Dgm + "prSet")?.SetAttributeValue("phldr", null);
                var link = new XElement(template.Link);
                link.SetAttributeValue("modelId", NewId());
                link.SetAttributeValue("destId", Id(point));
                link.SetAttributeValue("srcOrd", j.ToString(CultureInfo.InvariantCulture));
                (parTrans, sibTrans) = (Transition(template.ParTrans, "parTransId"), Transition(template.SibTrans, "sibTransId"));
                XElement? Transition(XElement? from, string attribute)
                {
                    if (from is null)
                    {
                        return null;
                    }

                    var copy = new XElement(from);
                    copy.SetAttributeValue("modelId", map[Id(from)] = NewId());
                    copy.SetAttributeValue("cxnId", (string?)link.Attribute("modelId"));
                    link.SetAttributeValue(attribute, Id(copy));
                    return copy;
                }

                newPoints.AddRange(new[] { point, parTrans, sibTrans }.OfType<XElement>());
                newConnections.Add(link);
                Clone(template.Nodes, map, j);
                nodeShapes = [.. ShapesOf(template.Nodes).Select(sp => Copy(sp, map))];
            }

            SetText(Paragraphs(point.Element(Dgm + "t")).First(), text);
            List<XElement> arrowShapes;
            if (arrowsFrom == j)
            {
                arrowShapes = ShapesOf(items[j].Arrows);
            }
            else
            {
                if (j < n)
                {
                    Remove(items[j].Arrows);
                }

                if (arrowsFrom >= 0)
                {
                    var from = items[arrowsFrom];
                    var arrowMap = new Dictionary<string, string>();
                    foreach (var (a, b) in new[] { (from.ParTrans, parTrans), (from.SibTrans, sibTrans) })
                    {
                        if (a is not null && b is not null)
                        {
                            arrowMap[Id(a)] = Id(b);
                        }
                    }

                    Clone(from.Arrows, arrowMap, j);
                    arrowShapes = [.. ShapesOf(from.Arrows).Select(sp => Copy(sp, arrowMap))];
                }
                else
                {
                    arrowShapes = [];
                }
            }

            // El sitio y el texto que dejó el modelo: la forma con texto primero y luego las flechas, en su orden.
            var targets = new[] { node }.Concat(groups[j].Where(s => s != node)).ToList();
            foreach (var (sp, shape) in nodeShapes.Concat(arrowShapes).Zip(targets))
            {
                Fit(sp, shape);
            }

            if (nodeShapes.Count > 0)
            {
                SetText(Paragraphs(nodeShapes[0].Element(Dsp + "txBody")).First(), text);
            }

            drawn.AddRange(nodeShapes.Concat(arrowShapes));
        }

        for (var j = m; j < n; j++)
        {
            Remove(items[j].Nodes.Concat(items[j].Arrows));
            removed.UnionWith(new[] { items[j].Point, items[j].ParTrans, items[j].SibTrans }.OfType<XElement>().Select(Id));
            new[] { items[j].Point, items[j].ParTrans, items[j].SibTrans }.OfType<XElement>().ToList().ForEach(p => p.Remove());
            items[j].Link.Remove();
        }

        foreach (var c in connections.Elements(Dgm + "cxn").Where(c => removed.Contains((string?)c.Attribute("srcId") ?? string.Empty) || removed.Contains((string?)c.Attribute("destId") ?? string.Empty)).ToList())
        {
            c.Remove();
        }

        // Los puntos nuevos van tras los de su clase y las conexiones al final; el dibujo, con las formas en orden.
        if (points.Elements(Dgm + "pt").LastOrDefault(p => (string?)p.Attribute("type") != "pres") is { } lastPoint)
        {
            lastPoint.AddAfterSelf(newPoints);
        }
        else
        {
            points.AddFirst(newPoints);
        }

        points.Add(newPresentation);
        connections.Add(newConnections);
        Renumber(model.Root!, place);
        var tree = shapes.FirstOrDefault()?.Parent ?? picture.Root!.Element(Dsp + "spTree")!;
        var anchor = shapes.FirstOrDefault()?.PreviousNode;
        shapes.ForEach(sp => sp.Remove());
        if (anchor is not null)
        {
            anchor.AddAfterSelf(drawn);
        }
        else
        {
            tree.AddFirst(drawn);
        }

        return (Bytes(model), Bytes(picture));
    }

    private static string NewId() => "{" + Guid.NewGuid().ToString().ToUpperInvariant() + "}";

    /// <summary>Copia de una forma del dibujo para un punto de presentación clonado.</summary>
    private static XElement Copy(XElement sp, Dictionary<string, string> map)
    {
        var copy = new XElement(sp);
        if (map.TryGetValue((string?)sp.Attribute("modelId") ?? string.Empty, out var id))
        {
            copy.SetAttributeValue("modelId", id);
        }

        return copy;
    }

    /// <summary>Pone una forma del dibujo en el sitio y con el tamaño de letra de la del modelo; su caja de texto, a la par.</summary>
    private static void Fit(XElement sp, Shape shape)
    {
        if (sp.Element(Dsp + "spPr")?.Element(A + "xfrm") is not { } transform || transform.Element(A + "off") is not { } off || transform.Element(A + "ext") is not { } ext)
        {
            return;
        }

        double Value(XElement e, string name) => double.TryParse((string?)e.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
        var (x, y, cx, cy) = (Value(off, "x"), Value(off, "y"), Value(ext, "cx"), Value(ext, "cy"));
        var sx = cx > 0 ? shape.Width.Emu / cx : 1;
        var sy = cy > 0 ? shape.Height.Emu / cy : 1;
        string Text(double v) => Math.Round(v).ToString(CultureInfo.InvariantCulture);
        if (sp.Element(Dsp + "txXfrm") is { } box && box.Element(A + "off") is { } boxOff && box.Element(A + "ext") is { } boxExt)
        {
            boxOff.SetAttributeValue("x", Text(shape.X.Emu + ((Value(boxOff, "x") - x) * sx)));
            boxOff.SetAttributeValue("y", Text(shape.Y.Emu + ((Value(boxOff, "y") - y) * sy)));
            boxExt.SetAttributeValue("cx", Text(Value(boxExt, "cx") * sx));
            boxExt.SetAttributeValue("cy", Text(Value(boxExt, "cy") * sy));
        }

        off.SetAttributeValue("x", Text(shape.X.Emu));
        off.SetAttributeValue("y", Text(shape.Y.Emu));
        ext.SetAttributeValue("cx", Text(shape.Width.Emu));
        ext.SetAttributeValue("cy", Text(shape.Height.Emu));
        transform.SetAttributeValue("rot", shape.Rotation == 0 ? null : Text(shape.Rotation * 60_000));
        transform.SetAttributeValue("flipH", shape.FlipHorizontal ? "1" : null);

        // El trazo de un conector, que el modelo rehace al recolocarlo (recto o en codo), en EMU de su caja.
        if (shape.DiagramConnector && shape.Paths is [{ } path] && sp.Element(Dsp + "spPr")?.Element(A + "custGeom")?.Element(A + "pathLst") is { } paths)
        {
            var steps = path.Steps.Where(step => step.Command is PathCommand.Move or PathCommand.Line)
                .Select(step => new XElement(A + (step.Command == PathCommand.Move ? "moveTo" : "lnTo"),
                    new XElement(A + "pt", new XAttribute("x", Text(step.X * shape.Width.Emu)), new XAttribute("y", Text(step.Y * shape.Height.Emu)))));
            if (path.Steps.All(step => step.Command is PathCommand.Move or PathCommand.Line))
            {
                paths.ReplaceNodes(new XElement(A + "path", steps));
            }
        }
        if (shape.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<TextRun>().FirstOrDefault()?.Format.Size is { } size)
        {
            foreach (var properties in sp.Descendants(A + "rPr").Concat(sp.Descendants(A + "endParaRPr")).Where(r => r.Attribute("sz") is not null))
            {
                properties.SetAttributeValue("sz", Text(size * 100));
            }
        }
    }

    /// <summary>
    /// Los órdenes tras cambiar los elementos: el de cada presentación entre las de su padre (las de los elementos por
    /// elemento y en el orden que tenían dentro del suyo) y el número y el índice de estilo de cada clase de presentación.
    /// </summary>
    private static void Renumber(XElement data, Dictionary<string, (int Item, int Rank)> place)
    {
        var connections = data.Element(Dgm + "cxnLst")!.Elements(Dgm + "cxn").Where(c => (string?)c.Attribute("type") == "presParOf").ToList();
        foreach (var children in connections.GroupBy(c => (string?)c.Attribute("srcId")))
        {
            var list = children.OrderBy(c => Order(c, "srcOrd")).ToList();
            var first = list.FindIndex(c => place.ContainsKey((string?)c.Attribute("destId") ?? string.Empty));
            if (first < 0)
            {
                continue;
            }

            var ordered = list.Take(first).Where(c => !place.ContainsKey((string?)c.Attribute("destId") ?? string.Empty))
                .Concat(list.Where(c => place.ContainsKey((string?)c.Attribute("destId") ?? string.Empty)).OrderBy(c => place[(string)c.Attribute("destId")!].Item).ThenBy(c => place[(string)c.Attribute("destId")!].Rank))
                .Concat(list.Skip(first).Where(c => !place.ContainsKey((string?)c.Attribute("destId") ?? string.Empty))).ToList();
            for (var k = 0; k < ordered.Count; k++)
            {
                ordered[k].SetAttributeValue("srcOrd", k.ToString(CultureInfo.InvariantCulture));
            }
        }

        var presentation = data.Element(Dgm + "ptLst")!.Elements(Dgm + "pt").Where(p => place.ContainsKey((string?)p.Attribute("modelId") ?? string.Empty))
            .OrderBy(p => place[(string)p.Attribute("modelId")!].Item).ThenBy(p => place[(string)p.Attribute("modelId")!].Rank);
        foreach (var kind in presentation.Select(p => p.Element(Dgm + "prSet")).OfType<XElement>().Where(s => s.Attribute("presStyleCnt") is not null && s.Attribute("presStyleIdx") is not null)
            .GroupBy(s => ((string?)s.Attribute("presName"), (string?)s.Attribute("presStyleLbl"))))
        {
            var list = kind.ToList();
            for (var k = 0; k < list.Count; k++)
            {
                list[k].SetAttributeValue("presStyleIdx", k.ToString(CultureInfo.InvariantCulture));
                list[k].SetAttributeValue("presStyleCnt", list.Count.ToString(CultureInfo.InvariantCulture));
            }
        }
    }

    /// <summary>El texto de un párrafo: en su primer tramo, con su formato; los demás tramos, saltos y campos se quitan.</summary>
    private static void SetText(XElement paragraph, string text)
    {
        var first = paragraph.Elements(A + "r").FirstOrDefault();
        paragraph.Elements().Where(e => e.Name == A + "r" || e.Name == A + "br" || e.Name == A + "fld").Where(e => e != first).ToList().ForEach(e => e.Remove());
        if (first is null)
        {
            first = new XElement(A + "r", new XElement(A + "t"));
            if (paragraph.Element(A + "endParaRPr") is { } end)
            {
                end.AddBeforeSelf(first);
            }
            else
            {
                paragraph.Add(first);
            }
        }

        first.SetElementValue(A + "t", text);
    }

    private static XDocument? Load(byte[] part)
    {
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(part), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static byte[] Bytes(XDocument document)
    {
        using var output = new MemoryStream();
        using (var writer = XmlWriter.Create(output, new XmlWriterSettings { Encoding = new System.Text.UTF8Encoding(false) }))
        {
            document.Save(writer);
        }

        return output.ToArray();
    }
}
