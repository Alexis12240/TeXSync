using System.Collections.Immutable;
using System.Text;

namespace TeXSync.Model;

/// <summary>
/// Ruta de un bloque dentro del documento: el índice en el cuerpo y, por cada tabla atravesada, fila, celda e
/// índice del bloque dentro de la celda. <c>[3]</c> es el cuarto bloque del cuerpo; <c>[3, 1, 0, 2]</c> es el
/// tercer bloque de la primera celda de la segunda fila de esa tabla. Se compara en orden de lectura.
/// </summary>
public sealed class BlockPath : IEquatable<BlockPath>, IComparable<BlockPath>
{
    private readonly ImmutableArray<int> _steps;

    public BlockPath(ImmutableArray<int> steps)
    {
        if (steps.IsDefaultOrEmpty || steps.Length % 3 != 1)
        {
            throw new ArgumentException("Una ruta tiene un índice de bloque y tres pasos (fila, celda, bloque) por tabla.", nameof(steps));
        }

        _steps = steps;
    }

    public static BlockPath Top(int index) => new([index]);

    public ImmutableArray<int> Steps => _steps;

    /// <summary>Índice del bloque dentro de su contenedor (el cuerpo o una celda).</summary>
    public int Index => _steps[^1];

    /// <summary>Misma ruta con otro índice dentro del mismo contenedor.</summary>
    public BlockPath WithIndex(int index) => new(_steps.SetItem(_steps.Length - 1, index));

    /// <summary>Verdadero si ambas rutas están en el mismo contenedor (el cuerpo o la misma celda).</summary>
    public bool SameContainer(BlockPath other) =>
        _steps.Length == other._steps.Length && _steps.AsSpan()[..^1].SequenceEqual(other._steps.AsSpan()[..^1]);

    public bool Equals(BlockPath? other) => other is not null && _steps.AsSpan().SequenceEqual(other._steps.AsSpan());

    public override bool Equals(object? obj) => Equals(obj as BlockPath);

    public override int GetHashCode()
    {
        var hash = default(HashCode);
        foreach (var step in _steps)
        {
            hash.Add(step);
        }

        return hash.ToHashCode();
    }

    public int CompareTo(BlockPath? other)
    {
        if (other is null)
        {
            return 1;
        }

        var common = Math.Min(_steps.Length, other._steps.Length);
        for (var i = 0; i < common; i++)
        {
            if (_steps[i] != other._steps[i])
            {
                return _steps[i].CompareTo(other._steps[i]);
            }
        }

        return _steps.Length.CompareTo(other._steps.Length);
    }

    public static bool operator ==(BlockPath? a, BlockPath? b) => a?.Equals(b) ?? b is null;

    public static bool operator !=(BlockPath? a, BlockPath? b) => !(a == b);

    public static bool operator <(BlockPath a, BlockPath b) => a.CompareTo(b) < 0;

    public static bool operator >(BlockPath a, BlockPath b) => a.CompareTo(b) > 0;

    public static bool operator <=(BlockPath a, BlockPath b) => a.CompareTo(b) <= 0;

    public static bool operator >=(BlockPath a, BlockPath b) => a.CompareTo(b) >= 0;

    public override string ToString() => "[" + string.Join(", ", _steps) + "]";
}

/// <summary>Punto del texto: un párrafo y un desplazamiento en caracteres dentro de su texto plano.</summary>
public readonly record struct TextPosition(BlockPath Paragraph, int Offset) : IComparable<TextPosition>
{
    public int CompareTo(TextPosition other)
    {
        var byPath = Paragraph.CompareTo(other.Paragraph);
        return byPath != 0 ? byPath : Offset.CompareTo(other.Offset);
    }

    public static bool operator <(TextPosition a, TextPosition b) => a.CompareTo(b) < 0;

    public static bool operator >(TextPosition a, TextPosition b) => a.CompareTo(b) > 0;

    public static bool operator <=(TextPosition a, TextPosition b) => a.CompareTo(b) <= 0;

    public static bool operator >=(TextPosition a, TextPosition b) => a.CompareTo(b) >= 0;
}

/// <summary>Formato que se activa o desactiva sobre una selección.</summary>
public enum FormatToggle
{
    Bold,
    Italic,
    Underline,
    Strike,
    Subscript,
    Superscript,
    SmallCaps,
}

/// <summary>
/// Ediciones del documento. Todas son puras: devuelven un documento nuevo que comparte los nodos sin cambios,
/// así deshacer es volver al documento anterior. Los fragmentos y párrafos partidos conservan el origen de
/// los originales para heredar su estilo y sus propiedades no modeladas al guardar.
/// </summary>
public static partial class Editing
{
    /// <summary>Bloque en una ruta.</summary>
    public static Block BlockAt(this Document document, BlockPath path) => Get(document.Blocks, path.Steps.AsSpan());

    /// <summary>Párrafo en una ruta.</summary>
    public static Paragraph ParagraphAt(this Document document, BlockPath path) => (Paragraph)document.BlockAt(path);

    /// <summary>Sustituye el bloque de una ruta.</summary>
    public static Document ReplaceAt(this Document document, BlockPath path, Block block) =>
        document.UpdateContainer(path, blocks => blocks.SetItem(path.Index, block));

    /// <summary>Bloques del contenedor (el cuerpo, una celda o el texto de una forma) de una ruta.</summary>
    public static ImmutableArray<Block> ContainerOf(this Document document, BlockPath path)
    {
        var blocks = document.Blocks;
        var steps = path.Steps.AsSpan();
        while (steps.Length > 1)
        {
            blocks = Inner(blocks[steps[0]], steps[1], steps[2]);
            steps = steps[3..];
        }

        return blocks;
    }

    /// <summary>
    /// Rutas de los párrafos de la misma historia que <paramref name="path"/>, en orden de lectura: los del texto
    /// de su forma si está en una (un cuadro de texto es una historia aparte, como en Word) o los del documento.
    /// </summary>
    public static IEnumerable<BlockPath> StoryParagraphs(this Document document, BlockPath path)
    {
        var story = document.StoryOf(path);
        if (story.IsEmpty)
        {
            return document.Paragraphs();
        }

        // La ruta de la historia sirve de ruta de un bloque ficticio dentro de ella: su contenedor es el texto de la forma.
        return Paragraphs(document.ContainerOf(new BlockPath(story.Add(0))), story);
    }

    /// <summary>
    /// Pasos de la ruta hasta el texto de la forma que la contiene (<c>[..., párrafo, elemento, hija]</c>), o vacío
    /// si está en el cuerpo del documento. Dos rutas son de la misma historia si coinciden.
    /// </summary>
    public static ImmutableArray<int> StoryOf(this Document document, BlockPath path)
    {
        var blocks = document.Blocks;
        var steps = path.Steps.AsSpan();
        var story = 0;
        for (var at = 0; steps.Length - at > 1; at += 3)
        {
            var container = blocks[steps[at]];
            blocks = Inner(container, steps[at + 1], steps[at + 2]);
            story = container is Paragraph ? at + 3 : story;
        }

        return [.. steps[..story]];
    }

    /// <summary>La forma en cuyo texto está una ruta; <c>null</c> si está en el cuerpo del documento.</summary>
    public static Shape? ShapeAround(this Document document, BlockPath path) =>
        document.StoryOf(path) is [.. var outside, var inline, var leaf] && document.ParagraphAt(new BlockPath([.. outside])).Inlines[inline] is PreservedInline { Shape: { } shape }
            ? leaf < 0 ? shape : shape.Leaves()[leaf] : null;

    /// <summary>Cambia la forma en cuyo texto está una ruta.</summary>
    public static Document ChangeShapeAround(this Document document, BlockPath path, Func<Shape, Shape> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (document.StoryOf(path) is not [.. var outside, var inline, var leaf])
        {
            return document;
        }

        var at = new BlockPath([.. outside]);
        var paragraph = document.ParagraphAt(at);
        var drawing = (PreservedInline)paragraph.Inlines[inline];
        var changed = leaf < 0 ? change(drawing.Shape!) : drawing.Shape!.WithLeaf(leaf, change);
        return Equals(changed, drawing.Shape) ? document : document.ReplaceAt(at, paragraph.ReplaceInline(inline, drawing with { Shape = changed }));
    }

    /// <summary>
    /// Bloques de dentro de un bloque: de una tabla, los de la celda (<paramref name="a"/> fila, <paramref name="b"/>
    /// celda); de un párrafo, los de la forma de su elemento <paramref name="a"/> (<paramref name="b"/> = -1) o de
    /// la forma suelta <paramref name="b"/> de su grupo (<see cref="Shape.Leaves"/>).
    /// </summary>
    private static ImmutableArray<Block> Inner(Block block, int a, int b) => block switch
    {
        Table table => table.Rows[a].Cells[b].Blocks,
        Paragraph { } paragraph when paragraph.Inlines[a] is PreservedInline { Shape: { } shape } => b < 0 ? shape.Blocks : shape.Leaves()[b].Blocks,
        _ => throw new ArgumentException("La ruta no entra en una celda ni en una forma.", nameof(block)),
    };

    private static Block WithInner(Block block, int a, int b, Func<ImmutableArray<Block>, ImmutableArray<Block>> update)
    {
        if (block is Table table)
        {
            var cell = table.Rows[a].Cells[b];
            return table.ReplaceCell(a, b, cell with { Blocks = update(cell.Blocks) });
        }

        var paragraph = (Paragraph)block;
        var preserved = (PreservedInline)paragraph.Inlines[a];
        var shape = preserved.Shape!;
        shape = b < 0 ? shape with { Blocks = update(shape.Blocks) } : shape.WithLeaf(b, leaf => leaf with { Blocks = update(leaf.Blocks) });
        return paragraph.ReplaceInline(a, preserved with { Shape = shape });
    }

    /// <summary>Rutas de todos los párrafos editables en orden de lectura, entrando en las tablas.</summary>
    public static IEnumerable<BlockPath> Paragraphs(this Document document) => Paragraphs(document.Blocks, []);

    /// <summary>Primera posición del documento (o <c>null</c> si no tiene párrafos editables).</summary>
    public static TextPosition? Start(this Document document) =>
        document.Paragraphs().FirstOrDefault() is { } first ? new TextPosition(first, 0) : null;

    /// <summary>Escribe <paramref name="text"/> en una posición; los saltos de línea crean párrafos nuevos.</summary>
    public static (Document Document, TextPosition Caret) InsertText(this Document document, TextPosition at, string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0)
            {
                (document, at) = document.SplitParagraph(at);
            }

            if (lines[i].Length > 0)
            {
                var paragraph = document.ParagraphAt(at.Paragraph);
                var (edited, offset) = Insert(paragraph, at.Offset, lines[i]);
                document = document.ReplaceAt(at.Paragraph, edited);
                at = at with { Offset = offset };
            }
        }

        return (document, at);
    }

    /// <summary>
    /// Inserta un elemento en línea (una imagen) en una posición. Si cae dentro de un fragmento de texto lo parte,
    /// y el elemento queda en su mismo envoltorio (dentro del hipervínculo o del control, por ejemplo).
    /// El cursor queda justo después del elemento.
    /// </summary>
    public static (Document Document, TextPosition Caret) InsertInline(this Document document, TextPosition at, Inline inline)
    {
        var paragraph = document.ParagraphAt(at.Paragraph);
        var inlines = paragraph.Inlines;
        var position = 0;
        var index = inlines.Length;
        for (var i = 0; i < inlines.Length; i++)
        {
            var length = inlines[i].PlainText.Length;
            if (at.Offset < position + length || (at.Offset == position && length > 0))
            {
                if (inlines[i] is TextRun run && at.Offset > position)
                {
                    var cut = at.Offset - position;
                    inlines = inlines.SetItem(i, run with { Text = run.Text[..cut] })
                        .Insert(i + 1, run with { Text = run.Text[cut..] });
                    inline = inline with { Wrapper = run.Wrapper };
                    index = i + 1;
                }
                else
                {
                    index = i;
                }

                break;
            }

            position += length;
        }

        var edited = paragraph with { Inlines = inlines.Insert(index, inline) };
        return (document.ReplaceAt(at.Paragraph, edited), at with { Offset = at.Offset + inline.PlainText.Length });
    }

    /// <summary>Parte un párrafo en dos (tecla Intro); el nuevo hereda estilo y formato.</summary>
    public static (Document Document, TextPosition Caret) SplitParagraph(this Document document, TextPosition at)
    {
        var (left, right) = Split(document.ParagraphAt(at.Paragraph), at.Offset);
        var path = at.Paragraph;
        document = document.UpdateContainer(path, blocks => blocks.SetItem(path.Index, left).Insert(path.Index + 1, right));
        return (document, new TextPosition(path.WithIndex(path.Index + 1), 0));
    }

    /// <summary>
    /// Salto de sección en el cursor, como Disposición › Saltos: parte el párrafo y el de la izquierda cierra una
    /// sección nueva con la página y los encabezados de la actual. La parte de la derecha sigue en la sección
    /// actual, que pasa a empezar según <paramref name="start"/>. Dentro de una tabla no hace nada.
    /// </summary>
    public static (Document Document, TextPosition Caret) InsertSectionBreak(this Document document, TextPosition at, SectionStart start)
    {
        if (at.Paragraph.Steps.Length != 1)
        {
            return (document, at);
        }

        var (split, caret) = document.SplitParagraph(at);
        var index = at.Paragraph.Index;
        var end = index + 1;
        while (end < split.Blocks.Length && split.Blocks[end] is not Paragraph { Section: not null })
        {
            end++;
        }

        Section created;
        if (end < split.Blocks.Length)
        {
            var closing = (Paragraph)split.Blocks[end];
            var current = closing.Section!;
            created = new Section(current.Page, current.Headers, current.Start);
            split = split.ReplaceBlock(end, closing with { Section = current with { Start = start } });
        }
        else
        {
            created = new Section(split.Page, split.Headers, split.LastSectionStart);
            split = split with { LastSectionStart = start };
        }

        var left = (Paragraph)split.Blocks[index];
        return (split.ReplaceBlock(index, left with { Section = created }), caret);
    }

    /// <summary>
    /// Borra el texto entre dos posiciones del mismo contenedor. Si abarca varios párrafos, el primero y el último
    /// se unen y los bloques intermedios desaparecen.
    /// </summary>
    public static (Document Document, TextPosition Caret) Delete(this Document document, TextPosition from, TextPosition to)
    {
        if (from > to)
        {
            (from, to) = (to, from);
        }

        if (!from.Paragraph.SameContainer(to.Paragraph))
        {
            throw new ArgumentException("Solo se borra dentro del mismo contenedor (el cuerpo o una celda).", nameof(to));
        }

        if (from.Paragraph == to.Paragraph)
        {
            var paragraph = document.ParagraphAt(from.Paragraph);
            return (document.ReplaceAt(from.Paragraph, DeleteRange(paragraph, from.Offset, to.Offset)), from);
        }

        var first = DeleteRange(document.ParagraphAt(from.Paragraph), from.Offset, int.MaxValue);
        var last = document.BlockAt(to.Paragraph) is Paragraph end ? DeleteRange(end, 0, to.Offset) : null;
        // La marca de párrafo que queda es la del último: su salto de sección pasa al párrafo unido.
        var merged = last is null ? first : first with { Inlines = first.Inlines.AddRange(last.Inlines), Section = last.Section };
        var (a, b) = (from.Paragraph.Index, to.Paragraph.Index);
        document = document.UpdateContainer(from.Paragraph, blocks => blocks.RemoveRange(a + 1, b - a).SetItem(a, merged));
        return (document, from);
    }

    /// <summary>Borra hacia atrás (Retroceso): un carácter o, al principio de un párrafo, lo une con el anterior.</summary>
    public static (Document Document, TextPosition Caret) Backspace(this Document document, TextPosition at)
    {
        if (at.Offset > 0)
        {
            return document.Delete(at with { Offset = TextElements.Erased(document.ParagraphAt(at.Paragraph).PlainText, at.Offset) }, at);
        }

        if (at.Paragraph.Index == 0 || document.ContainerOf(at.Paragraph)[at.Paragraph.Index - 1] is not Paragraph previous)
        {
            return (document, at);
        }

        var start = new TextPosition(at.Paragraph.WithIndex(at.Paragraph.Index - 1), previous.PlainText.Length);
        return document.Delete(start, at);
    }

    /// <summary>Borra hacia delante (Supr): un carácter o, al final de un párrafo, lo une con el siguiente.</summary>
    public static (Document Document, TextPosition Caret) DeleteForward(this Document document, TextPosition at)
    {
        var text = document.ParagraphAt(at.Paragraph).PlainText;
        if (at.Offset < text.Length)
        {
            return document.Delete(at, at with { Offset = TextElements.After(text, at.Offset) });
        }

        var container = document.ContainerOf(at.Paragraph);
        var next = at.Paragraph.Index + 1;
        return next < container.Length && container[next] is Paragraph
            ? document.Delete(at, new TextPosition(at.Paragraph.WithIndex(next), 0))
            : (document, at);
    }

    /// <summary>
    /// Activa un formato en el texto entre dos posiciones del mismo contenedor o, si todo el texto ya lo tenía,
    /// lo desactiva.
    /// </summary>
    public static Document ToggleFormat(this Document document, TextPosition from, TextPosition to, FormatToggle format)
    {
        if (from > to)
        {
            (from, to) = (to, from);
        }

        if (from == to || !from.Paragraph.SameContainer(to.Paragraph))
        {
            return document;
        }

        var spans = new List<(BlockPath Path, int Start, int End)>();
        for (var i = from.Paragraph.Index; i <= to.Paragraph.Index; i++)
        {
            var path = from.Paragraph.WithIndex(i);
            if (document.BlockAt(path) is Paragraph paragraph)
            {
                spans.Add((path, i == from.Paragraph.Index ? from.Offset : 0, i == to.Paragraph.Index ? to.Offset : paragraph.PlainText.Length));
            }
        }

        var allSet = spans.All(s => RunsIn(document.ParagraphAt(s.Path), s.Start, s.End).All(r => Has(r.Format, format)));
        foreach (var (path, start, end) in spans)
        {
            document = document.ReplaceAt(path, Restyle(document.ParagraphAt(path), start, end, f => Set(f, format, !allSet)));
        }

        return document;
    }

    /// <summary>Aplica un tipo de letra al texto entre dos posiciones del mismo contenedor.</summary>
    public static Document SetFont(this Document document, TextPosition from, TextPosition to, string font) =>
        document.Restyle(from, to, f => f with { Font = font });

    /// <summary>Da al texto entre dos posiciones un formato completo (el texto recién escrito con un formato pendiente).</summary>
    public static Document SetFormat(this Document document, TextPosition from, TextPosition to, RunFormat format) =>
        document.Restyle(from, to, _ => format);

    /// <summary>Aplica un tamaño de letra, en puntos, al texto entre dos posiciones del mismo contenedor.</summary>
    public static Document SetSize(this Document document, TextPosition from, TextPosition to, double points) =>
        document.Restyle(from, to, f => f with { Size = Math.Clamp(points, 1, 1638) });

    /// <summary>Da color al texto entre dos posiciones; <c>null</c> vuelve al automático.</summary>
    /// <param name="color">RGB hexadecimal (<c>C00000</c>).</param>
    public static Document SetColor(this Document document, TextPosition from, TextPosition to, string? color) =>
        document.Restyle(from, to, f => f with { Color = color });

    /// <summary>Contorno de las letras entre dos posiciones (WordArt); <c>null</c> lo quita.</summary>
    public static Document SetOutline(this Document document, TextPosition from, TextPosition to, string? color) =>
        document.Restyle(from, to, f => f with { Outline = color });

    /// <summary>Relleno degradado de las letras entre dos posiciones, de su color a <paramref name="color"/>; <c>null</c> lo quita.</summary>
    public static Document SetGradient(this Document document, TextPosition from, TextPosition to, string? color) =>
        document.Restyle(from, to, f => f with { Gradient = color });

    /// <summary>Activa o quita un efecto de texto (sombra, reflejo o bisel) entre dos posiciones.</summary>
    public static Document SetTextEffect(this Document document, TextPosition from, TextPosition to, TextEffects effect, bool on) =>
        document.Restyle(from, to, f => f with { Effects = on ? f.Effects | effect : f.Effects & ~effect });

    /// <summary>Iluminado alrededor de las letras entre dos posiciones; <c>null</c> lo quita.</summary>
    public static Document SetGlow(this Document document, TextPosition from, TextPosition to, string? color) =>
        document.Restyle(from, to, f => f with { Glow = color });

    /// <summary>
    /// Borrar todo el formato, como en Word: el texto entre dos posiciones pierde su formato directo y sus párrafos
    /// vuelven al estilo Normal, sin alineación ni sangrías propias. Las listas se conservan.
    /// </summary>
    public static Document ClearFormatting(this Document document, TextPosition from, TextPosition to) =>
        document.Restyle(from, to, _ => default).ChangeParagraphs(from, to, paragraph =>
            paragraph with { StyleId = null, Alignment = null, Format = ParagraphFormat.None });

    /// <summary>Resalta el texto entre dos posiciones; <c>null</c> quita el resaltado.</summary>
    /// <param name="highlight">RGB hexadecimal (<c>FFFF00</c>).</param>
    public static Document SetHighlight(this Document document, TextPosition from, TextPosition to, string? highlight) =>
        document.Restyle(from, to, f => f with { Highlight = highlight });

    /// <summary>Aplica un estilo a los párrafos entre dos posiciones del mismo contenedor (basta con el cursor en uno).</summary>
    public static Document SetStyle(this Document document, TextPosition from, TextPosition to, string? styleId) =>
        document.ChangeParagraphs(from, to, paragraph => paragraph with { StyleId = styleId });

    /// <summary>Alinea los párrafos entre dos posiciones del mismo contenedor (basta con que el cursor esté en uno).</summary>
    public static Document SetAlignment(this Document document, TextPosition from, TextPosition to, ParagraphAlignment alignment) =>
        document.ChangeParagraphs(from, to, paragraph => paragraph with { Alignment = alignment });

    /// <summary>
    /// Botones Viñetas y Numeración: si el primer párrafo ya está en una lista de esa clase, la quita de todos;
    /// si no, los pone en una. La numeración sigue la de una lista igual justo encima; si no la hay, empieza
    /// una nueva en 1. Las viñetas reutilizan una lista de viñetas del documento.
    /// </summary>
    public static Document ToggleList(this Document document, TextPosition from, TextPosition to, bool numbered)
    {
        var styles = document.Styles;
        var start = from.CompareTo(to) <= 0 ? from : to;
        bool Same(ListItem? item) => item is { } i && styles.Lists.GetValueOrDefault(i.List) is { } list && list.IsNumbered(i.Level) == numbered;
        if (Same(styles.ListOf(document.ParagraphAt(start.Paragraph))))
        {
            return document.RemoveList(from, to);
        }

        var path = start.Paragraph;
        int? id = path.Index > 0 && document.ContainerOf(path)[path.Index - 1] is Paragraph above && Same(styles.ListOf(above))
            ? styles.ListOf(above)!.Value.List
            : null;
        if (id is null && !numbered)
        {
            id = styles.Lists.Where(l => !l.Value.IsNumbered(0)).Select(l => (int?)l.Key).Min();
        }

        if (id is not { } chosen)
        {
            chosen = styles.Lists.IsEmpty ? 1 : styles.Lists.Keys.Max() + 1;
            document = document with { Styles = styles with { Lists = styles.Lists.SetItem(chosen, ListDefinition.Default(numbered, -chosen)) } };
        }

        return document.ChangeParagraphs(from, to, p => p with { List = new ListItem(chosen, styles.ListOf(p)?.Level ?? 0) });
    }

    /// <summary>Saca de su lista los párrafos entre dos posiciones (también si la lista viene de su estilo).</summary>
    public static Document RemoveList(this Document document, TextPosition from, TextPosition to) =>
        document.ChangeParagraphs(from, to, p => p with { List = document.Styles.Resolve(p.StyleId).List is null ? null : ListItem.None });

    /// <summary>Sube o baja de nivel los elementos de lista entre dos posiciones (Tab y Mayús+Tab en Word).</summary>
    public static Document ChangeListLevel(this Document document, TextPosition from, TextPosition to, int delta) =>
        document.ChangeParagraphs(from, to, p => document.Styles.ListOf(p) is { } item ? p with { List = item with { Level = Math.Clamp(item.Level + delta, 0, 8) } } : p);

    /// <summary>
    /// Cambia el espaciado o la sangría directos de los párrafos entre dos posiciones. <paramref name="change"/>
    /// recibe el formato efectivo de cada párrafo (estilo y directo) y su formato directo actual.
    /// </summary>
    public static Document FormatParagraphs(this Document document, TextPosition from, TextPosition to, Func<ParagraphStyle, ParagraphFormat, ParagraphFormat> change) =>
        document.ChangeParagraphs(from, to, paragraph => paragraph with { Format = change(document.Styles.Resolve(paragraph), paragraph.Format) });

    /// <summary>
    /// Cambia la página (márgenes, orientación, tamaño) de las secciones que abarca la selección, o de la del
    /// cursor, como los menús de Disposición de Word.
    /// </summary>
    public static Document SetPage(this Document document, TextPosition from, TextPosition to, Func<PageSetup, PageSetup> change)
    {
        var first = Math.Min(from.Paragraph.Steps[0], to.Paragraph.Steps[0]);
        var last = Math.Max(from.Paragraph.Steps[0], to.Paragraph.Steps[0]);
        var blocks = document.Blocks.ToBuilder();
        var start = 0;
        for (var i = 0; i < blocks.Count; i++)
        {
            if (blocks[i] is Paragraph { Section: { } section } paragraph)
            {
                if (start <= last && i >= first)
                {
                    blocks[i] = paragraph with { Section = section with { Page = change(section.Page ?? PageSetup.Default) } };
                }

                start = i + 1;
            }
        }

        var result = document with { Blocks = blocks.ToImmutable() };
        return start <= last ? result with { Page = change(document.Page ?? PageSetup.Default) } : result;
    }

    private static Document ChangeParagraphs(this Document document, TextPosition from, TextPosition to, Func<Paragraph, Paragraph> change)
    {
        foreach (var path in ParagraphsBetween(document, from, to))
        {
            document = document.ReplaceAt(path, change((Paragraph)document.BlockAt(path)));
        }

        return document;
    }

    /// <summary>Párrafos de la selección (o el del cursor), si están en el mismo contenedor.</summary>
    public static IEnumerable<Paragraph> SelectedParagraphs(this Document document, TextPosition from, TextPosition to) =>
        ParagraphsBetween(document, from, to).Select(path => (Paragraph)document.BlockAt(path));

    private static List<BlockPath> ParagraphsBetween(Document document, TextPosition from, TextPosition to)
    {
        if (from > to)
        {
            (from, to) = (to, from);
        }

        var paths = new List<BlockPath>();
        if (from.Paragraph.SameContainer(to.Paragraph))
        {
            for (var i = from.Paragraph.Index; i <= to.Paragraph.Index; i++)
            {
                var path = from.Paragraph.WithIndex(i);
                if (document.BlockAt(path) is Paragraph)
                {
                    paths.Add(path);
                }
            }
        }

        return paths;
    }

    /// <summary>Formato del texto en una posición: el del carácter anterior, como en Word (al principio, el del primero).</summary>
    public static RunFormat FormatAt(this Document document, TextPosition at)
    {
        var target = Math.Max(at.Offset - 1, 0);
        var position = 0;
        RunFormat? last = null;
        foreach (var inline in document.ParagraphAt(at.Paragraph).Inlines)
        {
            var length = inline.PlainText.Length;
            if (inline is TextRun run)
            {
                last = run.Format;
                if (target < position + length)
                {
                    break;
                }
            }

            position += length;
        }

        return last ?? default;
    }

    /// <summary>Cambia el formato del texto entre dos posiciones, párrafo a párrafo.</summary>
    private static Document Restyle(this Document document, TextPosition from, TextPosition to, Func<RunFormat, RunFormat> change)
    {
        if (from > to)
        {
            (from, to) = (to, from);
        }

        if (from == to || !from.Paragraph.SameContainer(to.Paragraph))
        {
            return document;
        }

        for (var i = from.Paragraph.Index; i <= to.Paragraph.Index; i++)
        {
            var path = from.Paragraph.WithIndex(i);
            if (document.BlockAt(path) is Paragraph paragraph)
            {
                var (start, end) = (i == from.Paragraph.Index ? from.Offset : 0, i == to.Paragraph.Index ? to.Offset : paragraph.PlainText.Length);
                document = document.ReplaceAt(path, Restyle(paragraph, start, end, change));
            }
        }

        return document;
    }

    /// <summary>Texto plano entre dos posiciones del mismo contenedor, con un salto de línea entre párrafos.</summary>
    public static string TextBetween(this Document document, TextPosition from, TextPosition to)
    {
        if (from > to)
        {
            (from, to) = (to, from);
        }

        if (!from.Paragraph.SameContainer(to.Paragraph))
        {
            return string.Empty;
        }

        var text = new StringBuilder();
        for (var i = from.Paragraph.Index; i <= to.Paragraph.Index; i++)
        {
            var plain = document.BlockAt(from.Paragraph.WithIndex(i)).PlainText;
            var start = i == from.Paragraph.Index ? Math.Min(from.Offset, plain.Length) : 0;
            var end = i == to.Paragraph.Index ? Math.Min(to.Offset, plain.Length) : plain.Length;
            text.Append(plain, start, Math.Max(end - start, 0));
            if (i < to.Paragraph.Index)
            {
                text.Append('\n');
            }
        }

        return text.ToString();
    }

    private static Block Get(ImmutableArray<Block> blocks, ReadOnlySpan<int> steps) =>
        steps.Length == 1 ? blocks[steps[0]] : Get(Inner(blocks[steps[0]], steps[1], steps[2]), steps[3..]);

    private static Document UpdateContainer(this Document document, BlockPath path, Func<ImmutableArray<Block>, ImmutableArray<Block>> update) =>
        document with { Blocks = Update(document.Blocks, path.Steps.AsSpan()[..^1], update) };

    private static ImmutableArray<Block> Update(ImmutableArray<Block> blocks, ReadOnlySpan<int> container, Func<ImmutableArray<Block>, ImmutableArray<Block>> update)
    {
        if (container.IsEmpty)
        {
            return update(blocks);
        }

        var rest = container[3..].ToArray();
        return blocks.SetItem(container[0], WithInner(blocks[container[0]], container[1], container[2], inner => Update(inner, rest, update)));
    }

    private static IEnumerable<BlockPath> Paragraphs(ImmutableArray<Block> blocks, ImmutableArray<int> prefix, Func<Block, bool>? only = null)
    {
        for (var i = 0; i < blocks.Length; i++)
        {
            if (only?.Invoke(blocks[i]) == false)
            {
                continue;
            }

            switch (blocks[i])
            {
                case Paragraph:
                    yield return new BlockPath(prefix.Add(i));
                    break;
                case Table table:
                    for (var r = 0; r < table.Rows.Length; r++)
                    {
                        for (var c = 0; c < table.Rows[r].Cells.Length; c++)
                        {
                            foreach (var path in Paragraphs(table.Rows[r].Cells[c].Blocks, [.. prefix, i, r, c]))
                            {
                                yield return path;
                            }
                        }
                    }

                    break;
            }
        }
    }

    /// <summary>Inserta texto en el fragmento que contiene la posición, o en uno nuevo con el formato del anterior.</summary>
    private static (Paragraph Paragraph, int Offset) Insert(Paragraph paragraph, int offset, string text)
    {
        var position = 0;
        var insertAt = paragraph.Inlines.Length;
        TextRun? previous = null;
        for (var i = 0; i < paragraph.Inlines.Length; i++)
        {
            var inline = paragraph.Inlines[i];
            var length = inline.PlainText.Length;
            // En los bordes de un campo (el número de página) se escribe fuera de él, como en Word.
            if (inline is TextRun run && offset >= position && offset <= position + length
                && (run.Field is null || (offset > position && offset < position + length)))
            {
                return (paragraph.ReplaceInline(i, run with { Text = run.Text.Insert(offset - position, text) }), offset + text.Length);
            }

            if (length > 0 && offset < position + length)
            {
                // Antes de un elemento conservado con texto o, si la posición cae dentro, justo después.
                (insertAt, offset) = offset > position ? (i + 1, position + length) : (i, offset);
                break;
            }

            previous = inline as TextRun ?? previous;
            position += length;
            insertAt = i + 1;
        }

        // El fragmento nuevo copia el anterior (o el primero del párrafo) para heredar su formato.
        var template = previous ?? paragraph.Inlines.OfType<TextRun>().FirstOrDefault();
        var created = template is null ? new TextRun(text) : template with { Text = text, Field = null };
        return (paragraph with { Inlines = paragraph.Inlines.Insert(insertAt, created) }, offset + text.Length);
    }

    private static (Paragraph Left, Paragraph Right) Split(Paragraph paragraph, int offset)
    {
        var left = ImmutableArray.CreateBuilder<Inline>();
        var right = ImmutableArray.CreateBuilder<Inline>();
        var position = 0;
        foreach (var inline in paragraph.Inlines)
        {
            var length = inline.PlainText.Length;
            if (position + length < offset || (position + length == offset && offset > 0))
            {
                left.Add(inline);
            }
            else if (position >= offset)
            {
                right.Add(inline);
            }
            else if (inline is TextRun run)
            {
                var cut = offset - position;
                left.Add(run with { Text = run.Text[..cut] });
                right.Add(run with { Text = run.Text[cut..] });
            }
            else
            {
                left.Add(inline); // Un elemento conservado no se parte.
            }

            position += length;
        }

        // Una mitad sin texto conserva un fragmento vacío con el formato vecino, para escribir con él.
        if (!left.OfType<TextRun>().Any() && right.OfType<TextRun>().FirstOrDefault() is { } firstRight)
        {
            left.Add(firstRight with { Text = string.Empty });
        }

        if (!right.OfType<TextRun>().Any() && left.OfType<TextRun>().LastOrDefault() is { } lastLeft)
        {
            right.Insert(0, lastLeft with { Text = string.Empty });
        }

        // El salto de sección y la revisión del final van en la marca de párrafo, que queda en la segunda mitad.
        return (paragraph with { Inlines = left.ToImmutable(), Section = null, MarkRevision = null }, paragraph with { Inlines = right.ToImmutable() });
    }

    private static Paragraph DeleteRange(Paragraph paragraph, int start, int end)
    {
        var inlines = ImmutableArray.CreateBuilder<Inline>();
        var position = 0;
        TextRun? emptied = null;
        foreach (var inline in paragraph.Inlines)
        {
            var length = inline.PlainText.Length;
            var (from, to) = (Math.Max(start, position), Math.Min(end, position + length));
            if (to <= from)
            {
                inlines.Add(inline); // No se toca (incluye marcas y fotos sin texto en los bordes).
            }
            else if (inline is TextRun run)
            {
                var text = run.Text.Remove(from - position, to - from);
                if (text.Length > 0)
                {
                    inlines.Add(run with { Text = text });
                }
                else
                {
                    emptied ??= run with { Text = string.Empty };
                }
            }

            // Un elemento conservado que se solapa con lo borrado desaparece entero.
            position += length;
        }

        if (emptied is not null && !inlines.OfType<TextRun>().Any())
        {
            inlines.Add(emptied);
        }

        return paragraph with { Inlines = inlines.ToImmutable() };
    }

    private static IEnumerable<TextRun> RunsIn(Paragraph paragraph, int start, int end)
    {
        var position = 0;
        foreach (var inline in paragraph.Inlines)
        {
            var length = inline.PlainText.Length;
            if (inline is TextRun run && position < end && position + length > start)
            {
                yield return run;
            }

            position += length;
        }
    }

    /// <summary>Aplica un cambio de formato al texto entre dos desplazamientos, partiendo los fragmentos de los bordes.</summary>
    private static Paragraph Restyle(Paragraph paragraph, int start, int end, Func<RunFormat, RunFormat> change) =>
        Rewrite(paragraph, start, end, inline => inline is TextRun run ? run with { Format = change(run.Format) } : inline);

    /// <summary>
    /// Cambia los elementos entre dos desplazamientos, partiendo los fragmentos de texto de los bordes. Un elemento con
    /// texto que no es un fragmento cuenta si cae entero dentro; uno sin texto, si queda estrictamente dentro. Si
    /// <paramref name="change"/> devuelve <c>null</c>, el elemento se quita.
    /// </summary>
    private static Paragraph Rewrite(Paragraph paragraph, int start, int end, Func<Inline, Inline?> change)
    {
        var inlines = ImmutableArray.CreateBuilder<Inline>();
        var position = 0;
        foreach (var inline in paragraph.Inlines)
        {
            var length = inline.PlainText.Length;
            if (inline is not TextRun run)
            {
                var inside = length > 0 ? position >= start && position + length <= end : position > start && position < end;
                if ((inside ? change(inline) : inline) is { } kept)
                {
                    inlines.Add(kept);
                }
            }
            else if (position >= end || position + length <= start)
            {
                inlines.Add(inline);
            }
            else
            {
                var (from, to) = (Math.Max(start, position) - position, Math.Min(end, position + length) - position);
                if (from > 0)
                {
                    inlines.Add(run with { Text = run.Text[..from] });
                }

                if (change(run with { Text = run.Text[from..to] }) is { } changed)
                {
                    inlines.Add(changed);
                }
                if (to < length)
                {
                    inlines.Add(run with { Text = run.Text[to..] });
                }
            }

            position += length;
        }

        return paragraph with { Inlines = inlines.ToImmutable() };
    }

    /// <summary>Verdadero si el formato tiene activado ese atributo.</summary>
    public static bool Has(this RunFormat format, FormatToggle toggle) => toggle switch
    {
        FormatToggle.Bold => format.Bold,
        FormatToggle.Italic => format.Italic,
        FormatToggle.Underline => format.Underline,
        FormatToggle.Strike => format.Strike,
        FormatToggle.Subscript => format.Script == ScriptPosition.Subscript,
        FormatToggle.SmallCaps => format.SmallCaps,
        _ => format.Script == ScriptPosition.Superscript,
    };

    /// <summary>El formato con ese atributo activado o desactivado. Subíndice y superíndice se excluyen entre sí.</summary>
    public static RunFormat Set(this RunFormat format, FormatToggle toggle, bool value) => toggle switch
    {
        FormatToggle.Bold => format with { Bold = value, Off = format.Off & ~RunToggles.Bold },
        FormatToggle.Italic => format with { Italic = value, Off = format.Off & ~RunToggles.Italic },
        FormatToggle.Underline => format with { Underline = value, Off = format.Off & ~RunToggles.Underline },
        FormatToggle.Strike => format with { Strike = value, Off = format.Off & ~RunToggles.Strike },
        FormatToggle.Subscript => format with { Script = value ? ScriptPosition.Subscript : ScriptPosition.Normal },
        FormatToggle.SmallCaps => format with { SmallCaps = value, Off = format.Off & ~RunToggles.SmallCaps },
        _ => format with { Script = value ? ScriptPosition.Superscript : ScriptPosition.Normal },
    };
}
