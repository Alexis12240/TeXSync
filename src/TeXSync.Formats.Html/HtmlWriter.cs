using System.Globalization;
using System.Net;
using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.Html;

/// <summary>
/// Escribe un trozo como HTML sencillo para pegarlo con formato en Word, un navegador u otro editor: títulos,
/// párrafos alineados, listas, texto con su letra, tamaño, color y estilo, tablas e imágenes incrustadas. El formato
/// de los estilos se escribe resuelto en cada fragmento, porque el que recibe no conoce los estilos del documento.
/// </summary>
/// <param name="equation">El OMML de una ecuación; sin él, va solo como código LaTeX.</param>
/// <param name="cropped">La parte de una imagen que deja ver su recorte, en PNG; sin él, va entera.</param>
internal sealed class HtmlWriter(Clipping clipping, Func<Equation, string>? equation, Func<Resource, ImageCrop, byte[]?>? cropped)
{
    public static string Write(Clipping clipping, Func<Equation, string>? equation = null, Func<Resource, ImageCrop, byte[]?>? cropped = null) => new HtmlWriter(clipping, equation, cropped).Write();

    private string Write()
    {
        var html = new StringBuilder();
        WriteBlocks(html, clipping.Blocks);
        return html.ToString();
    }

    private void WriteBlocks(StringBuilder html, IReadOnlyList<Block> blocks)
    {
        var styles = clipping.Styles;
        var open = new List<bool>(); // Listas abiertas, por nivel: numerada o de viñetas.
        void CloseLists(int depth)
        {
            while (open.Count > depth)
            {
                html.Append(open[^1] ? "</ol>" : "</ul>");
                open.RemoveAt(open.Count - 1);
            }
        }

        foreach (var block in blocks)
        {
            if (block is Paragraph listed && styles.ListOf(listed) is { } item)
            {
                var numbered = styles.Lists.GetValueOrDefault(item.List)?.IsNumbered(item.Level) ?? false;
                CloseLists(item.Level + 1);
                if (open.Count == item.Level + 1 && open[^1] != numbered)
                {
                    CloseLists(item.Level);
                }

                while (open.Count <= item.Level)
                {
                    html.Append(numbered ? "<ol>" : "<ul>");
                    open.Add(numbered);
                }

                html.Append("<li>");
                WriteInlines(html, listed);
                html.Append("</li>");
                continue;
            }

            CloseLists(0);
            switch (block)
            {
                case Paragraph paragraph:
                    WriteParagraph(html, paragraph);
                    break;
                case Table table:
                    WriteTable(html, table);
                    break;
                default:
                    html.Append("<p>").Append(Text(block.PlainText)).Append("</p>");
                    break;
            }
        }

        CloseLists(0);
    }

    private void WriteParagraph(StringBuilder html, Paragraph paragraph)
    {
        var style = clipping.Styles.Resolve(paragraph);
        var tag = style.HeadingLevel is >= 1 and <= 6 ? $"h{style.HeadingLevel}" : "p";
        var css = new List<string>();
        var alignment = paragraph.Alignment ?? style.Alignment;
        if (alignment != ParagraphAlignment.Left)
        {
            css.Add("text-align:" + alignment.ToString().ToLowerInvariant());
        }

        css.Add(Invariant($"margin:{style.SpaceBefore}pt 0 {style.SpaceAfter}pt {style.LeftIndent}pt"));
        if (style.FirstLineIndent != 0)
        {
            css.Add(Invariant($"text-indent:{style.FirstLineIndent}pt"));
        }

        html.Append('<').Append(tag).Append(" style=\"").Append(string.Join(';', css)).Append("\">");
        WriteInlines(html, paragraph);
        html.Append("</").Append(tag).Append('>');
    }

    private void WriteInlines(StringBuilder html, Paragraph paragraph)
    {
        var style = clipping.Styles.Resolve(paragraph);
        if (paragraph.Inlines.All(i => i.PlainText.Length == 0 && i is not (Image or Equation)))
        {
            html.Append("&nbsp;"); // Un párrafo vacío no desaparece al pegarlo.
            return;
        }

        foreach (var inline in paragraph.Inlines)
        {
            switch (inline)
            {
                case TextRun run when run.Text.Length > 0:
                    // Los vínculos de dentro del documento («#marcador») no llevan a ningún sitio en otro programa.
                    var address = run.Wrapper is { Kind: Wrapper.Link, Target: { Length: > 0 } target } && target[0] != '#' ? target : null;
                    html.Append(address is null ? string.Empty : $"<a href=\"{Text(address).Replace("\"", "&quot;", StringComparison.Ordinal)}\">");
                    WriteRun(html, run.Text, run.Format, style);
                    html.Append(address is null ? string.Empty : "</a>");
                    break;
                case Image image when clipping.Resources.Find(image.ResourceId) is { Bytes.IsEmpty: false } whole:
                    var resource = image.Crop is { } crop && cropped?.Invoke(whole, crop) is { } part ? new Resource("image/png", part) : whole;
                    html.Append(Invariant($"<img width=\"{Pixels(image.Width)}\" height=\"{Pixels(image.Height)}\" src=\"data:{resource.ContentType};base64,"))
                        .Append(Convert.ToBase64String(resource.Bytes.Span)).Append("\">");
                    break;
                case Equation formula:
                    if (equation is not null)
                    {
                        html.Append(OfficeMathHtml.Write(equation(formula), Invariant($"font-size:{style.FontSize}pt") + (style.Color is { } ink ? ";color:#" + ink : string.Empty))).Append(OfficeMathHtml.OthersStart);
                    }

                    WriteRun(html, formula.Display ? $"\\[{formula.Latex}\\]" : $"${formula.Latex}$", new RunFormat(Font: "Cambria Math"), style);
                    html.Append(equation is null ? string.Empty : OfficeMathHtml.OthersEnd);
                    break;
                case PreservedInline preserved when preserved.Text.Length > 0:
                    WriteRun(html, preserved.Text, default, style);
                    break;
            }
        }
    }

    private static void WriteRun(StringBuilder html, string text, RunFormat format, ParagraphStyle style)
    {
        var css = new List<string>();
        if ((format.Font ?? style.FontFamily) is { } font)
        {
            css.Add($"font-family:'{font.Replace("'", string.Empty, StringComparison.Ordinal)}'");
        }

        css.Add(Invariant($"font-size:{format.Size ?? style.FontSize}pt"));
        if ((format.Color ?? style.Color) is { } color)
        {
            css.Add("color:#" + color);
        }

        if (format.Highlight is { } highlight)
        {
            css.Add("background:#" + highlight);
        }

        if (format.SmallCaps)
        {
            css.Add("font-variant:small-caps");
        }

        if (format.AllCaps)
        {
            css.Add("text-transform:uppercase");
        }

        if (format.Underline && format.UnderlineKind switch
        {
            UnderlineKind.DoubleLine => "double",
            UnderlineKind.Dotted => "dotted",
            UnderlineKind.Dashed => "dashed",
            UnderlineKind.Wave => "wavy",
            _ => null,
        } is { } line)
        {
            css.Add("text-decoration-style:" + line);
        }

        var open = new StringBuilder("<span style=\"").Append(string.Join(';', css)).Append("\">");
        var close = new StringBuilder("</span>");
        void Wrap(bool on, string tag)
        {
            if (on)
            {
                open.Append('<').Append(tag).Append('>');
                close.Insert(0, $"</{tag}>");
            }
        }

        Wrap(format.Bold || (style.Bold && !format.Off.HasFlag(RunToggles.Bold)), "b");
        Wrap(format.Italic || style.Italic, "i");
        Wrap(format.Underline, "u");
        Wrap(format.Strike || format.DoubleStrike, "s");
        Wrap(format.Script == ScriptPosition.Superscript, "sup");
        Wrap(format.Script == ScriptPosition.Subscript, "sub");
        html.Append(open).Append(Text(text)).Append(close);
    }

    private void WriteTable(StringBuilder html, Table table)
    {
        html.Append("<table border=\"1\" cellspacing=\"0\" cellpadding=\"4\" style=\"border-collapse:collapse\">");
        for (var r = 0; r < table.Rows.Length; r++)
        {
            html.Append("<tr>");
            var column = 0;
            foreach (var cell in table.Rows[r].Cells)
            {
                if (cell.Merge != VerticalMerge.Continue)
                {
                    html.Append("<td");
                    if (cell.GridSpan > 1)
                    {
                        html.Append(Invariant($" colspan=\"{cell.GridSpan}\""));
                    }

                    if (cell.Merge == VerticalMerge.Restart && RowSpan(table, r, column) is > 1 and var span)
                    {
                        html.Append(Invariant($" rowspan=\"{span}\""));
                    }

                    if (cell.Shading is { } shading)
                    {
                        html.Append(" style=\"background:#").Append(shading).Append('"');
                    }

                    html.Append('>');
                    WriteBlocks(html, cell.Blocks);
                    html.Append("</td>");
                }

                column += cell.GridSpan;
            }

            html.Append("</tr>");
        }

        html.Append("</table>");
    }

    /// <summary>Filas que abarca una combinación vertical que empieza en la columna de rejilla <paramref name="column"/>.</summary>
    private static int RowSpan(Table table, int row, int column)
    {
        var span = 1;
        for (var r = row + 1; r < table.Rows.Length; r++)
        {
            var at = 0;
            var continues = false;
            foreach (var cell in table.Rows[r].Cells)
            {
                if (at == column)
                {
                    continues = cell.Merge == VerticalMerge.Continue;
                    break;
                }

                at += cell.GridSpan;
            }

            if (!continues)
            {
                break;
            }

            span++;
        }

        return span;
    }

    private static string Text(string text) =>
        WebUtility.HtmlEncode(text).Replace("\n", "<br>", StringComparison.Ordinal).Replace("\t", "&emsp;", StringComparison.Ordinal);

    private static int Pixels(Length length) => (int)Math.Round(length.Inches * 96);

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
