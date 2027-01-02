using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>Leyendas numeradas de figuras, tablas y ecuaciones, como Referencias › Insertar título de Word.</summary>
public static partial class Editing
{
    /// <summary>
    /// Pone una leyenda, «Figura 1: texto», con su número contado (campo <c>SEQ</c>, el que recogen la tabla de ilustraciones y las
    /// referencias cruzadas). Va en su propio párrafo, encima o debajo de <paramref name="at"/>: de la tabla entera si está en una, o
    /// en su lugar si es un párrafo vacío. Solo en el cuerpo.
    /// </summary>
    /// <param name="label">La palabra, que es también el nombre de la secuencia.</param>
    /// <returns>El documento y el final de la leyenda; el mismo documento si ahí no puede ir.</returns>
    public static (Document Document, TextPosition After) InsertCaption(this Document document, BlockPath at, string label, string text, bool above)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(at);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentNullException.ThrowIfNull(text);
        var index = at.Steps[0];
        if (index >= document.Blocks.Length)
        {
            return (document, new TextPosition(at, 0));
        }

        label = label.Trim();
        var sequence = string.Concat(label.Select(c => char.IsLetterOrDigit(c) ? c : '_'));
        (document, var style) = CaptionStyle(document);
        var target = document.Blocks[index];
        var written = text.Trim();
        var caption = new Paragraph(
            style,
            [
                new TextRun(label + " "),
                new TextRun("1") { Field = $"SEQ {sequence} \\* ARABIC" },
                .. written.Length > 0 ? [new TextRun(": " + written)] : ImmutableArray<Inline>.Empty,
            ])
        {
            // Como lo que acompaña, para que queden alineadas.
            Alignment = target is Paragraph { Alignment: { } alignment } ? alignment : null,
            Format = new ParagraphFormat { KeepWithNext = above ? true : null },
        };

        var blocks = document.Blocks;
        var place = above ? index : index + 1;
        if (target is Paragraph { Inlines: var inlines, Field: null } && inlines.All(i => i is TextRun && i.PlainText.Length == 0))
        {
            // Un párrafo vacío es el sitio de la leyenda; si cierra una sección, tiene que quedarse.
            blocks = ((Paragraph)target).Section is null ? blocks.RemoveAt(index) : blocks;
            place = index;
        }
        else if (!above && target is Paragraph drawn)
        {
            blocks = blocks.SetItem(index, drawn with { Format = drawn.Format with { KeepWithNext = true } });
        }

        blocks = blocks.Insert(place, caption);
        if (place == blocks.Length - 1)
        {
            blocks = blocks.Add(new Paragraph(null, [new TextRun(string.Empty)])); // Para seguir escribiendo.
        }

        document = Renumber(document with { Blocks = blocks }, sequence);
        return (document, new TextPosition(BlockPath.Top(place), document.Blocks[place].PlainText.Length));
    }

    /// <summary>El número que tendría una leyenda puesta en un bloque del cuerpo.</summary>
    public static int NextCaption(this Document document, int block, string label)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(label);
        var sequence = string.Concat(label.Trim().Select(c => char.IsLetterOrDigit(c) ? c : '_'));
        return 1 + (new ReferenceIndex(document, live: false).Captions.GetValueOrDefault(sequence)?.Count(c => c.Block < block) ?? 0);
    }

    /// <summary>
    /// Vuelve a contar las leyendas de una secuencia y pone al día las referencias a ellas, como Word al insertar una en medio. Los
    /// demás campos se quedan como estaban.
    /// </summary>
    private static Document Renumber(Document document, string sequence)
    {
        var index = new ReferenceIndex(document, live: true);
        var numbers = new Dictionary<Paragraph, string>(ReferenceEqualityComparer.Instance);
        foreach (var caption in index.Captions.GetValueOrDefault(sequence) ?? [])
        {
            numbers.TryAdd(caption.Paragraph, caption.Number ?? string.Empty);
        }

        foreach (var path in document.Paragraphs().ToList())
        {
            var paragraph = document.ParagraphAt(path);
            var inlines = paragraph.Inlines;
            for (var i = 0; i < inlines.Length; i++)
            {
                if (inlines[i] is not TextRun { Field: { } field } run || FieldCode.Parse(field) is not { } code)
                {
                    continue;
                }

                var text = code.Name switch
                {
                    "SEQ" when string.Equals(code.Argument, sequence, StringComparison.OrdinalIgnoreCase) && numbers.TryGetValue(paragraph, out var number) => number[(number.LastIndexOfAny(['.', '-']) + 1)..],
                    "REF" when !code.ByNumber && index.Targets.GetValueOrDefault(code.Argument) is { } target && numbers.ContainsKey(target.Paragraph) => target.Text,
                    _ => null,
                };
                if (text is not null)
                {
                    text = i > 0 && inlines[i - 1].Field == field ? string.Empty : text; // Los demás trozos del mismo resultado.
                    inlines = text == run.Text ? inlines : inlines.SetItem(i, run with { Text = text });
                }
            }

            document = inlines == paragraph.Inlines ? document : document.ReplaceAt(path, paragraph with { Inlines = inlines });
        }

        return document;
    }

    /// <summary>El estilo de las leyendas del documento, que en cada idioma de Word tiene otro identificador; si no lo hay, se crea como el de Word.</summary>
    private static (Document Document, string Id) CaptionStyle(Document document)
    {
        var styles = document.Styles;
        if (styles.Paragraphs.Values.FirstOrDefault(s => s.Id is not null && string.Equals(s.Name, "caption", StringComparison.OrdinalIgnoreCase)) is { Id: { } id })
        {
            return (document, id);
        }

        var normal = styles.DefaultParagraph;
        var format = normal with { FontSize = Math.Min(9, normal.FontSize), Italic = true, SpaceAfter = 10, LineSpacing = 1, FirstLineIndent = 0 };
        (document, id) = document.CreateStyle("caption", format, normal.Id);
        return (document, id);
    }
}
