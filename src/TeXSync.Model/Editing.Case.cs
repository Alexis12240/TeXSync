using System.Collections.Immutable;
using System.Text;

namespace TeXSync.Model;

/// <summary>Cambiar mayúsculas y minúsculas, como el botón Aa de Word.</summary>
public enum TextCase
{
    /// <summary>Tipo oración: mayúscula al empezar cada frase.</summary>
    Sentence,
    Lower,
    Upper,

    /// <summary>Poner En Mayúsculas Cada Palabra.</summary>
    Words,

    /// <summary>iNVERTIR mAYÚSCULAS.</summary>
    Toggle,
}

public static partial class Editing
{
    /// <summary>Aplica un cambio de formato al texto entre dos posiciones del mismo contenedor (cuadro Fuente).</summary>
    public static Document ChangeFormat(this Document document, TextPosition from, TextPosition to, Func<RunFormat, RunFormat> change) =>
        document.Restyle(from, to, change);

    /// <summary>
    /// Cambia las mayúsculas del texto entre dos posiciones. Letra a letra, así que el texto mide lo mismo y cada
    /// fragmento conserva su formato.
    /// </summary>
    public static Document ChangeCase(this Document document, TextPosition from, TextPosition to, TextCase kind)
    {
        if (from > to)
        {
            (from, to) = (to, from);
        }

        if (from == to || !from.Paragraph.SameContainer(to.Paragraph))
        {
            return document;
        }

        var changed = Recase(document.TextBetween(from, to), kind);
        var cursor = 0;
        for (var i = from.Paragraph.Index; i <= to.Paragraph.Index; i++)
        {
            var path = from.Paragraph.WithIndex(i);
            if (document.BlockAt(path) is not Paragraph paragraph)
            {
                cursor += document.BlockAt(path).PlainText.Length + 1;
                continue;
            }

            var (start, end) = (i == from.Paragraph.Index ? from.Offset : 0, i == to.Paragraph.Index ? to.Offset : paragraph.PlainText.Length);
            var inlines = ImmutableArray.CreateBuilder<Inline>();
            var position = 0;
            foreach (var inline in paragraph.Inlines)
            {
                var length = inline.PlainText.Length;
                if (inline is TextRun run && position < end && position + length > start)
                {
                    var (a, b) = (Math.Max(start, position) - position, Math.Min(end, position + length) - position);
                    var text = new StringBuilder(run.Text);
                    for (var k = a; k < b; k++)
                    {
                        text[k] = changed[cursor + position + k - start];
                    }

                    inlines.Add(run with { Text = text.ToString() });
                }
                else
                {
                    inlines.Add(inline);
                }

                position += length;
            }

            document = document.ReplaceAt(path, paragraph with { Inlines = inlines.ToImmutable() });
            cursor += end - start + 1;
        }

        return document;
    }

    /// <summary>El texto con otras mayúsculas, del mismo largo.</summary>
    public static string Recase(string text, TextCase kind)
    {
        var chars = text.ToCharArray();
        var startOfSentence = true;
        var startOfWord = true;
        for (var i = 0; i < chars.Length; i++)
        {
            var c = chars[i];
            chars[i] = kind switch
            {
                TextCase.Lower => char.ToLowerInvariant(c),
                TextCase.Upper => char.ToUpperInvariant(c),
                TextCase.Toggle => char.IsUpper(c) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c),
                TextCase.Words => startOfWord ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c),
                _ => startOfSentence && char.IsLetter(c) ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c),
            };
            if (char.IsLetterOrDigit(c))
            {
                startOfSentence = false;
            }
            else if (c is '.' or '!' or '?' or '\n' or '¡' or '¿')
            {
                startOfSentence = true;
            }

            startOfWord = !char.IsLetterOrDigit(c) && c != '\'' && c != '’';
        }

        return new string(chars);
    }
}
