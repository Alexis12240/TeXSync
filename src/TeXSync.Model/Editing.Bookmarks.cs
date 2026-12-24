using System.Collections.Immutable;
using System.Globalization;

namespace TeXSync.Model;

/// <summary>Qué muestra una referencia cruzada, como en el cuadro de Word.</summary>
public enum ReferenceShows
{
    /// <summary>El texto del título, del marcador o «Figura 1».</summary>
    Text,

    /// <summary>El número del título o del párrafo («2.1»).</summary>
    Number,

    /// <summary>La página donde está.</summary>
    Page,
}

/// <summary>Algo a lo que se puede hacer referencia: un título, una leyenda de una secuencia o un marcador.</summary>
/// <param name="Kind">«Título», «Marcador» o el nombre de la secuencia de la leyenda («Figura», «Tabla»).</param>
/// <param name="Label">Cómo se ve en la lista.</param>
/// <param name="Bookmark">El marcador que ya lo nombra; <c>null</c> si hay que ponerle uno.</param>
/// <param name="Paragraph">Su párrafo, para ponerle el marcador.</param>
/// <param name="End">Hasta dónde va el marcador nuevo: todo el título o «Figura 1» de una leyenda.</param>
public sealed record ReferenceChoice(string Kind, string Label, string? Bookmark, BlockPath? Paragraph = null, int End = 0)
{
    public const string Heading = "Título";
    public const string Marked = "Marcador";
}

// Marcadores y referencias cruzadas: Insertar › Marcador y Referencias › Referencia cruzada de Word.
public static partial class Editing
{
    /// <summary>Un nombre de marcador válido en Word: empieza por una letra, solo letras, cifras y «_», hasta 40.</summary>
    public static bool IsBookmarkName(string name) =>
        name is { Length: > 0 and <= 40 } && char.IsLetter(name[0]) && name.All(c => char.IsLetterOrDigit(c) || c == '_');

    /// <summary>Los marcadores visibles del documento, en orden; los que empiezan por «_» los pone Word para sí.</summary>
    public static List<string> BookmarkNames(this Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return [.. document.Paragraphs().SelectMany(path => document.ParagraphAt(path).Inlines.OfType<Bookmark>())
            .Where(b => !b.IsEnd && !b.Name.StartsWith('_')).Select(b => b.Name).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Dónde empieza un marcador; <c>null</c> si no existe.</summary>
    public static TextPosition? FindBookmark(this Document document, string name)
    {
        ArgumentNullException.ThrowIfNull(document);
        foreach (var path in document.Paragraphs())
        {
            var offset = 0;
            foreach (var inline in document.ParagraphAt(path).Inlines)
            {
                if (inline is Bookmark { IsEnd: false } bookmark && string.Equals(bookmark.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return new TextPosition(path, offset);
                }

                offset += inline.PlainText.Length;
            }
        }

        return null;
    }

    /// <summary>
    /// Pone un marcador sobre el tramo de <paramref name="from"/> a <paramref name="to"/> (o en un punto). Si ya había uno
    /// con ese nombre, se mueve, como en Word.
    /// </summary>
    public static Document AddBookmark(this Document document, TextPosition from, TextPosition to, string name)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!IsBookmarkName(name) && !name.StartsWith("_Ref", StringComparison.Ordinal))
        {
            return document;
        }

        if (to < from)
        {
            (from, to) = (to, from);
        }

        document = document.RemoveBookmark(name);
        (document, _) = document.InsertInline(to, new Bookmark(name, IsEnd: true));
        (document, _) = document.InsertInline(from, new Bookmark(name));
        return document;
    }

    /// <summary>Quita el marcador (su principio y su fin); el texto no cambia.</summary>
    public static Document RemoveBookmark(this Document document, string name)
    {
        ArgumentNullException.ThrowIfNull(document);
        foreach (var path in document.Paragraphs().ToList())
        {
            var paragraph = document.ParagraphAt(path);
            if (paragraph.Inlines.Any(i => i is Bookmark b && string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                document = document.ReplaceAt(path, paragraph with { Inlines = [.. paragraph.Inlines.Where(i => i is not Bookmark b || !string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase))] });
            }
        }

        return document;
    }

    /// <summary>Lo que se puede citar con una referencia cruzada: títulos, leyendas de cada secuencia y marcadores.</summary>
    public static List<ReferenceChoice> ReferenceChoices(this Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var index = new ReferenceIndex(document, live: true);
        var choices = new List<ReferenceChoice>();

        // El marcador que ya rodea un párrafo entero, el que pone Word al citarlo.
        string? Existing(Paragraph paragraph) => paragraph.Inlines.OfType<Bookmark>().FirstOrDefault(b => !b.IsEnd && b.Name.StartsWith("_Ref", StringComparison.Ordinal))?.Name;
        BlockPath? Top(int block, Paragraph paragraph) => block < document.Blocks.Length && ReferenceEquals(document.Blocks[block], paragraph) ? BlockPath.Top(block) : null;

        foreach (var (_, number, paragraph, block) in index.Headings)
        {
            var text = paragraph.PlainText.Trim();
            if (text.Length > 0 && Top(block, paragraph) is { } path)
            {
                choices.Add(new ReferenceChoice(ReferenceChoice.Heading, (number is { Length: > 0 } ? number.TrimEnd('.') + " " : string.Empty) + text, Existing(paragraph), path, paragraph.PlainText.Length));
            }
        }

        foreach (var (sequence, captions) in index.Captions)
        {
            foreach (var (_, number, paragraph, block) in captions)
            {
                if (Top(block, paragraph) is not { } path)
                {
                    continue;
                }

                // «Figura 1»: hasta el final del número de la secuencia.
                var end = 0;
                var offset = 0;
                foreach (var inline in paragraph.Inlines)
                {
                    offset += inline.PlainText.Length;
                    if (FieldCode.Parse(inline.Field) is { Name: "SEQ" } code && string.Equals(code.Argument, sequence, StringComparison.OrdinalIgnoreCase))
                    {
                        end = offset;
                    }
                }

                choices.Add(new ReferenceChoice(sequence, paragraph.PlainText.Trim(), Existing(paragraph), path, end > 0 ? end : paragraph.PlainText.Length));
            }
        }

        foreach (var name in document.BookmarkNames())
        {
            choices.Add(new ReferenceChoice(ReferenceChoice.Marked, name, name));
        }

        return choices;
    }

    /// <summary>
    /// Inserta en el cursor una referencia cruzada (campo <c>REF</c> o <c>PAGEREF</c>, con vínculo), ya con su texto; si
    /// lo citado no tenía marcador, se le pone uno oculto (<c>_Ref…</c>), como hace Word.
    /// </summary>
    /// <param name="pageOf">Página de cada bloque del cuerpo, para las referencias a la página.</param>
    public static (Document Document, TextPosition Caret) InsertCrossReference(this Document document, TextPosition at, ReferenceChoice choice, ReferenceShows shows, Func<int, string?>? pageOf = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(choice);
        var name = choice.Bookmark;
        if (name is null)
        {
            if (choice.Paragraph is not { } path)
            {
                return (document, at);
            }

            var used = document.Paragraphs().SelectMany(p => document.ParagraphAt(p).Inlines.OfType<Bookmark>()).Select(b => b.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var n = 100000000 + used.Count;
            while (!used.Add(name = "_Ref" + n.ToString(CultureInfo.InvariantCulture)))
            {
                n++;
            }

            document = document.AddBookmark(new TextPosition(path, 0), new TextPosition(path, choice.End), name);
        }

        var field = shows switch
        {
            ReferenceShows.Number => $"REF {name} \\r \\h",
            ReferenceShows.Page => $"PAGEREF {name} \\h",
            _ => $"REF {name} \\h",
        };
        var text = Fields.Evaluate(document, field, pageOf);
        return document.InsertInline(at, new TextRun(text) { Field = field }) is var (inserted, _)
            ? (inserted, at with { Offset = at.Offset + text.Length })
            : (document, at);
    }
}
