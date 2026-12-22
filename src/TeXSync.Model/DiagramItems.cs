using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>Un elemento de un diagrama: su nivel (0 = primero) y de dónde sale al guardar.</summary>
/// <param name="Level">Nivel en el esquema del diagrama.</param>
/// <param name="Origin">El elemento del diagrama leído del archivo que es este; <c>null</c> si es nuevo.</param>
/// <param name="Template">
/// El elemento leído cuyas formas copia (uno nuevo, o uno que cambió de nivel); <c>null</c> si conserva las suyas.
/// </param>
public readonly record struct DiagramNode(int Level, int? Origin = null, int? Template = null)
{
    /// <summary>Va aparte de los de su nivel (el asistente de un organigrama): los nuevos no copian sus formas.</summary>
    public bool Side { get; init; }
}

/// <summary>Una línea del panel de texto de un diagrama.</summary>
/// <param name="Item">El elemento que era (su índice en <see cref="Shape.DiagramOutline"/>); <c>null</c> si es nuevo.</param>
/// <param name="Level">Su nivel: 0 el primero; cada línea, a lo más uno más que la anterior.</param>
/// <param name="Text">Su texto.</param>
public readonly record struct DiagramLine(int? Item, int Level, string Text);

/// <summary>
/// Añadir, quitar y cambiar de nivel elementos de un diagrama (SmartArt), como en su panel de texto de Word. Un
/// elemento nuevo copia las formas de otro de su nivel (la suya, su fondo, su conector, la flecha que lo sigue) y las
/// formas se recolocan en el marco según como estaban: en fila, en columna, en filas, en círculo o, en las jerarquías,
/// cada nivel en su fila con cada elemento sobre los suyos. Word vuelve a colocarlas al abrir el archivo; esto es para
/// verlo igual mientras tanto.
/// </summary>
internal static class DiagramItems
{
    /// <summary>Se sabe de qué elemento es cada forma y cada elemento tiene una sola forma con texto, de un párrafo.</summary>
    public static bool CanChange(Shape diagram)
    {
        var outline = diagram.DiagramOutline;
        if (outline.IsEmpty || diagram.Diagram.IsEmpty || diagram.Diagram.Any(s => s.DiagramItem is not { } item || item < 0 || item >= outline.Length))
        {
            return false;
        }

        var nodes = diagram.Diagram.Where(IsNode).GroupBy(s => s.DiagramItem!.Value).ToDictionary(g => g.Key, g => g.ToList());
        return Enumerable.Range(0, outline.Length).All(i => nodes.TryGetValue(i, out var list) && list is [var node] && node.Blocks.OfType<Paragraph>().Count() == 1);
    }

    /// <summary>Las líneas del panel de texto: el texto de cada elemento con su nivel.</summary>
    public static ImmutableArray<DiagramLine> Lines(Shape diagram) => !CanChange(diagram) ? [] :
        [.. diagram.DiagramOutline.Select((node, i) => new DiagramLine(i, node.Level, NodeOf(diagram.Diagram, i).Blocks.OfType<Paragraph>().Single().PlainText))];

    /// <summary>El diagrama con otros elementos; ver <see cref="Shape.WithDiagramLines"/>.</summary>
    public static Shape Change(Shape diagram, IReadOnlyList<DiagramLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var outline = diagram.DiagramOutline;
        if (!CanChange(diagram) || lines.Count == 0 || lines[0].Level != 0
            || lines.Where(l => l.Item is not null).Select(l => l.Item!.Value).Distinct().Count() != lines.Count(l => l.Item is not null)
            || lines.Any(l => l.Item is { } item && (item < 0 || item >= outline.Length)))
        {
            return diagram;
        }

        // En uno de un nivel (lista, proceso, ciclo) todos siguen en él; en uno de varios, cada uno a lo más uno bajo el de antes.
        var single = outline.All(n => n.Level == 0);
        for (var k = 1; k < lines.Count; k++)
        {
            if (lines[k].Level < 0 || lines[k].Level > lines[k - 1].Level + 1 || (single && lines[k].Level > 0))
            {
                return diagram;
            }
        }

        // Solo cambian textos: cada forma con el suyo, sin moverse.
        if (lines.Count == outline.Length && lines.Select((l, k) => l.Item == k && l.Level == outline[k].Level).All(same => same))
        {
            return diagram with
            {
                Diagram = FitText([.. diagram.Diagram.Select(s => IsNode(s) && lines[s.DiagramItem!.Value].Text is var text && s.Blocks.OfType<Paragraph>().Single().PlainText != text
                    ? s with { Blocks = [.. s.Blocks.Select(b => b is Paragraph p ? Retext(p, text) : b)] } : s)]),
            };
        }

        // Un nivel: en fila, columna, filas o círculo, como estaban (los nuevos copian el último).
        if (outline.All(n => n.Level == 0) && lines.All(l => l.Level == 0) && Groups(diagram.Diagram) is not null)
        {
            var texts = lines.Select(l => l.Text).ToList();
            return diagram with
            {
                Diagram = FitText(Resize(diagram.Diagram, texts, diagram.Width, diagram.Height)),
                DiagramOutline = [.. texts.Select((_, j) => j < outline.Length ? outline[j]
                    : new DiagramNode(0, null, outline[^1].Template ?? outline[^1].Origin))],
            };
        }

        return Tree(diagram, lines);
    }

    /// <summary>La forma con el texto de su elemento; las demás de un elemento son fondos, conectores o flechas sin texto.</summary>
    private static bool IsNode(Shape shape) => !shape.TextLocked && shape.Blocks.OfType<Paragraph>().Any();

    private static Shape NodeOf(ImmutableArray<Shape> diagram, int item) => diagram.Single(s => s.DiagramItem == item && IsNode(s));

    /// <summary>
    /// Un diagrama de varios niveles con otro esquema. Cada elemento conserva sus formas si sigue en su nivel; si no, o si
    /// es nuevo, copia las del último de su nivel. Cada nivel va en su fila, como estaban, con cada elemento centrado sobre
    /// los suyos y las líneas de cada uno al de encima; todo a la escala que quepa en el marco, sin crecer.
    /// </summary>
    private static Shape Tree(Shape diagram, IReadOnlyList<DiagramLine> lines)
    {
        var outline = diagram.DiagramOutline;
        var shapes = diagram.Diagram;
        var owned = Enumerable.Range(0, outline.Length).Select(i => shapes.Where(s => s.DiagramItem == i).ToList()).ToList();

        // De quién copia cada elemento: él mismo si sigue en su nivel; si no, el último de su nivel que se conserva.
        var templates = new int[lines.Count];
        var nodes = new DiagramNode[lines.Count];
        for (var k = 0; k < lines.Count; k++)
        {
            var line = lines[k];
            if (line.Item is { } item && outline[item].Level == line.Level)
            {
                templates[k] = item;
                nodes[k] = outline[item];
                continue;
            }

            // El último de su nivel que no va aparte; si no hay de su nivel (uno más hondo que todos), el del más hondo.
            var level = Math.Min(line.Level, outline.Max(n => n.Level));
            var candidates = Enumerable.Range(0, outline.Length).Where(i => outline[i].Level == level && owned[i].Count > 0).ToList();
            var template = candidates.LastOrDefault(i => !outline[i].Side, candidates.LastOrDefault(-1));
            if (template < 0)
            {
                return diagram;
            }

            templates[k] = template;
            nodes[k] = new DiagramNode(line.Level, line.Item is { } kept ? outline[kept].Origin : null, outline[template].Template ?? outline[template].Origin);
        }

        // La caja de las formas de cada elemento (sin su conector) y la fila de cada nivel, como estaban.
        Area Box(IEnumerable<Shape> list) => list.Aggregate(Area.Empty, (r, s) => r.Union(new Area(s.X.Emu, s.Y.Emu, s.Width.Emu, s.Height.Emu)));
        var boxes = owned.Select(list => Box(list.Where(s => !s.DiagramConnector))).ToList();
        var levels = outline.Select(n => n.Level).Distinct().Order().ToList();
        var rows = levels.ToDictionary(l => l, l => Enumerable.Range(0, outline.Length).Where(i => outline[i].Level == l && !boxes[i].IsEmpty)
            .OrderBy(i => outline[i].Side).ThenBy(i => boxes[i].Y).Select(i => boxes[i].Y).First());
        var gap = Enumerable.Range(0, outline.Length).SelectMany(i => Enumerable.Range(0, outline.Length)
                .Where(j => j != i && outline[j].Level == outline[i].Level && !boxes[i].IsEmpty && !boxes[j].IsEmpty && boxes[j].X >= boxes[i].Right && Math.Abs(boxes[j].Y - boxes[i].Y) < boxes[i].Height / 2)
                .Select(j => boxes[j].X - boxes[i].Right))
            .DefaultIfEmpty(boxes.Where(b => !b.IsEmpty).Average(b => b.Width) / 5).Min();

        // Un nivel más hondo que todos va bajo el último, a la distancia que llevaban los niveles.
        var step = levels.Count > 1 ? (rows[levels[^1]] - rows[levels[0]]) / (levels.Count - 1) : boxes.Where(b => !b.IsEmpty).Average(b => b.Height) * 1.5;
        double Row(int level) => rows.TryGetValue(level, out var row) ? row : rows[levels[^1]] + ((level - levels[^1]) * step);

        // El ancho de cada rama: el de su elemento o el de los suyos uno junto a otro; cada elemento, sobre los suyos. Los
        // que van aparte (asistentes) no cuentan: quedan junto al de encima, donde estaban.
        var parents = new int[lines.Count];
        var sides = new List<int>();
        var children = Enumerable.Range(0, lines.Count).Select(_ => new List<int>()).ToList();
        var roots = new List<int>();
        var stack = new List<int>();
        for (var k = 0; k < lines.Count; k++)
        {
            while (stack.Count > lines[k].Level)
            {
                stack.RemoveAt(stack.Count - 1);
            }

            parents[k] = stack.Count > 0 ? stack[^1] : -1;
            (parents[k] >= 0 && nodes[k].Side && templates[k] == nodes[k].Origin ? sides : parents[k] >= 0 ? children[parents[k]] : roots).Add(k);
            stack.Add(k);
        }

        var widths = new double[lines.Count];
        double Width(int k) => widths[k] = Math.Max(boxes[templates[k]].Width, children[k].Count == 0 ? 0 : children[k].Sum(Width) + ((children[k].Count - 1) * gap));
        _ = roots.Sum(Width);
        var lefts = new double[lines.Count];
        var tops = lines.Select(l => Row(l.Level)).ToArray();
        void Place(int k, double left)
        {
            lefts[k] = left + ((widths[k] - boxes[templates[k]].Width) / 2);
            var inner = left + ((widths[k] - (children[k].Sum(c => widths[c]) + ((children[k].Count - 1) * gap))) / 2);
            foreach (var child in children[k])
            {
                Place(child, inner);
                inner += widths[child] + gap;
            }
        }

        var at = 0.0;
        foreach (var root in roots)
        {
            Place(root, at);
            at += widths[root] + gap;
        }

        foreach (var k in sides)
        {
            var (mine, theirs) = (boxes[templates[k]], boxes[templates[parents[k]]]);
            lefts[k] = lefts[parents[k]] + (mine.X - theirs.X);
            tops[k] = tops[parents[k]] + (mine.Y - theirs.Y);
        }

        var shift = Enumerable.Range(0, lines.Count).Min(k => lefts[k]);
        for (var k = 0; k < lines.Count; k++)
        {
            lefts[k] -= shift;
        }

        var total = Enumerable.Range(0, lines.Count).Max(k => lefts[k] + boxes[templates[k]].Width);
        var top = tops.Min();
        var height = Enumerable.Range(0, lines.Count).Max(k => tops[k] - top + boxes[templates[k]].Height);
        var scale = Math.Min(1, Math.Min(diagram.Width.Emu / Math.Max(total, 1), diagram.Height.Emu / Math.Max(height, 1)));
        var (dx, dy) = ((diagram.Width.Emu - (total * scale)) / 2, (diagram.Height.Emu - (height * scale)) / 2);
        (double X, double Y) Corner(int k) => (dx + (lefts[k] * scale), dy + ((tops[k] - top) * scale));

        var connectors = ImmutableArray.CreateBuilder<Shape>();
        var others = ImmutableArray.CreateBuilder<Shape>();
        for (var k = 0; k < lines.Count; k++)
        {
            var box = boxes[templates[k]];
            var (x, y) = Corner(k);
            foreach (var shape in owned[templates[k]])
            {
                var sized = Scaled(shape, scale) with { DiagramItem = k };
                if (shape.DiagramConnector && !sides.Contains(k))
                {
                    if (parents[k] < 0)
                    {
                        continue;
                    }

                    // La línea va del centro de abajo del de encima al centro de arriba de este: recta si están uno sobre
                    // otro, o en codo, bajando hasta donde doblaba la de Word. Otras (la de un asistente) solo se recolocan.
                    var (px, py) = Corner(parents[k]);
                    var parent = boxes[templates[parents[k]]];
                    var from = (X: px + (parent.Width * scale / 2), Y: py + (parent.Height * scale));
                    var to = (X: x + (box.Width * scale / 2), Y: y);
                    connectors.Add(Connector(sized, from, to));
                    continue;
                }

                var moved = sized with
                {
                    X = new Length((long)Math.Round(x + ((shape.X.Emu - box.X) * scale))),
                    Y = new Length((long)Math.Round(y + ((shape.Y.Emu - box.Y) * scale))),
                };
                (shape.DiagramConnector ? connectors : others).Add(IsNode(shape) ? moved with { Blocks = [.. moved.Blocks.Select(b => b is Paragraph p && p.PlainText != lines[k].Text ? Retext(p, lines[k].Text) : b)] } : moved);
            }
        }

        connectors.AddRange(others);
        return diagram with { Diagram = FitText(connectors.ToImmutable()), DiagramOutline = [.. nodes] };
    }

    /// <summary>Un rectángulo en EMU; vacío si no tiene nada.</summary>
    private readonly record struct Area(double X, double Y, double Width, double Height)
    {
        public static Area Empty { get; } = new(0, 0, -1, -1);

        public bool IsEmpty => Width < 0;

        public double Right => X + Width;

        public Area Union(Area other)
        {
            if (IsEmpty)
            {
                return other;
            }

            var (left, top) = (Math.Min(X, other.X), Math.Min(Y, other.Y));
            return new Area(left, top, Math.Max(Right, other.Right) - left, Math.Max(Y + Height, other.Y + other.Height) - top);
        }
    }

    /// <summary>Ancho de la caja de una línea recta de un conector, como la de Word (7,2 puntos).</summary>
    private const double StraightWidth = 91_440;

    /// <summary>
    /// Un conector de jerarquía de <paramref name="from"/> (abajo del de encima) a <paramref name="to"/> (arriba de este).
    /// Si su trazo no es una línea de arriba abajo de la caja (la de un asistente sale de un lado), solo se recoloca.
    /// </summary>
    private static Shape Connector(Shape shape, (double X, double Y) from, (double X, double Y) to)
    {
        var height = Math.Max(to.Y - from.Y, 1);
        if (shape.Paths is not [{ Steps: [{ Command: PathCommand.Move } first, .., { Command: PathCommand.Line } last] steps } path]
            || Math.Abs(first.Y) > 0.01 || Math.Abs(last.Y - 1) > 0.01)
        {
            return shape with
            {
                X = new Length((long)Math.Round(Math.Min(from.X, to.X))),
                Y = new Length((long)Math.Round(from.Y)),
                Height = new Length((long)Math.Round(height)),
            };
        }

        if (Math.Abs(to.X - from.X) < StraightWidth / 2)
        {
            return shape with
            {
                X = new Length((long)Math.Round(to.X - (StraightWidth / 2))),
                Y = new Length((long)Math.Round(from.Y)),
                Width = new Length((long)StraightWidth),
                Height = new Length((long)Math.Round(height)),
                FlipHorizontal = false,
                Paths = [path with { Steps = [new PathStep(PathCommand.Move, 0.5, 0), new PathStep(PathCommand.Line, 0.5, 1)] }],
            };
        }

        // Donde dobla: la altura del codo del trazo de Word, o dos tercios si era recto.
        var bend = steps.Length >= 4 && steps[1].Y is > 0.05 and < 0.95 ? steps[1].Y : 0.68;
        var (start, end) = to.X > from.X ? (0d, 1d) : (1d, 0d);
        return shape with
        {
            X = new Length((long)Math.Round(Math.Min(from.X, to.X))),
            Y = new Length((long)Math.Round(from.Y)),
            Width = new Length((long)Math.Round(Math.Abs(to.X - from.X))),
            Height = new Length((long)Math.Round(height)),
            FlipHorizontal = false,
            Paths =
            [
                path with
                {
                    Steps =
                    [
                        new PathStep(PathCommand.Move, start, 0),
                        new PathStep(PathCommand.Line, start, bend),
                        new PathStep(PathCommand.Line, end, bend),
                        new PathStep(PathCommand.Line, end, 1),
                    ],
                },
            ],
        };
    }

    /// <summary>
    /// La letra de los textos de los elementos, igual en todos, a lo más la que tenían y tal que cada texto quepa en su
    /// forma como lo pondría Word (sin cortar palabras), con un ancho medio de letra estimado: el modelo no mide texto.
    /// </summary>
    private static ImmutableArray<Shape> FitText(ImmutableArray<Shape> shapes)
    {
        const double CharWidth = 0.55, LineHeight = 1.2;
        static double? SizeOf(Shape s) => s.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<TextRun>().FirstOrDefault()?.Format.Size;
        static bool Fits(Shape s, double size)
        {
            var width = (s.Width - s.PaddingLeft - s.PaddingRight).Points;
            var height = (s.Height - s.PaddingTop - s.PaddingBottom).Points;
            var lines = 0;
            foreach (var paragraph in s.Blocks.OfType<Paragraph>())
            {
                var used = double.PositiveInfinity;
                foreach (var word in paragraph.PlainText.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var w = word.Length * CharWidth * size;
                    if (w > width)
                    {
                        return false;
                    }

                    if (used + (CharWidth * size) + w > width)
                    {
                        lines++;
                        used = w;
                    }
                    else
                    {
                        used += (CharWidth * size) + w;
                    }
                }

                lines = Math.Max(lines, 1);
            }

            return lines * LineHeight * size <= height;
        }

        var nodes = shapes.Where(s => IsNode(s) && SizeOf(s) is not null).ToList();
        if (nodes.Count == 0)
        {
            return shapes;
        }

        var size = nodes.Max(s => SizeOf(s)!.Value);
        while (size > 6 && !nodes.All(s => Fits(s, Math.Min(size, SizeOf(s)!.Value))))
        {
            size -= 0.5;
        }

        return [.. shapes.Select(s => !nodes.Contains(s) || SizeOf(s) <= size ? s : s with
        {
            Blocks = [.. s.Blocks.Select(b => b is Paragraph p ? p with
            {
                Inlines = [.. p.Inlines.Select(i => i is TextRun { Format.Size: not null } run ? run with { Format = run.Format with { Size = size } } : i)],
            } : b)],
        })];
    }

    /// <summary>Las formas con un elemento por texto, recolocadas en el marco de <paramref name="width"/> por <paramref name="height"/>.</summary>
    private static ImmutableArray<Shape> Resize(ImmutableArray<Shape> diagram, List<string> texts, Length width, Length height)
    {
        var groups = Groups(diagram)!;
        var n = groups.Count;
        var m = texts.Count;
        var nodes = groups.Select(g => g.Single(IsNode)).ToList();
        var circle = Circle(nodes);
        var (scale, places) = circle is { } c ? Around(nodes, c, m) : Place(nodes, m, width.Emu, height.Emu);
        var w = nodes[0].Width.Emu * scale;
        var h = nodes[0].Height.Emu * scale;
        (double X, double Y) Center(int j) => (places[j].X + (w / 2), places[j].Y + (h / 2));
        (double X, double Y) OldCenter(int k) => (nodes[k].X.Emu + (nodes[k].Width.Emu / 2.0), nodes[k].Y.Emu + (nodes[k].Height.Emu / 2.0));

        var result = ImmutableArray.CreateBuilder<Shape>();
        for (var j = 0; j < m; j++)
        {
            // Un elemento nuevo copia el último; las flechas que siguen a uno de en medio, las de otro de en medio.
            var template = Math.Min(j, n - 1);
            var arrows = j < n && (j == m - 1) == (j == n - 1) ? j : j == m - 1 ? n - 1 : n >= 2 ? Math.Min(j, n - 2) : -1;
            foreach (var shape in groups[template])
            {
                if (IsNode(shape))
                {
                    var sized = Scaled(shape, scale);
                    result.Add(sized with
                    {
                        X = new Length((long)Math.Round(places[j].X)),
                        Y = new Length((long)Math.Round(places[j].Y)),
                        Blocks = [.. sized.Blocks.Select(b => b is Paragraph p && (j >= n || p.PlainText != texts[j]) ? Retext(p, texts[j]) : b)],
                        DiagramItem = j,
                    });
                }
            }

            if (arrows < 0)
            {
                continue;
            }

            foreach (var arrow in groups[arrows].Where(s => !IsNode(s)))
            {
                var sized = Scaled(arrow, scale);
                if (circle is { } round)
                {
                    // En un círculo la flecha gira con su sitio: el mismo ángulo respecto al punto medio entre los dos.
                    var turn = Angle(round, Middle(Center(j), Center((j + 1) % m)), round.Center) - Angle(round, Middle(OldCenter(arrows), OldCenter((arrows + 1) % n)), round.Center);
                    var (ax, ay) = (arrow.X.Emu + (arrow.Width.Emu / 2.0) - round.Center.X, arrow.Y.Emu + (arrow.Height.Emu / 2.0) - round.Center.Y);
                    var (cos, sin) = (Math.Cos(turn), Math.Sin(turn));
                    var (cx, cy) = (round.Center.X + (ax * cos) - (ay * sin), round.Center.Y + (ax * sin) + (ay * cos));
                    result.Add(sized with
                    {
                        X = new Length((long)Math.Round(cx - (sized.Width.Emu / 2.0))),
                        Y = new Length((long)Math.Round(cy - (sized.Height.Emu / 2.0))),
                        Rotation = ((arrow.Rotation + (turn * 180 / Math.PI)) % 360 + 360) % 360,
                        DiagramItem = j,
                    });
                    continue;
                }

                // La flecha guarda su sitio respecto al punto medio entre su elemento y el siguiente.
                var before = arrows + 1 < n ? Middle(OldCenter(arrows), OldCenter(arrows + 1)) : OldCenter(arrows);
                var after = j + 1 < m ? Middle(Center(j), Center(j + 1)) : Center(j);
                var x = after.X + ((arrow.X.Emu + (arrow.Width.Emu / 2.0) - before.X) * scale) - (sized.Width.Emu / 2.0);
                var y = after.Y + ((arrow.Y.Emu + (arrow.Height.Emu / 2.0) - before.Y) * scale) - (sized.Height.Emu / 2.0);
                result.Add(sized with { X = new Length((long)Math.Round(x)), Y = new Length((long)Math.Round(y)), DiagramItem = j });
            }
        }

        return result.ToImmutable();
    }

    /// <summary>El círculo en el que están las formas (tres o más, a la misma distancia de su centro), o <c>null</c>.</summary>
    private static (double X, double Y, double Radius, (double X, double Y) Center)? Circle(List<Shape> nodes)
    {
        if (nodes.Count < 3)
        {
            return null;
        }

        var centers = nodes.Select(s => (X: s.X.Emu + (s.Width.Emu / 2.0), Y: s.Y.Emu + (s.Height.Emu / 2.0))).ToList();
        var (mx, my) = (centers.Average(c => c.X), centers.Average(c => c.Y));
        var distances = centers.Select(c => Math.Sqrt(((c.X - mx) * (c.X - mx)) + ((c.Y - my) * (c.Y - my)))).ToList();
        var radius = distances.Average();
        var spreadY = centers.Max(c => c.Y) - centers.Min(c => c.Y);
        var spreadX = centers.Max(c => c.X) - centers.Min(c => c.X);
        return radius > 0 && distances.All(d => Math.Abs(d - radius) < radius / 20) && spreadX > radius && spreadY > radius
            ? (mx, my, radius, (mx, my)) : null;
    }

    private static double Angle((double X, double Y, double Radius, (double X, double Y) Center) circle, (double X, double Y) point, (double X, double Y) center)
    {
        _ = circle;
        return Math.Atan2(point.Y - center.Y, point.X - center.X);
    }

    /// <summary>
    /// <paramref name="count"/> formas en el mismo círculo, la primera donde estaba y las demás a igual distancia en el
    /// mismo sentido; más pequeñas si no caben.
    /// </summary>
    private static (double Scale, List<(double X, double Y)> Places) Around(List<Shape> nodes, (double X, double Y, double Radius, (double X, double Y) Center) circle, int count)
    {
        var centers = nodes.Select(s => (X: s.X.Emu + (s.Width.Emu / 2.0), Y: s.Y.Emu + (s.Height.Emu / 2.0))).ToList();
        var start = Math.Atan2(centers[0].Y - circle.Y, centers[0].X - circle.X);
        var step = Math.Atan2(centers[1].Y - circle.Y, centers[1].X - circle.X) - start;
        var direction = Math.Sin(step) >= 0 ? 1 : -1;
        var scale = Math.Min(1, Math.Sin(Math.PI / Math.Max(count, 2)) / Math.Sin(Math.PI / nodes.Count));
        var (w, h) = (nodes[0].Width.Emu * scale, nodes[0].Height.Emu * scale);
        var places = new List<(double X, double Y)>();
        for (var j = 0; j < count; j++)
        {
            var angle = start + (direction * 2 * Math.PI * j / count);
            places.Add((circle.X + (circle.Radius * Math.Cos(angle)) - (w / 2), circle.Y + (circle.Radius * Math.Sin(angle)) - (h / 2)));
        }

        return (scale, places);
    }

    private static (double X, double Y) Middle((double X, double Y) a, (double X, double Y) b) => ((a.X + b.X) / 2, (a.Y + b.Y) / 2);

    /// <summary>Las formas por elemento, o <c>null</c> si no van por orden empezando por el primero.</summary>
    private static List<List<Shape>>? Groups(ImmutableArray<Shape> diagram)
    {
        var groups = new List<List<Shape>>();
        foreach (var shape in diagram)
        {
            var item = shape.DiagramItem!.Value;
            if (item == groups.Count)
            {
                groups.Add([]);
            }
            else if (item != groups.Count - 1)
            {
                return null;
            }

            groups[^1].Add(shape);
        }

        return groups;
    }

    /// <summary>
    /// El tamaño (respecto al de ahora) y la esquina de las formas de <paramref name="count"/> elementos, en fila, en
    /// columna o en filas, como las de ahora, y centradas donde están.
    /// </summary>
    private static (double Scale, List<(double X, double Y)> Places) Place(List<Shape> nodes, int count, double width, double height)
    {
        var n = nodes.Count;
        double w = nodes[0].Width.Emu, h = nodes[0].Height.Emu;
        var tolerance = Math.Max(h, w) / 100;
        var row = n >= 2 && nodes.All(s => Math.Abs(s.Y.Emu - nodes[0].Y.Emu) <= tolerance);
        var column = n >= 2 && !row && nodes.All(s => Math.Abs(s.X.Emu - nodes[0].X.Emu) <= tolerance);
        var places = new List<(double X, double Y)>();
        if (row || column)
        {
            var size = row ? w : h;
            var across = row ? h : w;
            var gap = row ? nodes[1].X.Emu - (nodes[0].X.Emu + w) : nodes[1].Y.Emu - (nodes[0].Y.Emu + h);
            double Fit(int k) => Math.Min((row ? width : height) / ((k * size) + ((k - 1) * gap)), (row ? height : width) / across);
            var scale = Math.Min(Fit(count) / Fit(n), Fit(count));
            var middle = row ? (nodes[0].X.Emu + nodes[^1].X.Emu + w) / 2 : (nodes[0].Y.Emu + nodes[^1].Y.Emu + h) / 2;
            var start = middle - (scale * ((count * size) + ((count - 1) * gap)) / 2);
            var side = (row ? nodes[0].Y.Emu + (h / 2) : nodes[0].X.Emu + (w / 2)) - (scale * across / 2);
            for (var j = 0; j < count; j++)
            {
                var along = start + (j * scale * (size + gap));
                places.Add(row ? (along, side) : (side, along));
            }

            return (scale, places);
        }

        // En filas: el hueco entre formas de una fila y entre filas, de las que hay; si no, una décima del ancho.
        var neighbor = nodes.Skip(1).FirstOrDefault(s => Math.Abs(s.Y.Emu - nodes[0].Y.Emu) <= tolerance);
        var below = nodes.Skip(1).FirstOrDefault(s => s.Y.Emu > nodes[0].Y.Emu + (h / 2));
        var across2 = neighbor is not null ? neighbor.X.Emu - (nodes[0].X.Emu + w) : w / 10;
        var down = below is not null ? below.Y.Emu - (nodes[0].Y.Emu + h) : across2;
        (double Fit, int Columns) Best(int k)
        {
            var best = (Fit: 0.0, Columns: 1);
            for (var c = 1; c <= k; c++)
            {
                var r = (k + c - 1) / c;
                var fit = Math.Min(width / ((c * w) + ((c - 1) * across2)), height / ((r * h) + ((r - 1) * down)));
                if (fit > best.Fit)
                {
                    best = (fit, c);
                }
            }

            return best;
        }

        var (fitNow, columns) = Best(count);
        var gridScale = Math.Min(fitNow / Best(n).Fit, fitNow);
        var rows = (count + columns - 1) / columns;
        var top = (height - (gridScale * ((rows * h) + ((rows - 1) * down)))) / 2;
        for (var j = 0; j < count; j++)
        {
            var (line, at) = (j / columns, j % columns);
            var inLine = Math.Min(columns, count - (line * columns));
            var left = (width - (gridScale * ((inLine * w) + ((inLine - 1) * across2)))) / 2;
            places.Add((left + (at * gridScale * (w + across2)), top + (line * gridScale * (h + down))));
        }

        return (gridScale, places);
    }

    /// <summary>
    /// La forma a otro tamaño, con la letra a la par (en medios puntos) si se achica; si crece, la letra se queda, como
    /// en Word, que la ajusta al texto más largo.
    /// </summary>
    private static Shape Scaled(Shape shape, double scale) => scale == 1 ? shape : shape with
    {
        Width = new Length((long)Math.Round(shape.Width.Emu * scale)),
        Height = new Length((long)Math.Round(shape.Height.Emu * scale)),
        Blocks = [.. shape.Blocks.Select(b => b is Paragraph p ? p with
        {
            Inlines = [.. p.Inlines.Select(i => i is TextRun { Format.Size: { } size } run ? run with { Format = run.Format with { Size = Math.Max(1, Math.Round(size * Math.Min(scale, 1) * 2) / 2) } } : i)],
        } : b)],
    };

    private static Paragraph Retext(Paragraph paragraph, string text) =>
        paragraph with { Inlines = [new TextRun(text, paragraph.Inlines.OfType<TextRun>().FirstOrDefault()?.Format ?? default)] };
}
