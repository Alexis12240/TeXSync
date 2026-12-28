using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>Opciones de Buscar y reemplazar.</summary>
/// <param name="MatchCase">Coincidir mayúsculas y minúsculas.</param>
/// <param name="WholeWord">Solo palabras completas.</param>
public readonly record struct SearchOptions(bool MatchCase = false, bool WholeWord = false);

/// <summary>Texto encontrado: de <paramref name="From"/> a <paramref name="To"/>, siempre dentro de un párrafo.</summary>
public readonly record struct TextMatch(TextPosition From, TextPosition To);

/// <summary>
/// Buscar y reemplazar, como en Word: recorre el cuerpo, las tablas y el texto de las formas y cuadros de texto
/// (también los de un grupo), cada uno detrás del párrafo que lo ancla.
/// </summary>
public static class Search
{
    /// <summary>Rutas de todos los párrafos con texto, en orden de lectura, entrando en tablas y formas.</summary>
    public static IEnumerable<BlockPath> AllParagraphs(this Document document) => All(document.Blocks, []);

    /// <summary>Las de los bloques del cuerpo que cumplen <paramref name="only"/>.</summary>
    internal static IEnumerable<BlockPath> AllParagraphs(this Document document, Func<Block, bool> only) => All(document.Blocks, [], only);

    /// <summary>Coincidencias de <paramref name="query"/> en orden de lectura. No cruzan de un párrafo a otro.</summary>
    public static IEnumerable<TextMatch> Find(this Document document, string query, SearchOptions options = default)
    {
        if (string.IsNullOrEmpty(query))
        {
            yield break;
        }

        var comparison = options.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        foreach (var path in document.AllParagraphs())
        {
            var text = document.ParagraphAt(path).PlainText;
            // Sin solaparse: "aa" en "aaaa" son dos, como en Word.
            for (var at = text.IndexOf(query, comparison); at >= 0;)
            {
                if (!options.WholeWord || (!IsWordChar(text, at - 1) && !IsWordChar(text, at + query.Length)))
                {
                    yield return new TextMatch(new TextPosition(path, at), new TextPosition(path, at + query.Length));
                    at += query.Length - 1;
                }

                at = at + 1 < text.Length ? text.IndexOf(query, at + 1, comparison) : -1;
            }
        }
    }

    /// <summary>
    /// Se puede reemplazar: todo lo que abarca es texto normal (no un campo, una ecuación ni algo conservado sin
    /// editar).
    /// </summary>
    public static bool CanReplace(this Document document, TextMatch match)
    {
        var position = 0;
        foreach (var inline in document.ParagraphAt(match.From.Paragraph).Inlines)
        {
            var length = inline.PlainText.Length;
            if (position < match.To.Offset && position + length > match.From.Offset && (inline is not TextRun || inline.Field is not null))
            {
                return false;
            }

            position += length;
        }

        return true;
    }

    /// <summary>
    /// Sustituye el texto de una coincidencia, con el formato de su primera letra, como Word. Devuelve el cursor
    /// al final del texto nuevo.
    /// </summary>
    public static (Document Document, TextPosition Caret) Replace(this Document document, TextMatch match, string replacement)
    {
        var (start, end) = (match.From, match.To);
        var second = start with { Offset = start.Offset + 1 };
        if (end.Offset - start.Offset > 1)
        {
            (document, _) = document.Delete(second, end);
        }

        if (replacement.Length == 0)
        {
            return document.Delete(start, second);
        }

        // El texto nuevo entra detrás de la primera letra (en su fragmento, con su formato) y después se quita ella.
        var (inserted, caret) = document.InsertText(second, replacement);
        (inserted, _) = inserted.Delete(start, second);
        return (inserted, caret.Paragraph == start.Paragraph ? caret with { Offset = caret.Offset - 1 } : caret);
    }

    /// <summary>Reemplaza todas las coincidencias que se pueden reemplazar; devuelve cuántas.</summary>
    public static (Document Document, int Count) ReplaceAll(this Document document, string query, string replacement, SearchOptions options = default)
    {
        // De atrás hacia delante: el texto de una forma antes que el párrafo que la ancla, y dentro de un párrafo del
        // final al principio, para que las posiciones que faltan no se muevan.
        var matches = document.Find(query, options).Where(document.CanReplace).Reverse().ToList();
        foreach (var match in matches)
        {
            (document, _) = document.Replace(match, replacement);
        }

        return (document, matches.Count);
    }

    private static bool IsWordChar(string text, int index) =>
        index >= 0 && index < text.Length && (char.IsLetterOrDigit(text[index]) || text[index] == '_');

    private static IEnumerable<BlockPath> All(ImmutableArray<Block> blocks, ImmutableArray<int> prefix, Func<Block, bool>? only = null)
    {
        for (var i = 0; i < blocks.Length; i++)
        {
            if (only?.Invoke(blocks[i]) == false)
            {
                continue;
            }

            switch (blocks[i])
            {
                case Paragraph paragraph:
                    yield return new BlockPath(prefix.Add(i));
                    for (var k = 0; k < paragraph.Inlines.Length; k++)
                    {
                        if (paragraph.Inlines[k] is not PreservedInline { Shape: { } shape })
                        {
                            continue;
                        }

                        var stories = shape.Children.IsEmpty ? [(-1, shape)] : shape.Leaves().Select((leaf, n) => (n, leaf));
                        foreach (var (child, story) in stories)
                        {
                            foreach (var path in All(story.Blocks, [.. prefix, i, k, child]))
                            {
                                yield return path;
                            }
                        }
                    }

                    break;
                case Table table:
                    for (var r = 0; r < table.Rows.Length; r++)
                    {
                        for (var c = 0; c < table.Rows[r].Cells.Length; c++)
                        {
                            foreach (var path in All(table.Rows[r].Cells[c].Blocks, [.. prefix, i, r, c]))
                            {
                                yield return path;
                            }
                        }
                    }

                    break;
            }
        }
    }
}
