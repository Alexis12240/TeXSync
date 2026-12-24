using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>Lo que se escribe, pega o inserta en una diapositiva queda siempre en un objeto suyo.</summary>
public static partial class Slides
{
    /// <summary>Hueco que se deja entre un objeto nuevo y el que lo contenía.</summary>
    private static readonly Length Step = Length.FromInches(0.25);

    /// <summary>
    /// Deja la presentación como la entiende PowerPoint tras una edición de texto: lo escrito fuera de un objeto pasa a un
    /// cuadro de texto, y las tablas, imágenes y formas insertadas dentro de un texto salen a la diapositiva. Devuelve
    /// también dónde queda el cursor.
    /// </summary>
    public static (Document Document, TextPosition? Caret) Settle(this Document document, TextPosition? caret)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!document.ArePlaced() || document.Blocks.Select((b, i) => (b, i)).All(s => IsSettled(s.b, s.i == document.Blocks.Length - 1)))
        {
            return (document, caret);
        }

        var slides = new List<(Paragraph Anchor, PageSetup Page)>();
        var moved = caret;
        for (var start = 0; start < document.Blocks.Length;)
        {
            // Una diapositiva llega hasta el párrafo que cierra su sección: lo que se partió o se metió delante es suyo.
            var end = start;
            while (end < document.Blocks.Length - 1 && document.Blocks[end] is not Paragraph { Section: not null })
            {
                end++;
            }

            var page = document.PageOf(end);
            var (anchor, at) = Settle([.. document.Blocks.Skip(start).Take(end - start + 1)], page, caret is { } c && c.Paragraph.Steps[0] >= start && c.Paragraph.Steps[0] <= end ? c : null, start);
            if (at is { } inside)
            {
                moved = inside with { Paragraph = new BlockPath([slides.Count, .. inside.Paragraph.Steps.Skip(1)]) };
            }

            slides.Add((anchor, page));
            start = end + 1;
        }

        return (document.WithSlides(slides), moved);
    }

    private static bool IsSettled(Block block, bool last) => block is Paragraph paragraph && (last || paragraph.Section is not null)
        && paragraph.Inlines.All(i => AsShape(i) is { Floating: not null } shape && Sound(shape));

    /// <summary>El texto de la forma no lleva objetos dentro; una tabla va sola en la suya.</summary>
    private static bool Sound(Shape shape) => shape.Children.All(Sound)
        && ((shape.Blocks is [Table table, .. var rest] && rest.All(b => b is Paragraph { PlainText.Length: 0 } p && p.Inlines.All(i => AsShape(i) is null)) && !Drawings([table]).Any())
            || (shape.Blocks.All(b => b is not Table) && !Drawings(shape.Blocks).Any()));

    private static IEnumerable<Inline> Drawings(IEnumerable<Block> blocks) => blocks.SelectMany(b => b switch
    {
        Paragraph paragraph => paragraph.Inlines.Where(i => AsShape(i) is not null),
        Table table => Drawings(table.Rows.SelectMany(r => r.Cells).SelectMany(c => c.Blocks)),
        _ => [],
    });

    private static (Paragraph Anchor, TextPosition? Caret) Settle(ImmutableArray<Block> blocks, PageSetup page, TextPosition? caret, int start)
    {
        // El ancla es la que cerraba la sección; al partirla, su origen queda en la primera mitad.
        var anchor = blocks.OfType<Paragraph>().FirstOrDefault(p => p.Origin is not null) ?? blocks.OfType<Paragraph>().LastOrDefault() ?? Anchor([], page);
        var objects = new List<Inline>();
        var loose = new List<Block>();
        var added = new List<Inline>();
        var order = blocks.SelectMany(b => Drawings([b])).Select(i => AsShape(i)!.Floating?.Order ?? 0).DefaultIfEmpty(0).Max();
        TextPosition? moved = caret is { Paragraph.Steps.Length: 1 } ? new TextPosition(BlockPath.Top(0), 0) : null;
        (int Loose, int Offset)? typed = null;
        for (var b = 0; b < blocks.Length; b++)
        {
            var here = caret is { } c && c.Paragraph.Steps[0] == start + b ? c : (TextPosition?)null;
            if (blocks[b] is not Paragraph paragraph)
            {
                if (blocks[b] is Table table)
                {
                    added.Add(TableObject(table, page, ++order));
                    if (here is { Paragraph.Steps.Length: > 1 } cell)
                    {
                        // Dentro del objeto nuevo, que se añade al final: su número se sabe al terminar.
                        moved = cell with { Paragraph = new BlockPath([0, -added.Count, -1, 0, .. cell.Paragraph.Steps.Skip(1)]) };
                    }
                }

                continue;
            }

            var text = ImmutableArray.CreateBuilder<Inline>();
            for (var i = 0; i < paragraph.Inlines.Length; i++)
            {
                var inline = paragraph.Inlines[i];
                if (AsShape(inline) is not { } shape)
                {
                    text.Add(inline);
                    continue;
                }

                var inside = here is { Paragraph.Steps.Length: > 1 } p && p.Paragraph.Steps[1] == i ? p : (TextPosition?)null;
                if (shape.Floating is null)
                {
                    added.Add(Centered(inline, page, ++order));
                    continue;
                }

                var (kept, out_, outside) = Extract(shape, page, ref order);
                if (inside is { } at)
                {
                    // En su mismo bloque, o con su tabla si esta salió de la forma.
                    var from = at.Paragraph.Steps;
                    moved = from is [_, _, -1, var block, ..] && outside.TryGetValue(block, out var number)
                        ? at with { Paragraph = new BlockPath([0, -(added.Count + number + 1), -1, 0, .. from.Skip(4)]) }
                        : at with { Paragraph = new BlockPath([0, objects.Count, from[2], from[3] - (from[2] == -1 ? outside.Keys.Count(k => k < from[3]) : 0), .. from.Skip(4)]) };
                }

                objects.Add(ReferenceEquals(kept, shape) ? inline : ((PreservedInline)inline) with { Shape = kept });
                added.AddRange(out_);
            }

            if (text.Any(i => i.PlainText.Length > 0 || i is Equation))
            {
                if (here is { Paragraph.Steps.Length: 1 } on)
                {
                    typed = (loose.Count, on.Offset);
                }

                loose.Add(new Paragraph(null, text.ToImmutable()));
            }
            else if (here is { Paragraph.Steps.Length: 1 } && loose.Count > 0)
            {
                typed = (loose.Count, 0);
                loose.Add(new Paragraph(null, []));
            }
        }

        if (moved is { Paragraph.Steps: [_, < 0, ..] steps } into)
        {
            moved = into with { Paragraph = new BlockPath([0, objects.Count - steps[1] - 1, .. steps.Skip(2)]) };
        }

        objects.AddRange(added);
        if (loose.Count > 0)
        {
            if (typed is { } last)
            {
                moved = new TextPosition(new BlockPath([0, objects.Count, -1, last.Loose]), last.Offset);
            }

            var width = Smaller(page.Width, Length.FromInches(5));
            var box = new Shape(width, Length.FromInches(0.4 * loose.Count), [.. loose]) { Line = null };
            objects.Add(Centered(Place(box), page, ++order));
        }

        return (anchor with { Inlines = [.. objects] }, moved);
    }

    /// <summary>Saca de una forma las tablas, imágenes y formas que se insertaron en su texto.</summary>
    /// <returns>La forma, lo que sale de ella y qué bloques suyos eran las tablas que salen, con su número entre lo que sale.</returns>
    private static (Shape Kept, List<Inline> Out, Dictionary<int, int> Tables) Extract(Shape shape, PageSetup page, ref long order)
    {
        var found = new List<Inline>();
        var moved = new Dictionary<int, int>();
        if (Sound(shape) || shape.Floating is not { } floating)
        {
            return (shape, found, moved);
        }

        var at = (X: (floating.OffsetX ?? default) + Step, Y: (floating.OffsetY ?? default) + Step);
        var next = order;
        var blocks = shape.Blocks is [Table] ? Clean(shape.Blocks, tables: true) : Clean(shape.Blocks, tables: false);
        order = next;
        return (shape with { Blocks = blocks.IsEmpty ? [new Paragraph(null, [])] : blocks }, found, moved);

        ImmutableArray<Block> Clean(ImmutableArray<Block> source, bool tables)
        {
            var kept = ImmutableArray.CreateBuilder<Block>();
            for (var b = 0; b < source.Length; b++)
            {
                var block = source[b];
                switch (block)
                {
                    case Paragraph paragraph when Drawings([paragraph]).Any():
                        foreach (var drawing in Drawings([paragraph]))
                        {
                            found.Add(drawing switch
                            {
                                Image image => image with { Floating = At(at.X, at.Y, ++next) },
                                PreservedInline { Shape: { } inner } preserved => preserved with { Shape = inner with { Floating = At(at.X, at.Y, ++next) } },
                                _ => drawing,
                            });
                        }

                        kept.Add(paragraph with { Inlines = [.. paragraph.Inlines.Where(i => AsShape(i) is null)] });
                        break;
                    case Table table when !tables:
                        moved[b] = found.Count;
                        found.Add(TableObject(table, page, ++next));
                        break;
                    case Table table:
                        kept.Add(table with { Rows = [.. table.Rows.Select(r => r with { Cells = [.. r.Cells.Select(c => Drawings(c.Blocks).Any() ? c with { Blocks = Clean(c.Blocks, tables: true) } : c)] })] });
                        break;
                    default:
                        kept.Add(block);
                        break;
                }
            }

            return kept.ToImmutable();
        }
    }

    private static Inline TableObject(Table table, PageSetup page, long order)
    {
        var width = table.Grid.Aggregate(default(Length), (sum, w) => sum + w);
        if (width.Emu <= 0 || width.Emu > page.Width.Emu)
        {
            width = page.Width * 0.8;
        }

        return Centered(Place(new Shape(width, Length.FromInches(0.4) * table.Rows.Length, [table]) { Line = null }), page, order);
    }

    /// <summary>El objeto en medio de la diapositiva, reducido si no cabe.</summary>
    private static Inline Centered(Inline inline, PageSetup page, long order)
    {
        var shape = AsShape(inline)!;
        var fit = shape.Children.IsEmpty && shape.Blocks.IsEmpty && shape.Width.Emu > 0 && shape.Height.Emu > 0
            ? Math.Min(1, Math.Min(page.Width.Emu / (double)shape.Width.Emu, page.Height.Emu / (double)shape.Height.Emu)) : 1;
        var (width, height) = (shape.Width * fit, shape.Height * fit);
        var placement = At(new Length((page.Width.Emu - width.Emu) / 2), new Length((page.Height.Emu - height.Emu) / 2), order);
        return inline switch
        {
            Image image => image with { Width = width, Height = height, Floating = placement },
            PreservedInline preserved => preserved with { Shape = shape with { Width = width, Height = height, Floating = placement } },
            _ => inline,
        };
    }

    private static Length Smaller(Length a, Length b) => a <= b ? a : b;

    /// <summary>Añade un objeto encima de los demás de la diapositiva; sin posición propia va en medio. Devuelve su número en el ancla.</summary>
    public static (Document Document, int Inline) AddObject(this Document document, int slide, Shape shape)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(shape);
        var anchor = (Paragraph)document.Blocks[slide];
        var order = document.ObjectsOf(slide).Select(o => o.Shape.Floating?.Order ?? 0).DefaultIfEmpty(0).Max() + 1;
        var placed = shape.Floating is { HorizontalFrame: AnchorFrame.Page, VerticalFrame: AnchorFrame.Page, OffsetX: { } x, OffsetY: { } y }
            ? Place(shape with { Floating = At(x, y, order) })
            : Centered(Place(shape), document.PageOf(slide), order);
        return (document.ReplaceBlock(slide, anchor with { Inlines = anchor.Inlines.Add(placed) }), anchor.Inlines.Length);
    }
}
