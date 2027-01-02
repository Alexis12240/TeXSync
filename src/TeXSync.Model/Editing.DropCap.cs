namespace TeXSync.Model;

/// <summary>Letra capital, como Insertar › Letra capital de Word.</summary>
public static partial class Editing
{
    /// <summary>
    /// Pone o quita la letra capital del párrafo del cursor. Ponerla separa su primera letra en un párrafo propio con
    /// <see cref="DropCap"/>, grande para ocupar <paramref name="lines"/> líneas; quitarla (<paramref name="drop"/>
    /// <c>null</c>) la devuelve a su párrafo. Con el cursor en la letra o en su párrafo, cambia la que ya hay.
    /// Devuelve también dónde queda el cursor.
    /// </summary>
    public static (Document Document, TextPosition Caret) SetDropCap(this Document document, TextPosition at, DropCap? drop)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (at.Paragraph.Steps.Length != 1)
        {
            return (document, at);
        }

        // La letra que ya hay: el párrafo del cursor o el anterior.
        var index = at.Paragraph.Index;
        var letter = document.Blocks[index] is Paragraph { Format.DropCap: not null } ? index
            : index > 0 && document.Blocks[index - 1] is Paragraph { Format.DropCap: not null } ? index - 1
            : -1;
        if (letter >= 0)
        {
            var capital = (Paragraph)document.Blocks[letter];
            if (drop is not null)
            {
                return (document.ReplaceAt(BlockPath.Top(letter), Sized(capital with { Format = capital.Format with { DropCap = drop } }, document, drop)), at);
            }

            // Sin letra capital, vuelve al principio de su párrafo con el tamaño de este.
            var plain = capital with { Format = capital.Format with { DropCap = null }, Inlines = [.. capital.Inlines.Select(i => i is TextRun run ? run with { Format = run.Format with { Size = null } } : i)] };
            var joined = document.ReplaceAt(BlockPath.Top(letter), plain);
            if (letter + 1 >= joined.Blocks.Length || joined.Blocks[letter + 1] is not Paragraph)
            {
                return (joined, at); // Su párrafo ya no está: detrás no hay nada, o hay una tabla.
            }

            var end = new TextPosition(BlockPath.Top(letter), plain.PlainText.Length);
            var (merged, _) = joined.Delete(end, new TextPosition(BlockPath.Top(letter + 1), 0));
            return (merged, new TextPosition(BlockPath.Top(letter), 0));
        }

        if (drop is null || document.Blocks[index] is not Paragraph paragraph || paragraph.PlainText.Length == 0 || char.IsWhiteSpace(paragraph.PlainText[0]))
        {
            return (document, at);
        }

        var first = char.IsSurrogatePair(paragraph.PlainText, 0) ? 2 : 1;
        var (split, _) = document.SplitParagraph(new TextPosition(BlockPath.Top(index), first));
        var left = (Paragraph)split.Blocks[index];
        var right = (Paragraph)split.Blocks[index + 1];
        split = split.ReplaceAt(BlockPath.Top(index), Sized(left with { Format = left.Format with { DropCap = drop }, List = null }, split, drop));
        return (split.ReplaceAt(BlockPath.Top(index + 1), right with { Format = right.Format with { DropCap = null } }), new TextPosition(BlockPath.Top(index + 1), Math.Max(at.Offset - first, 0)));
    }

    /// <summary>La letra con el tamaño que ocupa sus líneas: unas 1,1 líneas del texto por cada una, como en Word.</summary>
    private static Paragraph Sized(Paragraph capital, Document document, DropCap drop)
    {
        var size = document.Styles.Resolve(capital).FontSize * ((drop.Lines * 1.1) + 0.1);
        return capital with { Inlines = [.. capital.Inlines.Select(i => i is TextRun run ? run with { Format = run.Format with { Size = Math.Round(size * 2) / 2 } } : i)] };
    }
}
