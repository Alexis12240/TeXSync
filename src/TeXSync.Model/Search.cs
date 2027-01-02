using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>Opciones de Buscar y reemplazar.</summary>
/// <param name="MatchCase">Coincidir mayúsculas y minúsculas.</param>
/// <param name="WholeWord">Solo palabras completas.</param>
/// <param name="IgnoreAccents">«formula» encuentra también «fórmula».</param>
/// <param name="Regex">Lo que se busca es una expresión regular.</param>
public readonly record struct SearchOptions(bool MatchCase = false, bool WholeWord = false, bool IgnoreAccents = false, bool Regex = false);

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
        if (TextSearch.Create(query, options) is not { } search)
        {
            yield break;
        }

        foreach (var path in document.AllParagraphs())
        {
            foreach (var (start, length) in search.In(document.ParagraphAt(path).PlainText))
            {
                yield return new TextMatch(new TextPosition(path, start), new TextPosition(path, start + length));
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

    /// <summary>
    /// Lo mismo con control de cambios: lo de antes queda tachado y lo nuevo, detrás, como insertado. Lo que ya estaba eliminado se
    /// queda como está.
    /// </summary>
    public static (Document Document, TextPosition Caret) Replace(this Document document, TextMatch match, string replacement, Wrapper deletion, Wrapper insertion)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        if (document.IsDeleted(match))
        {
            return (document, match.To);
        }

        var format = document.FormatAt(match.From with { Offset = match.From.Offset + 1 });
        var (struck, at) = document.TrackDelete(match.From, match.To, deletion);
        if (replacement.Length == 0)
        {
            return (struck, at);
        }

        var (inserted, caret) = struck.InsertText(at, replacement);
        return (inserted.SetFormat(at, caret, format).MarkInserted(at, caret, insertion), caret);
    }

    /// <summary>¿Está todo él eliminado con control de cambios, a la espera de que se acepte?</summary>
    public static bool IsDeleted(this Document document, TextMatch match)
    {
        var position = 0;
        foreach (var inline in document.ParagraphAt(match.From.Paragraph).Inlines)
        {
            var end = position + inline.PlainText.Length;
            if (end > position && position < match.To.Offset && end > match.From.Offset && inline.Wrapper?.Is(Wrapper.Deletion) != true)
            {
                return false;
            }

            position = end;
        }

        return true;
    }

    /// <summary>Por lo que se cambia una coincidencia: el texto dado, con los grupos de la expresión regular en su sitio.</summary>
    public static string ReplacementOf(this Document document, TextMatch match, string query, string replacement, SearchOptions options) =>
        TextSearch.Create(query, options)?.Expand(document.ParagraphAt(match.From.Paragraph).PlainText, match.From.Offset, match.To.Offset - match.From.Offset, replacement) ?? replacement;

    /// <summary>Reemplaza todas las coincidencias que se pueden reemplazar; devuelve cuántas.</summary>
    /// <param name="replace">Cómo se cambia cada una; <c>null</c>, sin dejar rastro.</param>
    public static (Document Document, int Count) ReplaceAll(this Document document, string query, string replacement, SearchOptions options = default,
        Func<Document, TextMatch, string, Document>? replace = null)
    {
        // De atrás hacia delante: el texto de una forma antes que el párrafo que la ancla, y dentro de un párrafo del
        // final al principio, para que las posiciones que faltan no se muevan. Los grupos se leen antes de cambiar nada.
        var matches = document.Find(query, options).Where(m => document.CanReplace(m) && !document.IsDeleted(m)).Reverse()
            .Select(m => (Match: m, Text: options.Regex ? document.ReplacementOf(m, query, replacement, options) : replacement)).ToList();
        foreach (var (match, text) in matches)
        {
            document = replace is null ? document.Replace(match, text).Document : replace(document, match, text);
        }

        return (document, matches.Count);
    }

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
