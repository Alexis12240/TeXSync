using System.Collections.Immutable;
using System.Globalization;

namespace TeXSync.Model;

/// <summary>
/// Calcula los campos del documento, como LaTeX al compilar: números de figuras, tablas y ecuaciones, referencias a
/// ellos y el índice.
/// </summary>
public static partial class Fields
{
    /// <summary>Estilo del título de un índice, que no es una de sus entradas.</summary>
    public const string ContentsHeading = "TOCHeading";

    internal static bool IsContentsHeading(StyleSheet styles, Paragraph paragraph) =>
        paragraph.StyleId is { } id && (id == ContentsHeading || (styles.Paragraphs.TryGetValue(id, out var style) && string.Equals(style.Name, "TOC Heading", StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// El estilo integrado de un nombre: Word traduce los identificadores (<c>TDC1</c> es «toc 1»), pero no los nombres. Si el
    /// documento no lo tiene, el identificador que usa Word en inglés.
    /// </summary>
    private static string BuiltIn(StyleSheet styles, string name, string id) =>
        styles.Paragraphs.ContainsKey(id) ? id : styles.Paragraphs.Values.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))?.Id ?? id;

    /// <summary>Nombre del marcador de un título del índice: el que pone Word, con su posición.</summary>
    public static string ContentsMark(int heading) => "_Toc" + (heading + 1).ToString("00000000", CultureInfo.InvariantCulture);

    /// <summary>
    /// Devuelve el documento con sus campos al día y cómo pasar a él una posición del anterior; el mismo documento si
    /// nada cambió.
    /// </summary>
    /// <param name="pageOf">Número de página de un bloque del cuerpo como se ve en ella (con su formato), si ya está maquetado; si no, se quedan los números de página que hubiera.</param>
    /// <param name="contentsOnly">
    /// Solo los índices, como Actualizar tabla de Word: los demás campos de un documento de Word se quedan como los dejó él.
    /// </param>
    public static (Document Document, Func<TextPosition, TextPosition> Map) Update(Document document, Func<int, string?>? pageOf = null, bool contentsOnly = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        var index = new ReferenceIndex(document, live: true);
        var blocks = ImmutableArray.CreateBuilder<Block>(document.Blocks.Length);
        var moved = new List<(int From, int To, int Start)>(); // Tramos [From, To) que ahora empiezan en Start.
        var shifts = new Dictionary<int, Paragraph>();
        var changed = false;
        for (var b = 0; b < document.Blocks.Length; b++)
        {
            if (document.Blocks[b].Field is { } field && FieldCode.Parse(field) is { IsList: true } code)
            {
                // Dos índices iguales seguidos son dos: cada uno empieza en su título.
                var end = b + 1;
                while (end < document.Blocks.Length && document.Blocks[end].Field == field && !(document.Blocks[end] is Paragraph next && IsContentsHeading(document.Styles, next)))
                {
                    end++;
                }

                var old = document.Blocks.AsSpan(b, end - b).ToArray().ToList();
                var start = blocks.Count;
                if (old[0] is Paragraph heading && IsContentsHeading(document.Styles, heading))
                {
                    blocks.Add(heading);
                    old.RemoveAt(0);
                }

                var entries = code.Name == FieldCode.Index ? IndexEntries(document, code, field, old, pageOf) : Entries(document, index, code, field, old, pageOf);
                if (entries.Count > 0 && old.Count > 0 && old[^1] is Paragraph { Section: { } section } && entries[^1] is Paragraph { Section: null } last)
                {
                    entries[^1] = last with { Section = section }; // La sección que acababa en el índice sigue acabando en él.
                }

                changed |= entries.Count != old.Count || entries.Where((e, i) => !ReferenceEquals(e, old[i])).Any();
                blocks.AddRange(entries);
                moved.Add((b, end, start));
                b = end - 1;
                continue;
            }

            var updated = contentsOnly ? document.Blocks[b] : Update(document.Blocks[b], index, pageOf);
            if (!ReferenceEquals(updated, document.Blocks[b]))
            {
                changed = true;
                if (updated is Paragraph)
                {
                    shifts[b] = (Paragraph)document.Blocks[b];
                }
            }

            moved.Add((b, b + 1, blocks.Count));
            blocks.Add(updated);
        }

        if (!changed)
        {
            return (document, p => p);
        }

        if (blocks.Count == 0)
        {
            blocks.Add(new Paragraph(null, [])); // Solo había un índice sin título ni entradas.
        }

        var result = document with { Blocks = blocks.ToImmutable() };
        return (result, position =>
        {
            var top = position.Paragraph.Steps[0];
            var (from, _, start) = moved.Find(m => top >= m.From && top < m.To);
            var to = Math.Min(start + top - from, result.Blocks.Length - 1);
            var offset = position.Offset;
            if (position.Paragraph.Steps.Length == 1 && shifts.TryGetValue(top, out var before) && result.Blocks[to] is Paragraph after)
            {
                offset = Shift(before, after, offset);
            }

            return new TextPosition(new BlockPath([to, .. position.Paragraph.Steps.Skip(1)]), offset);
        });
    }

    /// <summary>Un desplazamiento del párrafo tras cambiar el largo de sus números.</summary>
    private static int Shift(Paragraph before, Paragraph after, int offset)
    {
        var (position, shift) = (0, 0);
        for (var i = 0; i < before.Inlines.Length && i < after.Inlines.Length; i++)
        {
            position += before.Inlines[i].PlainText.Length;
            if (position > offset)
            {
                break;
            }

            shift += after.Inlines[i].PlainText.Length - before.Inlines[i].PlainText.Length;
        }

        return Math.Max(0, offset + shift);
    }

    private static Block Update(Block block, ReferenceIndex index, Func<int, string?>? pageOf)
    {
        switch (block)
        {
            case Paragraph paragraph:
                ImmutableArray<Inline>.Builder? inlines = null;
                for (var i = 0; i < paragraph.Inlines.Length; i++)
                {
                    var updated = Update(paragraph.Inlines[i], i > 0 ? paragraph.Inlines[i - 1] : null, index, pageOf);
                    if (!ReferenceEquals(updated, paragraph.Inlines[i]))
                    {
                        inlines ??= paragraph.Inlines.ToBuilder();
                        inlines[i] = updated;
                    }
                }

                return inlines is null ? paragraph : paragraph with { Inlines = inlines.ToImmutable() };

            case Table table:
                for (var r = 0; r < table.Rows.Length; r++)
                {
                    for (var c = 0; c < table.Rows[r].Cells.Length; c++)
                    {
                        for (var b = 0; b < table.Rows[r].Cells[c].Blocks.Length; b++)
                        {
                            var cell = table.Rows[r].Cells[c];
                            var updated = Update(cell.Blocks[b], index, pageOf);
                            if (!ReferenceEquals(updated, cell.Blocks[b]))
                            {
                                table = table.ReplaceRow(r, table.Rows[r].ReplaceCell(c, cell with { Blocks = cell.Blocks.SetItem(b, updated) }));
                            }
                        }
                    }
                }

                return table;

            default:
                return block;
        }
    }

    private static Inline Update(Inline inline, Inline? previous, ReferenceIndex index, Func<int, string?>? pageOf)
    {
        if (inline is Equation { Numbers.IsEmpty: false } equation)
        {
            var numbers = equation.Numbers;
            for (var i = 0; i < numbers.Length; i++)
            {
                if (numbers[i] is { Automatic: true } number && index.Counted.Dequeue() is var text && text != number.Text)
                {
                    numbers = numbers.SetItem(i, number with { Text = text });
                }
            }

            return numbers == equation.Numbers ? equation : equation with { Numbers = numbers };
        }

        if (inline is Note note)
        {
            var blocks = note.Blocks;
            for (var b = 0; b < blocks.Length; b++)
            {
                for (var i = 0; blocks[b] is Paragraph paragraph && i < paragraph.Inlines.Length; i++)
                {
                    // Solo las referencias: los números de una nota no cuentan con los del texto.
                    var own = paragraph.Inlines[i];
                    if (own.Field is { } field && FieldCode.Parse(field) is { Name: "REF" or "PAGEREF" }
                        && Update(own, i > 0 ? paragraph.Inlines[i - 1] : null, index, pageOf) is var updated && !ReferenceEquals(updated, own))
                    {
                        blocks = blocks.SetItem(b, paragraph with { Inlines = paragraph.Inlines.SetItem(i, updated) });
                    }
                }
            }

            return blocks == note.Blocks ? note : note with { Blocks = blocks };
        }

        if (inline is not TextRun run || run.Field is null || FieldCode.Parse(run.Field) is not { } code)
        {
            return inline;
        }

        var value = code.Name switch
        {
            "SEQ" or "STYLEREF" => index.Counted.Dequeue(),
            _ when previous?.Field == run.Field && code.Name is "REF" or "PAGEREF" => string.Empty,
            "REF" => index.Targets.GetValueOrDefault(code.Argument) is not { } target ? Unknown
                : code.ByNumber ? target.Label is { } label ? Bare(label) : Unknown
                : target.Text,
            "PAGEREF" => index.Targets.GetValueOrDefault(code.Argument) is not { } target ? Unknown : PageText(target.Block, pageOf) ?? run.Text,
            _ => run.Text,
        };
        return value == run.Text ? run : run with { Text = value };
    }

    /// <summary>El resultado de un campo de referencia (<c>REF</c>, <c>PAGEREF</c>) en el documento, sin tocar los demás.</summary>
    /// <param name="pageOf">Página de cada bloque del cuerpo; sin ella, la de una referencia a la página es «?».</param>
    public static string Evaluate(Document document, string field, Func<int, string?>? pageOf = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        var run = new TextRun("?") { Field = field };
        return ((TextRun)Update(run, null, new ReferenceIndex(document, live: true), pageOf)).Text;
    }

    /// <summary>Lo que pone LaTeX cuando la etiqueta no existe.</summary>
    private const string Unknown = "??";

    /// <summary>Un número de párrafo como se cita en LaTeX: sin el punto final ni los corchetes de la bibliografía.</summary>
    private static string Bare(string label) => label.StartsWith('[') ? label.Trim('[', ']') : label.TrimEnd('.');

    private static string? PageText(int block, Func<int, string?>? pageOf) => pageOf?.Invoke(block);

    // ---------------------------------------------------------------- Índice

    /// <summary>Entradas del índice que pide el campo; las que siguen igual son los mismos objetos de antes.</summary>
    private static List<Block> Entries(Document document, ReferenceIndex index, FieldCode code, string field, List<Block> old, Func<int, string?>? pageOf)
    {
        var (entries, styles) = (new List<Block>(), document.Styles);
        var sequence = code.Value('c');
        var deepest = code.Value('o')?.Split('-') is [.., var last] && int.TryParse(last, NumberStyles.Integer, CultureInfo.InvariantCulture, out var levels) ? levels : sequence is null ? 3 : 0;
        var source = sequence is null ? index.Headings : index.Captions.GetValueOrDefault(sequence) ?? [];
        for (var h = 0; h < source.Count; h++)
        {
            var (level, number, heading, block) = source[h];
            if (level > deepest)
            {
                continue;
            }

            var previous = entries.Count < old.Count ? old[entries.Count] as Paragraph : null;
            var mark = sequence is null ? ContentsMark(h) : ContentsMark(index.Headings.Count + index.Captions.Values.TakeWhile(c => c != source).Sum(c => c.Count) + h);
            var page = PageText(block, pageOf) ?? previous?.Inlines.LastOrDefault()?.PlainText ?? string.Empty;
            var depth = Math.Min(level, 9).ToString(CultureInfo.InvariantCulture);
            var style = sequence is null ? BuiltIn(styles, "toc " + depth, "TOC" + depth) : BuiltIn(styles, "table of figures", "TableofFigures");

            // En LaTeX el número tiene su hueco, salvo que el documento diga cómo es la entrada y no se lo dé: va entera, como en Word.
            var whole = !document.LiveFields || (styles.Paragraphs.GetValueOrDefault(style)?.Tabs is { IsEmpty: false } stops && stops.All(t => t.Alignment == TabAlignment.Right));
            var separator = whole && (source[h].Joined || document.LiveFields) ? " " : "\t";
            var entry = Entry(style, caption: sequence is not null, asLatex: !whole, field, mark, number, separator, heading, page);
            entry = whole ? entry : WithRoom(entry, styles, number);
            entries.Add(previous is not null && previous.Fingerprint == entry.Fingerprint ? previous : entry);
        }

        return entries;
    }

    /// <summary>
    /// Un número que no cabe en su hueco, como el 100 en el de dos cifras, lo ensancha en su entrada: si no, su tabulación
    /// saltaría hasta la de la página y el título bajaría al renglón siguiente.
    /// </summary>
    private static Paragraph WithRoom(Paragraph entry, StyleSheet styles, string? number)
    {
        var style = styles.Resolve(entry);
        if (string.IsNullOrEmpty(number) || style.Tabs is not [{ Alignment: TabAlignment.Left } gap, ..])
        {
            return entry;
        }

        // Lo que miden en las letras corrientes, un poco por lo alto: una cifra, 0.5 y 0.575 en negrita, y un punto, la mitad.
        var end = style.LeftIndent + style.FirstLineIndent + number.TrimEnd('.').Sum(c => c is '.' or ',' ? 0.3 : char.IsAsciiDigit(c) ? style.Bold ? 0.58 : 0.52 : style.Bold ? 0.8 : 0.72) * style.FontSize;
        return end < gap.Position ? entry : entry with { Format = entry.Format with { Tabs = [gap with { Alignment = TabAlignment.Clear }, gap with { Position = Math.Ceiling(end + (style.FontSize * 0.3)) }] } };
    }

    /// <summary>Una entrada, que lleva a su sitio sin verse como un vínculo.</summary>
    /// <param name="asLatex">Como en LaTeX: el número sin punto final y, de una leyenda, sin su palabra. Word pone la leyenda entera.</param>
    /// <param name="separator">Lo que va entre el número y el título: en Word, lo mismo que en el título.</param>
    private static Paragraph Entry(string style, bool caption, bool asLatex, string field, string mark, string? number, string separator, Paragraph heading, string page)
    {
        var link = new Wrapper(Wrapper.Link) { Target = "#" + mark, IsPlain = true };
        var inlines = ImmutableArray.CreateBuilder<Inline>();
        void Add(Inline inline) => inlines.Add(inline with { Wrapper = link });
        if (!string.IsNullOrEmpty(number) && (asLatex || !caption))
        {
            Add(new TextRun(asLatex ? number.TrimEnd('.') : number));
            Add(new TextRun(separator));
        }

        var afterNumber = !caption || !asLatex; // De una leyenda, lo que sigue a «Figura 1: ».
        for (var i = 0; i < heading.Inlines.Length; i++)
        {
            var inline = heading.Inlines[i];
            if (!afterNumber)
            {
                afterNumber = FieldCode.Parse(inline.Field)?.Name == "SEQ";
                if (afterNumber && heading.Inlines.Skip(i + 1).FirstOrDefault(x => x is not Bookmark) is { } after and (PreservedInline or TextRun { Text.Length: <= 2 }))
                {
                    i = heading.Inlines.IndexOf(after, i + 1);
                }

                continue;
            }

            switch (inline)
            {
                case TextRun run when run.Text.Length > 0:
                    Add(new TextRun(run.Text.Replace('\n', ' '), new RunFormat(Italic: run.Format.Italic, Font: run.Format.Font)));
                    break;
                case PreservedInline { Text.Length: > 0 } preserved:
                    Add(new TextRun(preserved.Text.Replace('\n', ' ')));
                    break;
                case Equation equation:
                    Add(new Equation(equation.Latex));
                    break;
            }
        }

        Add(new TextRun("\t"));
        Add(new TextRun(page) { Field = $"PAGEREF {mark} \\h" });
        return new Paragraph(style, inlines.ToImmutable()) { Field = field };
    }

    /// <summary>
    /// Pone en cada título y leyenda que cita un índice el marcador que sus entradas esperan. Solo hace falta al pasar el
    /// documento a un formato que los guarda.
    /// </summary>
    public static Document WithContentsMarks(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var wanted = document.Blocks.OfType<Paragraph>().Where(p => p.Field is not null).SelectMany(p => p.Inlines).Select(i => FieldCode.Parse(i.Field))
            .Where(c => c is { Name: "PAGEREF" }).Select(c => c!.Argument).ToHashSet(StringComparer.Ordinal);
        if (wanted.Count == 0)
        {
            return document;
        }

        var index = new ReferenceIndex(document, live: false);
        var entries = index.Headings.Concat(index.Captions.Values.SelectMany(c => c)).ToList();
        for (var i = 0; i < entries.Count; i++)
        {
            var mark = ContentsMark(i);
            if (wanted.Contains(mark) && !index.Targets.ContainsKey(mark) && document.Blocks[entries[i].Block] is Paragraph paragraph)
            {
                var marked = paragraph with { Inlines = [new Bookmark(mark), .. paragraph.Inlines, new Bookmark(mark, IsEnd: true)] };
                document = document.ReplaceBlock(entries[i].Block, marked);
            }
        }

        return document;
    }
}
