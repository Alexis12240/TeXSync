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
                Bold = format.Bold || style.Bold,
                Italic = format.Italic || style.Italic,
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

    /// <summary>Lleva a un estilo heredero los cambios de su antepasado en lo que tenía igual.</summary>
    private static ParagraphStyle Cascade(ParagraphStyle style, ParagraphStyle old, ParagraphStyle changed) => style with
    {
        FontFamily = style.FontFamily == old.FontFamily ? changed.FontFamily : style.FontFamily,
        FontSize = style.FontSize.Equals(old.FontSize) ? changed.FontSize : style.FontSize,
        Bold = style.Bold == old.Bold ? changed.Bold : style.Bold,
        Italic = style.Italic == old.Italic ? changed.Italic : style.Italic,
        Color = style.Color == old.Color ? changed.Color : style.Color,
        Alignment = style.Alignment == old.Alignment ? changed.Alignment : style.Alignment,
        SpaceBefore = style.SpaceBefore.Equals(old.SpaceBefore) ? changed.SpaceBefore : style.SpaceBefore,
        SpaceAfter = style.SpaceAfter.Equals(old.SpaceAfter) ? changed.SpaceAfter : style.SpaceAfter,
        LineSpacing = style.LineSpacing.Equals(old.LineSpacing) && style.ExactLineHeight == old.ExactLineHeight ? changed.LineSpacing : style.LineSpacing,
        ExactLineHeight = style.LineSpacing.Equals(old.LineSpacing) && style.ExactLineHeight == old.ExactLineHeight ? changed.ExactLineHeight : style.ExactLineHeight,
        LeftIndent = style.LeftIndent.Equals(old.LeftIndent) ? changed.LeftIndent : style.LeftIndent,
        RightIndent = style.RightIndent.Equals(old.RightIndent) ? changed.RightIndent : style.RightIndent,
        FirstLineIndent = style.FirstLineIndent.Equals(old.FirstLineIndent) ? changed.FirstLineIndent : style.FirstLineIndent,
    };
}
