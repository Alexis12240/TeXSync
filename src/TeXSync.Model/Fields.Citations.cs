using System.Collections.Immutable;

namespace TeXSync.Model;

// Citas y bibliografía: se recomponen con el estilo del documento a partir de sus obras, como Word con sus fuentes.
public static partial class Fields
{
    /// <summary>Estilo de cada entrada de la bibliografía, el mismo nombre que le da Word.</summary>
    public const string BibliographyStyle = "Bibliography";

    /// <summary>
    /// Pone al día las citas (campos <c>CITATION</c>) y la bibliografía con el estilo y las obras del documento. Sin
    /// obras no toca nada: las citas se quedan como las dejó su programa. Lo que no cambió sigue siendo el mismo objeto.
    /// </summary>
    public static Document UpdateCitations(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Works.IsEmpty)
        {
            return document;
        }

        var works = new Dictionary<string, Work>(StringComparer.Ordinal);
        foreach (var work in document.Works)
        {
            works.TryAdd(work.Key, work);
        }

        // Número de cada obra por orden de primera cita, para los estilos numéricos.
        var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var block in document.Blocks)
        {
            foreach (var request in Requests(block))
            {
                foreach (var key in request.Keys.Where(works.ContainsKey))
                {
                    numbers.TryAdd(key, numbers.Count + 1);
                }
            }
        }

        var language = document.Styles.Resolve((string?)null).Language ?? "es";
        var style = document.CitationStyle;
        int Number(string key) => numbers.TryGetValue(key, out var n) ? n : 0;

        var blocks = ImmutableArray.CreateBuilder<Block>(document.Blocks.Length);
        var changed = false;
        for (var b = 0; b < document.Blocks.Length; b++)
        {
            var block = document.Blocks[b];
            if (block.Field is { } field && FieldCode.Parse(field) is { Name: FieldCode.Bibliography })
            {
                var end = b;
                while (end < document.Blocks.Length && document.Blocks[end].Field == field)
                {
                    end++;
                }

                var old = document.Blocks.AsSpan(b, end - b).ToArray();
                var entries = new List<Block>();
                if (old[0] is Paragraph { List: null } heading && !string.Equals(heading.StyleId, BibliographyStyle, StringComparison.Ordinal) && IsTitle(document, heading))
                {
                    entries.Add(heading); // El título de la sección (Referencias), que no es una entrada.
                }

                var cited = numbers.Count > 0 ? works.Values.Where(w => numbers.ContainsKey(w.Key)) : works.Values;
                foreach (var work in Citations.Order(style, cited, Number))
                {
                    var entry = BibliographyEntry(style, work, Number(work.Key), language, field);
                    var previous = entries.Count < old.Length ? old[entries.Count] as Paragraph : null;
                    entries.Add(previous is not null && previous.Fingerprint == entry.Fingerprint && previous.Format == entry.Format ? previous : entry);
                }

                changed |= entries.Count != old.Length || entries.Where((e, i) => !ReferenceEquals(e, old[i])).Any();
                blocks.AddRange(entries);
                b = end - 1;
                continue;
            }

            var updated = MapParagraphs(block, paragraph => Cite(paragraph, style, works, Number, language));
            changed |= !ReferenceEquals(updated, block);
            blocks.Add(updated);
        }

        return changed ? document with { Blocks = blocks.ToImmutable() } : document;
    }

    private static bool IsTitle(Document document, Paragraph paragraph) =>
        paragraph.Unlisted || (document.Styles.Resolve(paragraph).Name ?? paragraph.StyleId ?? string.Empty).StartsWith("heading", StringComparison.OrdinalIgnoreCase);

    /// <summary>Las citas de un bloque, en orden, también dentro de tablas y notas.</summary>
    private static IEnumerable<CitationRequest> Requests(Block block)
    {
        switch (block)
        {
            case Paragraph paragraph:
                string? last = null;
                foreach (var inline in paragraph.Inlines)
                {
                    if (inline is Note note)
                    {
                        foreach (var request in note.Blocks.SelectMany(Requests))
                        {
                            yield return request;
                        }
                    }
                    else if (inline.Field != last && CitationRequest.Parse(inline.Field) is { } request)
                    {
                        yield return request;
                    }

                    last = inline.Field;
                }

                break;

            case Table table:
                foreach (var request in table.Rows.SelectMany(r => r.Cells).SelectMany(c => c.Blocks).SelectMany(Requests))
                {
                    yield return request;
                }

                break;
        }
    }

    /// <summary>Aplica un cambio a cada párrafo del bloque, también en tablas; el mismo bloque si ninguno cambió.</summary>
    private static Block MapParagraphs(Block block, Func<Paragraph, Paragraph> map)
    {
        switch (block)
        {
            case Paragraph paragraph:
                return map(paragraph);

            case Table table:
                for (var r = 0; r < table.Rows.Length; r++)
                {
                    for (var c = 0; c < table.Rows[r].Cells.Length; c++)
                    {
                        var cell = table.Rows[r].Cells[c];
                        for (var b = 0; b < cell.Blocks.Length; b++)
                        {
                            var updated = MapParagraphs(cell.Blocks[b], map);
                            if (!ReferenceEquals(updated, cell.Blocks[b]))
                            {
                                cell = cell with { Blocks = cell.Blocks.SetItem(b, updated) };
                                table = table.ReplaceRow(r, table.Rows[r].ReplaceCell(c, cell));
                            }
                        }
                    }
                }

                return table;

            default:
                return block;
        }
    }

    /// <summary>El párrafo con sus citas en el estilo: el primer tramo del campo lleva el texto y los demás quedan vacíos.</summary>
    private static Paragraph Cite(Paragraph paragraph, CitationStyle style, Dictionary<string, Work> works, Func<string, int> number, string language)
    {
        ImmutableArray<Inline>.Builder? inlines = null;
        string? last = null;
        for (var i = 0; i < paragraph.Inlines.Length; i++)
        {
            var inline = paragraph.Inlines[i];
            Inline updated = inline;
            if (inline is Note note)
            {
                var blocks = note.Blocks;
                for (var b = 0; b < blocks.Length; b++)
                {
                    var mapped = MapParagraphs(blocks[b], p => Cite(p, style, works, number, language));
                    if (!ReferenceEquals(mapped, blocks[b]))
                    {
                        blocks = blocks.SetItem(b, mapped);
                    }
                }

                updated = blocks == note.Blocks ? note : note with { Blocks = blocks };
            }
            else if (inline is TextRun run && CitationRequest.Parse(run.Field) is { } request && request.Keys.Any(works.ContainsKey))
            {
                var text = run.Field == last ? string.Empty : Citations.Cite(style, request, works, number, language);
                updated = text == run.Text ? run : run with { Text = text };
            }

            last = inline.Field;
            if (!ReferenceEquals(updated, inline))
            {
                inlines ??= paragraph.Inlines.ToBuilder();
                inlines[i] = updated;
            }
        }

        return inlines is null ? paragraph : paragraph with { Inlines = inlines.ToImmutable() };
    }

    /// <summary>Una entrada de la bibliografía: sangría francesa, o el número colgado en los estilos numéricos.</summary>
    private static Paragraph BibliographyEntry(CitationStyle style, Work work, int number, string language, string field)
    {
        var inlines = Citations.Entry(style, work, number, language).Select(p => (Inline)new TextRun(p.Text, new RunFormat(Italic: p.Italic))).ToImmutableArray();
        var format = new ParagraphFormat(SpaceAfter: 6, LeftIndent: 36, FirstLineIndent: -36);
        if (style == CitationStyle.Ieee)
        {
            format = format with { Tabs = [new TabStop(36, TabAlignment.Left)] };
        }

        return new Paragraph(BibliographyStyle, inlines) { Format = format, Field = field };
    }
}
