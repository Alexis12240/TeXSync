using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace TeXSync.Model;

/// <summary>Crear y modificar estilos de párrafo, como Inicio › Estilos de Word.</summary>
public static partial class Editing
{
    /// <summary>
    /// Sustituye un estilo por <paramref name="changed"/> (mismo <see cref="ParagraphStyle.Id"/>). Los estilos basados en
    /// él cambian también en lo que heredaban: cada propiedad que tenían igual que el estilo de antes toma el valor nuevo.
    /// </summary>
    public static Document ModifyStyle(this Document document, ParagraphStyle changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        var styles = document.Styles;
        if (changed.Id is not { } id || !styles.Paragraphs.TryGetValue(id, out var old))
        {
            return document;
        }

        // Lo que se cambia a mano en un estilo pasa a ser suyo: ya no lo hereda.
        changed = changed with { Own = old.Own | changed.Own | ParagraphStyle.Differences(old, changed) };
        var paragraphs = styles.Paragraphs.SetItem(id, changed);
        foreach (var (key, style) in styles.Paragraphs)
        {
            if (key != id && InheritsFrom(styles, style, id))
            {
                paragraphs = paragraphs.SetItem(key, Cascade(style, old, changed));
            }
        }

        var defaults = styles.DefaultParagraph.Id == id ? changed
            : InheritsFrom(styles, styles.DefaultParagraph, id) ? Cascade(styles.DefaultParagraph, old, changed)
            : styles.DefaultParagraph;
        return document with { Styles = styles with { Paragraphs = paragraphs, DefaultParagraph = defaults } };
    }

    /// <summary>
    /// Crea un estilo de párrafo rápido (aparece en la galería) con el nombre dado y el formato de <paramref name="format"/>,
    /// basado en el estilo <paramref name="basedOn"/>. Devuelve también su identificador, sacado del nombre.
    /// </summary>
    public static (Document Document, string Id) CreateStyle(this Document document, string name, ParagraphStyle format, string? basedOn)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(format);
        var styles = document.Styles;
        var stem = new StringBuilder();
        foreach (var c in name.Normalize(NormalizationForm.FormD))
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                stem.Append(c);
            }
        }

        var baseId = stem.Length == 0 ? "Estilo" : stem.ToString();
        var id = baseId;
        for (var n = 1; styles.Paragraphs.ContainsKey(id); n++)
        {
            id = baseId + n.ToString(CultureInfo.InvariantCulture);
        }

        var style = format with
        {
            Id = id,
            Name = name.Trim(),
            HeadingLevel = null,
            UnlistedLevel = null,
            Quick = true,
            Priority = 1,
            BasedOn = basedOn is not null && styles.Paragraphs.ContainsKey(basedOn) ? basedOn : styles.DefaultParagraph.Id,
        };
        style = style with { Own = style.BasedOn is { } parent && styles.Paragraphs.TryGetValue(parent, out var basis) ? ParagraphStyle.Differences(basis, style) : StyleProperties.All };
        return (document with { Styles = styles with { Paragraphs = styles.Paragraphs.Add(id, style) } }, id);
    }

    /// <summary>
    /// El formato de un párrafo como estilo, para crear uno a partir de la selección o actualizar el suyo para que
    /// coincida (sus sangrías, espaciado y alineación, y la letra de su primer texto).
    /// </summary>
    public static ParagraphStyle StyleOf(this Document document, Paragraph paragraph)
    {
        ArgumentNullException.ThrowIfNull(paragraph);
        var style = document.Styles.Resolve(paragraph) with { Alignment = paragraph.Alignment ?? document.Styles.Resolve(paragraph).Alignment };
        if (paragraph.Inlines.OfType<TextRun>().FirstOrDefault(r => r.Text.Length > 0) is { Format: var format })
        {
            style = style with
            {
                FontFamily = format.Font ?? style.FontFamily,
                FontSize = format.Size ?? style.FontSize,
                Bold = format.Bold || (style.Bold && !format.Off.HasFlag(RunToggles.Bold)),
                Italic = format.Italic || (style.Italic && !format.Off.HasFlag(RunToggles.Italic)),
                Color = format.Color ?? style.Color,
            };
        }

        return style;
    }

    /// <summary>Verdadero si <paramref name="style"/> hereda, directa o indirectamente, de <paramref name="id"/>.</summary>
    private static bool InheritsFrom(StyleSheet styles, ParagraphStyle style, string id)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var parent = style.BasedOn; parent is not null && seen.Add(parent); parent = styles.Paragraphs.GetValueOrDefault(parent)?.BasedOn)
        {
            if (parent == id)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Lleva a un estilo heredero los cambios de su antepasado en lo que heredaba: lo que no define él mismo y tenía igual.
    /// </summary>
    private static ParagraphStyle Cascade(ParagraphStyle style, ParagraphStyle old, ParagraphStyle changed)
    {
        var follows = ~style.Own & ~ParagraphStyle.Differences(style, old);
        bool F(StyleProperties property) => (follows & property) != 0;
        var line = F(StyleProperties.LineSpacing);
        return style with
        {
            FontFamily = F(StyleProperties.Font) ? changed.FontFamily : style.FontFamily,
            FontSize = F(StyleProperties.Size) ? changed.FontSize : style.FontSize,
            Bold = F(StyleProperties.Bold) ? changed.Bold : style.Bold,
            Italic = F(StyleProperties.Italic) ? changed.Italic : style.Italic,
            Color = F(StyleProperties.Color) ? changed.Color : style.Color,
            Alignment = F(StyleProperties.Alignment) ? changed.Alignment : style.Alignment,
            SpaceBefore = F(StyleProperties.SpaceBefore) ? changed.SpaceBefore : style.SpaceBefore,
            SpaceAfter = F(StyleProperties.SpaceAfter) ? changed.SpaceAfter : style.SpaceAfter,
            LineSpacing = line ? changed.LineSpacing : style.LineSpacing,
            ExactLineHeight = line ? changed.ExactLineHeight : style.ExactLineHeight,
            LeftIndent = F(StyleProperties.LeftIndent) ? changed.LeftIndent : style.LeftIndent,
            RightIndent = F(StyleProperties.RightIndent) ? changed.RightIndent : style.RightIndent,
            FirstLineIndent = F(StyleProperties.FirstLineIndent) ? changed.FirstLineIndent : style.FirstLineIndent,
        };
    }
}
