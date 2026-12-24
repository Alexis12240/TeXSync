using System.Globalization;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Los SmartArt como esquema, el de su panel de texto de Word: cada elemento (un punto de los datos) cuelga de otro o del
/// documento, con sus puntos de presentación (los suyos, los de su conector y los de la flecha que lo sigue) y las formas
/// del dibujo de esos puntos. Al guardar un esquema cambiado, un elemento nuevo o que cambió de nivel copia los de otro de
/// su nivel; Word vuelve a colocar las formas al abrirlo.
/// </summary>
internal static partial class Diagrams
{
    /// <summary>Un elemento del esquema: su punto, la conexión que lo cuelga, su nivel y el elemento de encima (-1 si cuelga del documento).</summary>
    private sealed record Node(XElement Point, XElement Link, XElement? ParTrans, XElement? SibTrans, int Level, int Parent)
    {
        public HashSet<string> Associated { get; } = [.. new[] { Point, ParTrans, SibTrans }.OfType<XElement>().Select(p => (string)p.Attribute("modelId")!)];
    }

    /// <summary>Los elementos en el orden del panel de texto (cada uno tras el de encima), o <c>null</c> si los datos no son un esquema.</summary>
    private static List<Node>? Outline(XElement data)
    {
        var points = data.Element(Dgm + "ptLst")?.Elements(Dgm + "pt").ToList() ?? [];
        var connections = data.Element(Dgm + "cxnLst")?.Elements(Dgm + "cxn").ToList() ?? [];
        var byId = points.Where(p => p.Attribute("modelId") is not null).GroupBy(p => (string)p.Attribute("modelId")!).ToDictionary(g => g.Key, g => g.First());
        if (points.Where(p => (string?)p.Attribute("type") == "doc").ToList() is not [var document])
        {
            return null;
        }

        var links = connections.Where(c => (string?)c.Attribute("type") is null or "parOf").ToList();
        var children = links.GroupBy(c => (string?)c.Attribute("srcId") ?? string.Empty).ToDictionary(g => g.Key, g => g.OrderBy(c => Order(c, "srcOrd")).ToList());
        var nodes = points.Where(p => (string?)p.Attribute("type") is null or "node" or "asst").ToList();
        var result = new List<Node>();
        bool Visit(string id, int level, int parent)
        {
            foreach (var link in children.GetValueOrDefault(id) ?? [])
            {
                if (byId.GetValueOrDefault((string?)link.Attribute("destId") ?? string.Empty) is not { } point || !nodes.Contains(point)
                    || Paragraphs(point.Element(Dgm + "t")).Count() != 1 || result.Count > nodes.Count)
                {
                    return false;
                }

                result.Add(new Node(point, link, byId.GetValueOrDefault((string?)link.Attribute("parTransId") ?? string.Empty),
                    byId.GetValueOrDefault((string?)link.Attribute("sibTransId") ?? string.Empty), level, parent));
                if (!Visit((string)point.Attribute("modelId")!, level + 1, result.Count - 1))
                {
                    return false;
                }
            }

            return true;
        }

        return Visit((string)document.Attribute("modelId")!, 0, -1) && result.Count == nodes.Count && result.Count == links.Count && result.Count > 0 ? result : null;
    }

    /// <summary>
    /// El esquema de un SmartArt (el nivel de cada elemento y si es un asistente) y, de cada forma de <see cref="Shapes"/>,
    /// su elemento y si es su conector; <c>null</c> si
    /// alguna forma no es de un elemento o un elemento no tiene una sola forma con su texto (de su punto, un párrafo).
    /// </summary>
    public static (List<(int Level, bool Side)> Nodes, List<(int Item, bool Connector)> Shapes)? Tree(XElement drawing, XElement? data)
    {
        if (data is null || Outline(data) is not { } nodes)
        {
            return null;
        }

        var owners = new Dictionary<string, (int Item, bool Connector)>();
        foreach (var p in data.Element(Dgm + "ptLst")!.Elements(Dgm + "pt").Where(p => (string?)p.Attribute("type") == "pres"))
        {
            var assoc = (string?)p.Element(Dgm + "prSet")?.Attribute("presAssocID");
            var item = nodes.FindIndex(n => assoc is not null && n.Associated.Contains(assoc));
            if (item >= 0)
            {
                owners[(string)p.Attribute("modelId")!] = (item, nodes[item].ParTrans is { } par && (string?)par.Attribute("modelId") == assoc);
            }
        }

        var links = Links(drawing, data);
        var result = new List<(int, bool)>();
        var texts = new int[nodes.Count];
        foreach (var (sp, k) in Shapes(drawing).Select((sp, k) => (sp, k)))
        {
            if (!owners.TryGetValue((string?)sp.Attribute("modelId") ?? string.Empty, out var owner))
            {
                return null;
            }

            var count = Paragraphs(sp.Element(Dsp + "txBody")).Count();
            if (count > 0 && !(links[k] is [(var point, 0)] && point == nodes[owner.Item].Point))
            {
                return null;
            }

            texts[owner.Item] += count;
            result.Add(owner);
        }

        return texts.All(t => t == 1) ? ([.. nodes.Select(n => (n.Level, (string?)n.Point.Attribute("type") == "asst"))], result) : null;
    }

    /// <summary>
    /// Los datos y el dibujo de un SmartArt con otro esquema: <paramref name="after"/> son sus formas como las dejó el
    /// modelo y <paramref name="outline"/> sus elementos, que dicen cuál de los leídos es cada uno y de cuál copia sus
    /// formas. En un diagrama de un nivel con sus formas por orden, como <see cref="Resize"/>. <c>null</c> si las partes
    /// no son como las que se leyeron.
    /// </summary>
    public static (byte[] Data, byte[] Drawing)? Restructure(byte[] data, byte[] drawing, IReadOnlyList<Shape> after, IReadOnlyList<DiagramNode> outline)
    {
        if (outline.All(n => n.Level == 0) && Load(data) is { } single && Load(drawing) is { } flat
            && Outline(single.Root!) is { } old && old.All(n => n.Level == 0) && Items(flat.Root!, single.Root) is not null)
        {
            return Resize(data, drawing, after);
        }

        return Rebuild(data, drawing, after, outline);
    }

    private static (byte[] Data, byte[] Drawing)? Rebuild(byte[] data, byte[] drawing, IReadOnlyList<Shape> after, IReadOnlyList<DiagramNode> outline)
    {
        if (Load(data) is not { } model || Load(drawing) is not { } picture || Outline(model.Root!) is not { } nodes
            || Tree(picture.Root!, model.Root) is not { } tree || outline.Count == 0
            || outline.Any(n => n.Origin is { } o && (o < 0 || o >= nodes.Count)) || outline.Any(n => (n.Template ?? n.Origin) is not { } t || t < 0 || t >= nodes.Count))
        {
            return null;
        }

        string Id(XElement e) => (string)e.Attribute("modelId")!;
        var points = model.Root!.Element(Dgm + "ptLst")!;
        var connections = model.Root!.Element(Dgm + "cxnLst")!;
        var document = points.Elements(Dgm + "pt").Single(p => (string?)p.Attribute("type") == "doc");
        var presentation = points.Elements(Dgm + "pt").Where(p => (string?)p.Attribute("type") == "pres").ToList();
        string? Assoc(XElement pres) => (string?)pres.Element(Dgm + "prSet")?.Attribute("presAssocID");
        var cxns = connections.Elements(Dgm + "cxn").ToList();
        var presParents = cxns.Where(c => (string?)c.Attribute("type") == "presParOf").GroupBy(c => (string?)c.Attribute("destId") ?? string.Empty).ToDictionary(g => g.Key, g => g.First());
        var shapes = Shapes(picture.Root!).ToList();
        var shapeOf = shapes.GroupBy(sp => (string?)sp.Attribute("modelId") ?? string.Empty).ToDictionary(g => g.Key, g => g.First());

        // Lo de cada elemento leído: sus puntos de presentación (en su orden) y las formas del dibujo que son suyas.
        var own = nodes.Select(n => presentation.Where(p => Assoc(p) is { } a && n.Associated.Contains(a)).ToList()).ToList();
        var ownShapes = nodes.Select((_, i) => shapes.Where((sp, k) => tree.Shapes[k].Item == i).ToList()).ToList();
        var connectorShapes = shapes.Where((_, k) => tree.Shapes[k].Connector).ToHashSet();

        // Los que se quitan del todo, y la presentación de los que cambian de nivel (se rehace con la de otro).
        var kept = outline.Where(n => n.Origin is not null).Select(n => n.Origin!.Value).ToHashSet();
        var removed = new HashSet<string>();
        void Drop(IEnumerable<XElement> list)
        {
            foreach (var p in list.ToList())
            {
                removed.Add(Id(p));
                p.Remove();
            }
        }

        for (var i = 0; i < nodes.Count; i++)
        {
            if (!kept.Contains(i))
            {
                Drop(own[i]);
                Drop(new[] { nodes[i].Point, nodes[i].ParTrans, nodes[i].SibTrans }.OfType<XElement>());
                nodes[i].Link.Remove();
            }
        }

        foreach (var node in outline.Where(n => n.Origin is not null && n.Template is not null))
        {
            Drop(own[node.Origin!.Value]);
        }

        // Cada elemento del esquema nuevo: su punto (el suyo o una copia del de su plantilla) y su presentación.
        var newPoints = new List<XElement>();
        var newPresentation = new List<XElement>();
        var newConnections = new List<XElement>();
        var items = new List<(XElement Point, XElement Link, Dictionary<string, string> Map, List<XElement> Presentation, List<XElement> Shapes)>();
        for (var k = 0; k < outline.Count; k++)
        {
            var node = outline[k];
            var template = nodes[(node.Template ?? node.Origin)!.Value];
            var text = after.Where(s => s.DiagramItem == k && !s.TextLocked && s.Blocks.OfType<Paragraph>().Any()).Select(s => s.Blocks.OfType<Paragraph>().First().PlainText).FirstOrDefault() ?? string.Empty;
            XElement point, link;
            XElement? parTrans, sibTrans;
            var map = new Dictionary<string, string>();
            if (node.Origin is { } origin)
            {
                var mine = nodes[origin];
                (point, link, parTrans, sibTrans) = (mine.Point, mine.Link, mine.ParTrans, mine.SibTrans);
                foreach (var (a, b) in new[] { (template.Point, point), (template.ParTrans, parTrans), (template.SibTrans, sibTrans) })
                {
                    if (a is not null && b is not null)
                    {
                        map[Id(a)] = Id(b);
                    }
                }
            }
            else
            {
                point = new XElement(template.Point);
                point.SetAttributeValue("modelId", map[Id(template.Point)] = NewId());
                point.SetAttributeValue("type", null);
                point.Element(Dgm + "prSet")?.SetAttributeValue("phldr", null);
                link = new XElement(template.Link);
                link.SetAttributeValue("modelId", NewId());
                link.SetAttributeValue("destId", Id(point));
                var linkId = Id(link);
                XElement? Transition(XElement? from, string attribute)
                {
                    if (from is null)
                    {
                        return null;
                    }

                    var copy = new XElement(from);
                    copy.SetAttributeValue("modelId", map[Id(from)] = NewId());
                    copy.SetAttributeValue("cxnId", linkId);
                    link.SetAttributeValue(attribute, Id(copy));
                    return copy;
                }

                (parTrans, sibTrans) = (Transition(template.ParTrans, "parTransId"), Transition(template.SibTrans, "sibTransId"));
                newPoints.AddRange(new[] { point, parTrans, sibTrans }.OfType<XElement>());
                newConnections.Add(link);
            }

            if (Paragraphs(point.Element(Dgm + "t")).FirstOrDefault() is { } paragraph && string.Concat(paragraph.Elements(A + "r").Select(r => r.Element(A + "t")?.Value)) != text)
            {
                SetText(paragraph, text);
            }

            List<XElement> pres, drawn;
            var source = Array.IndexOf([.. nodes], template);
            if (node.Origin is not null && node.Template is null)
            {
                (pres, drawn) = (own[source], ownShapes[source]);
            }
            else
            {
                // La presentación de la plantilla, con otros identificadores y ligada a este elemento.
                foreach (var p in own[source])
                {
                    map[Id(p)] = NewId();
                }

                pres = [];
                foreach (var p in own[source])
                {
                    var copy = new XElement(p);
                    copy.SetAttributeValue("modelId", map[Id(p)]);
                    if (copy.Element(Dgm + "prSet") is { } prSet && map.TryGetValue((string?)prSet.Attribute("presAssocID") ?? string.Empty, out var assoc))
                    {
                        prSet.SetAttributeValue("presAssocID", assoc);
                    }

                    pres.Add(copy);
                }

                var inside = own[source].Select(Id).ToHashSet();
                foreach (var c in cxns.Where(c => (string?)c.Attribute("type") is "presOf" or "presParOf" && inside.Contains((string?)c.Attribute("destId") ?? string.Empty)))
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

                newPresentation.AddRange(pres);
                drawn = [.. ownShapes[source].Select(sp => Copy(sp, map))];
            }

            items.Add((point, link, map, pres, drawn));
        }

        // Cada elemento cuelga del de encima (o del documento), en su orden.
        var parents = new int[outline.Count];
        var stack = new List<int>();
        for (var k = 0; k < outline.Count; k++)
        {
            while (stack.Count > outline[k].Level)
            {
                stack.RemoveAt(stack.Count - 1);
            }

            parents[k] = stack.Count > 0 ? stack[^1] : -1;
            stack.Add(k);
            var order = Enumerable.Range(0, k).Count(j => parents[j] == parents[k]);
            items[k].Link.SetAttributeValue("srcId", parents[k] < 0 ? Id(document) : Id(items[parents[k]].Point));
            items[k].Link.SetAttributeValue("srcOrd", order.ToString(CultureInfo.InvariantCulture));
        }

        // Los puntos de presentación de arriba de cada elemento van en el contenedor de su elemento de encima con el
        // mismo nombre que el de su plantilla (o del documento).
        cxns = [.. connections.Elements(Dgm + "cxn").Concat(newConnections)];
        var place = new Dictionary<string, (int Item, int Rank)>();
        for (var k = 0; k < outline.Count; k++)
        {
            var mine = items[k].Presentation.Select(Id).ToHashSet();
            var template = (outline[k].Template ?? outline[k].Origin)!.Value;
            var ranks = own[template].Select(Id).Select((id, r) => (id, r)).ToDictionary(x => items[k].Map.GetValueOrDefault(x.id, x.id), x => x.r);
            foreach (var p in items[k].Presentation)
            {
                place[Id(p)] = (k, ranks.GetValueOrDefault(Id(p)));
            }

            foreach (var c in cxns.Where(c => (string?)c.Attribute("type") == "presParOf" && mine.Contains((string?)c.Attribute("destId") ?? string.Empty) && !mine.Contains((string?)c.Attribute("srcId") ?? string.Empty)))
            {
                var oldContainer = presentation.FirstOrDefault(p => Id(p) == (string?)presParents.GetValueOrDefault(items[k].Map.FirstOrDefault(m => m.Value == (string?)c.Attribute("destId")).Key ?? (string?)c.Attribute("destId") ?? string.Empty)?.Attribute("srcId"))
                    ?? presentation.FirstOrDefault(p => Id(p) == (string?)c.Attribute("srcId"));
                var name = (string?)oldContainer?.Element(Dgm + "prSet")?.Attribute("presName");
                var candidates = (parents[k] < 0
                    ? points.Elements(Dgm + "pt").Where(p => (string?)p.Attribute("type") == "pres" && Assoc(p) == Id(document))
                    : items[parents[k]].Presentation).ToList();

                // Si no hay uno con ese nombre (Word nombra distinto el de los hijos de cada nivel: hierChild2, hierChild4...),
                // el que está en el mismo sitio dentro de las presentaciones del de encima.
                if ((candidates.FirstOrDefault(p => (string?)p.Element(Dgm + "prSet")?.Attribute("presName") == name)
                    ?? (oldContainer is null ? null : Same(oldContainer, candidates))) is not { } container)
                {
                    return null;
                }

                c.SetAttributeValue("srcId", Id(container));
            }
        }

        // El punto de presentación de <paramref name="set"/> en el mismo sitio que <paramref name="old"/> entre los del
        // elemento (o del documento) que lo tenía: el mismo camino de órdenes desde el de arriba.
        XElement? Same(XElement old, List<XElement> set)
        {
            var owner = own.FirstOrDefault(list => list.Contains(old))
                ?? presentation.Where(p => Assoc(p) == Id(document)).ToList();
            var ids = owner.Select(Id).ToHashSet();
            var path = new List<int>();
            for (var id = Id(old); presParents.GetValueOrDefault(id) is { } up && ids.Contains((string?)up.Attribute("srcId") ?? string.Empty); id = (string)up.Attribute("srcId")!)
            {
                path.Insert(0, Order(up, "srcOrd"));
            }

            var inside = set.Select(Id).ToHashSet();
            var links = cxns.Where(c => (string?)c.Attribute("type") == "presParOf" && inside.Contains((string?)c.Attribute("destId") ?? string.Empty)).ToList();
            // Desde cada uno de arriba (su conector también lo es), el primero que tenga ese camino.
            foreach (var top in set.Where(p => !links.Any(c => (string?)c.Attribute("destId") == Id(p) && inside.Contains((string?)c.Attribute("srcId") ?? string.Empty))))
            {
                var current = top;
                foreach (var order in path)
                {
                    var next = current is null ? null : links.FirstOrDefault(c => (string?)c.Attribute("srcId") == Id(current) && Order(c, "srcOrd") == order);
                    current = next is null ? null : set.FirstOrDefault(p => Id(p) == (string?)next.Attribute("destId"));
                }

                if (current is not null)
                {
                    return current;
                }
            }

            return null;
        }

        // Fuera las conexiones de lo quitado; dentro lo nuevo, con los órdenes y los estilos contados de nuevo.
        foreach (var c in connections.Elements(Dgm + "cxn").Where(c => removed.Contains((string?)c.Attribute("srcId") ?? string.Empty) || removed.Contains((string?)c.Attribute("destId") ?? string.Empty)).ToList())
        {
            c.Remove();
        }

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

        // El dibujo, en el orden del modelo: los conectores detrás y luego las formas de cada elemento.
        var connectorsDrawn = items.SelectMany((item, k) => item.Shapes.Where(sp => IsConnector(sp, k))).ToList();
        var othersDrawn = items.SelectMany((item, k) => item.Shapes.Where(sp => !IsConnector(sp, k))).ToList();
        bool IsConnector(XElement sp, int k)
        {
            var template = (outline[k].Template ?? outline[k].Origin)!.Value;
            var original = shapeOf.GetValueOrDefault(items[k].Map.FirstOrDefault(m => m.Value == (string?)sp.Attribute("modelId")).Key ?? (string?)sp.Attribute("modelId") ?? string.Empty);
            return original is not null && connectorShapes.Contains(original) && ownShapes[template].Contains(original) && parents[k] >= 0;
        }

        // Un conector de un elemento sin uno de encima no se dibuja (su presentación queda; Word la rehace). Con el mismo
        // esquema (solo cambian textos) las formas siguen en el orden en que se leyeron, como las del modelo.
        var same = outline.Count == nodes.Count && outline.Select((n, k) => n.Origin == k && n.Template is null && n.Level == nodes[k].Level).All(s => s);
        var drawnAll = same ? [.. shapes] : connectorsDrawn.Concat(othersDrawn).ToList();
        var unused = items.SelectMany((item, k) => item.Shapes.Where(sp => parents[k] < 0 && shapeOf.GetValueOrDefault(items[k].Map.FirstOrDefault(m => m.Value == (string?)sp.Attribute("modelId")).Key ?? (string?)sp.Attribute("modelId") ?? string.Empty) is { } o && connectorShapes.Contains(o))).ToHashSet();
        drawnAll.RemoveAll(unused.Contains);
        if (drawnAll.Count != after.Count)
        {
            return null;
        }

        foreach (var (sp, shape) in drawnAll.Zip(after))
        {
            Fit(sp, shape);
            if (!shape.TextLocked && shape.Blocks.OfType<Paragraph>().FirstOrDefault() is { } paragraph && Paragraphs(sp.Element(Dsp + "txBody")).FirstOrDefault() is { } text)
            {
                SetText(text, paragraph.PlainText);
            }
        }

        var spTree = shapes.FirstOrDefault()?.Parent ?? picture.Root!.Element(Dsp + "spTree")!;
        var anchor = shapes.FirstOrDefault()?.PreviousNode;
        shapes.ForEach(sp => sp.Remove());
        if (anchor is not null)
        {
            anchor.AddAfterSelf(drawnAll);
        }
        else
        {
            spTree.AddFirst(drawnAll);
        }

        return (Bytes(model), Bytes(picture));
    }
}
