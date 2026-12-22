using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>Bibliotecas de viñetas y de numeración, como las flechas de los botones Viñetas y Numeración de Word.</summary>
public static partial class Editing
{
    /// <summary>Viñetas de la biblioteca: el símbolo, que se dibuja con la letra del párrafo.</summary>
    public static ImmutableArray<string> BulletLibrary { get; } = ["•", "○", "■", "◆", "➤", "✓", "–", "★"];

    /// <summary>Formatos de número de la biblioteca: la clase de número y el texto del nivel, con <c>%1</c> donde va el número.</summary>
    public static ImmutableArray<(NumberFormat Format, string Text)> NumberingLibrary { get; } =
    [
        (NumberFormat.Arabic, "%1."), (NumberFormat.Arabic, "%1)"), (NumberFormat.UpperRoman, "%1."), (NumberFormat.UpperLetter, "%1."),
        (NumberFormat.LowerLetter, "%1)"), (NumberFormat.LowerLetter, "%1."), (NumberFormat.LowerRoman, "%1."),
    ];

    /// <summary>
    /// Da a la lista del primer párrafo de la selección, en su nivel, la viñeta o el formato de número elegido; todos sus
    /// elementos cambian, como en Word. Fuera de una lista, pone los párrafos en una nueva con ese formato.
    /// <paramref name="text"/> es la viñeta o el texto del nivel con <c>%1</c> donde va el número.
    /// </summary>
    public static Document SetListFormat(this Document document, TextPosition from, TextPosition to, NumberFormat format, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var styles = document.Styles;
        var start = from <= to ? from : to;
        var current = styles.ListOf(document.ParagraphAt(start.Paragraph));
        var level = current is { List: > 0 } item ? item.Level : 0;
        var numbered = format is not (NumberFormat.Bullet or NumberFormat.None);
        var id = styles.Lists.IsEmpty ? 1 : styles.Lists.Keys.Max() + 1;
        var source = current is { List: > 0 } c && styles.Lists.GetValueOrDefault(c.List) is { } definition ? definition : ListDefinition.Default(numbered, -id);
        var defaults = ListDefinition.Default(numbered, -id);
        var levels = source.Levels.Length > level ? source.Levels : defaults.Levels;
        var changed = levels[level] with
        {
            Format = format,
            Text = text.Replace("%1", "%" + (level + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal),
            Font = null,
            Alignment = format is NumberFormat.LowerRoman or NumberFormat.UpperRoman ? ParagraphAlignment.Right : ParagraphAlignment.Left,
        };
        document = document with { Styles = styles with { Lists = styles.Lists.SetItem(id, new ListDefinition(-id, levels.SetItem(level, changed))) } };

        var direct = document.ParagraphAt(start.Paragraph).List is { List: > 0 } own ? own.List : (int?)null;
        if (direct is { } old)
        {
            // La lista entera pasa a la nueva: sigue numerando igual y cambia en todos sus elementos.
            foreach (var path in document.AllParagraphs().ToList())
            {
                if (document.ParagraphAt(path) is { List: { } member } paragraph && member.List == old)
                {
                    document = document.ReplaceAt(path, paragraph with { List = member with { List = id } });
                }
            }

            return document;
        }

        return document.ChangeParagraphs(from, to, p => p with { List = new ListItem(id, level) });
    }
}
