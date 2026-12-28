using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TeXSync.Model;
using D = DocumentFormat.OpenXml.Drawing;

namespace TeXSync.Formats.Pptx;

/// <content>El texto: párrafos y tramos. Solo se escribe lo que cambió respecto a lo leído o, si es nuevo, a lo que hereda.</content>
internal sealed partial class SlideWriter
{
    /// <summary>Un cuerpo de texto (<c>p:txBody</c>, <c>a:txBody</c>) con otros párrafos.</summary>
    private string Body(XElement body, IReadOnlyList<Block> blocks, TextLevel[] levels)
    {
        var span = XmlSpans.Of(body);
        var edits = new TextEdits(_from!.Xml);
        var paragraphs = Paragraphs(blocks);
        var originals = body.Elements(A + "p").ToList();
        if (paragraphs.Count == originals.Count && paragraphs.Zip(originals).All(p => NodeOf(p.First)?.Element == p.Second))
        {
            foreach (var (paragraph, original) in paragraphs.Zip(originals))
            {
                edits.Replace(original, ParagraphXml(paragraph, levels, body));
            }
        }
        else
        {
            var text = string.Concat(paragraphs.Select(p => ParagraphXml(p, levels, body)));
            if (originals.Count > 0)
            {
                edits.Replace(XmlSpans.Of(originals[0]).Start, XmlSpans.Of(originals[^1]).End, text);
            }
            else if (!span.IsEmpty)
            {
                edits.Replace(span.CloseStart, span.CloseStart, text);
            }
        }

        return edits.Apply(span.Start, span.End);
    }

    /// <summary>Los párrafos de un texto; PowerPoint no admite otra cosa, así que una tabla va como sus párrafos. Al menos uno.</summary>
    private static List<Paragraph> Paragraphs(IEnumerable<Block> blocks)
    {
        var paragraphs = Flatten(blocks).ToList();
        return paragraphs.Count > 0 ? paragraphs : [new Paragraph(null, [])];

        static IEnumerable<Paragraph> Flatten(IEnumerable<Block> blocks) => blocks.SelectMany(b => b switch
        {
            Paragraph paragraph => [paragraph],
            Table table => Flatten(table.Rows.SelectMany(r => r.Cells).SelectMany(c => c.Blocks)),
            _ => [new Paragraph(null, [new TextRun(b.PlainText)])],
        });
    }

    /// <summary>El nodo original de un párrafo, tramo, fila o celda, si es de la diapositiva de la que se copia.</summary>
    private SlideNode? NodeOf(Node node) => _source.Find(node) is { } found && found.Part == _from && found.Snapshot is Node ? found : null;

    private string Slice(XElement element)
    {
        var span = XmlSpans.Of(element);
        return _from!.Xml[span.Start..span.End];
    }

    /// <summary>
    /// Lo que hereda un párrafo, con qué valores se ve y su nivel. Un párrafo con el estilo de su nivel no añade nada; con el
    /// de otro texto o con uno retocado, la diferencia va como formato directo.
    /// </summary>
    /// <param name="read">Como se leyó, sin contar los cambios de los estilos.</param>
    private ParagraphLook Look(Paragraph paragraph, TextLevel[] levels, bool read = false)
    {
        var known = _source.Styles.TryGetValue(paragraph.StyleId ?? string.Empty, out var style);
        var item = paragraph.List is { List: > 0 } own ? own : (ListItem?)null;
        var number = Math.Clamp(item?.Level ?? (known ? style.Number : 0), 0, 8);
        var inherited = levels[number];
        var shown = !known || (!read && _restyled.Contains(paragraph.StyleId!))
            ? paragraph.StyleId is null ? inherited : TextLevel.Of(_document.Styles.Resolve(paragraph.StyleId)) with { Bullet = inherited.Bullet, BulletFont = inherited.BulletFont }
            : style.Shown == levels[style.Number] ? inherited : style.Shown;

        var format = paragraph.Format;
        shown = shown with
        {
            Alignment = paragraph.Alignment ?? shown.Alignment,
            Before = format.SpaceBefore ?? shown.Before,
            BeforeShare = format.SpaceBefore is null ? shown.BeforeShare : null,
            After = format.SpaceAfter ?? shown.After,
            AfterShare = format.SpaceAfter is null ? shown.AfterShare : null,
        };
        if (format.LineSpacing is not null || format.ExactLineHeight is not null || format.MinimumLineHeight is not null)
        {
            shown = shown with { LineSpacing = format.LineSpacing, LineHeight = format.ExactLineHeight ?? format.MinimumLineHeight };
        }

        if (paragraph.List is not null)
        {
            if (item is null)
            {
                shown = shown with { Bullet = Bullet.None };
            }
            else if (_document.Styles.Lists.GetValueOrDefault(item.Value.List)?.Level(number) is { } level && level != inherited.ToListLevel(number))
            {
                var bullet = level.Format is NumberFormat.Bullet or NumberFormat.None
                    ? new Bullet(level.Format, level.Text)
                    : new Bullet(level.Format, NumberMark().Replace(level.Text, "%"), level.Start);
                shown = shown with { Bullet = bullet, BulletFont = level.Font, Left = level.LeftIndent ?? shown.Left, Indent = level.FirstLineIndent ?? shown.Indent };
            }
        }

        return new ParagraphLook(inherited, shown with
        {
            Left = format.LeftIndent ?? shown.Left,
            Right = format.RightIndent ?? shown.Right,
            Indent = format.FirstLineIndent ?? shown.Indent,
        }, number);
    }

    /// <summary>Lo que hereda un párrafo, los valores con que se ve y su nivel.</summary>
    private readonly record struct ParagraphLook(TextLevel Inherited, TextLevel Shown, int Number);

    [GeneratedRegex("%[1-9]")]
    private static partial Regex NumberMark();

    private string ParagraphXml(Paragraph paragraph, TextLevel[] levels, XElement scope)
    {
        var node = NodeOf(paragraph);
        var snapshot = node?.Snapshot as Paragraph;
        if (snapshot is not null && snapshot.Fingerprint == paragraph.Fingerprint && !_restyled.Contains(paragraph.StyleId ?? string.Empty))
        {
            return Slice(node!.Element);
        }

        var now = Look(paragraph, levels);
        var old = snapshot is null ? new ParagraphLook(now.Inherited, now.Inherited, 0) : Look(snapshot, levels, read: true);
        var text = new StringBuilder("<a:p>").Append(ParagraphProperties(node?.Element.Element(A + "pPr"), old, now, node?.Element ?? scope));
        foreach (var inline in paragraph.Inlines)
        {
            text.Append(InlineXml(inline, snapshot is null ? now.Shown : old.Shown, now, scope));
        }

        if (node?.Element.Element(A + "endParaRPr") is { } end)
        {
            text.Append(Slice(end));
        }

        return Fragments.Declare(text.Append("</a:p>").ToString(), scope);
    }

    private static string ParagraphProperties(XElement? original, ParagraphLook old, ParagraphLook now, XElement scope)
    {
        var element = original is null ? new XElement(A + "pPr") : Fragments.Copy(original);
        var (inherited, before, after) = (now.Inherited, old.Shown, now.Shown);
        if (old.Number != now.Number)
        {
            element.SetAttributeValue("lvl", now.Number == 0 ? null : now.Number);
            before = original is null ? inherited : before;
        }

        Attribute("algn", before.Alignment, after.Alignment, inherited.Alignment, v => TextLevel.AlignmentValue(v));
        Attribute("marL", before.Left ?? 0, after.Left ?? 0, inherited.Left ?? 0, Emu);
        Attribute("marR", before.Right ?? 0, after.Right ?? 0, inherited.Right ?? 0, Emu);
        Attribute("indent", before.Indent ?? 0, after.Indent ?? 0, inherited.Indent ?? 0, Emu);
        Spacing("lnSpc", (before.LineSpacing, before.LineHeight), (after.LineSpacing, after.LineHeight), (inherited.LineSpacing, inherited.LineHeight));
        Spacing("spcBef", (before.BeforeShare, before.Before), (after.BeforeShare, after.Before), (inherited.BeforeShare, inherited.Before));
        Spacing("spcAft", (before.AfterShare, before.After), (after.AfterShare, after.After), (inherited.AfterShare, inherited.After));

        if ((before.Bullet ?? Bullet.None) != (after.Bullet ?? Bullet.None) || before.BulletFont != after.BulletFont)
        {
            element.Elements().Where(e => e.Name.LocalName is "buNone" or "buChar" or "buAutoNum" or "buBlip" or "buFont" or "buFontTx").Remove();
            var bullet = after.Bullet ?? Bullet.None;
            if (bullet != (inherited.Bullet ?? Bullet.None) || after.BulletFont != inherited.BulletFont)
            {
                if (bullet.Format != NumberFormat.None)
                {
                    SchemaOrder.Set<D.ParagraphProperties>(element, A + "buFont", new XElement(A + "buFont", new XAttribute("typeface", after.BulletFont ?? "Arial")));
                }

                var mark = bullet.Format switch
                {
                    NumberFormat.None => new XElement(A + "buNone"),
                    NumberFormat.Bullet => new XElement(A + "buChar", new XAttribute("char", bullet.Text)),
                    _ => new XElement(A + "buAutoNum", new XAttribute("type", TextLevel.AutoNumber(new ListLevel(bullet.Format, bullet.Text))), bullet.Start == 1 ? null : new XAttribute("startAt", bullet.Start)),
                };
                SchemaOrder.Set<D.ParagraphProperties>(element, mark.Name, mark);
            }
        }

        if (original is null)
        {
            // Un párrafo nuevo con el aspecto de otro lleva también lo que el modelo no edita.
            if (after.Tabs != inherited.Tabs)
            {
                SchemaOrder.Set<D.ParagraphProperties>(element, A + "tabLst", new XElement(A + "tabLst", (after.Tabs ?? string.Empty).Split('|', StringSplitOptions.RemoveEmptyEntries).Select(t => t.Split(' '))
                    .Select(t => new XElement(A + "tab", new XAttribute("pos", t[0]), new XAttribute("algn", t[1])))));
            }

            Attribute("defTabSz", inherited.DefaultTab, after.DefaultTab, inherited.DefaultTab, v => v is { } tab ? Emu(tab) : null);
        }

        return Written(element, original, scope);

        static object Emu(double points) => Length.FromPoints(points).Emu;

        void Attribute<T>(string name, T was, T value, T base_, Func<T, object?> write)
        {
            if (!Same(was, value))
            {
                element.SetAttributeValue(name, Same(value, base_) ? null : write(value));
            }
        }

        void Spacing(string name, (double? Share, double? Points) was, (double? Share, double? Points) value, (double? Share, double? Points) base_)
        {
            if (was == value)
            {
                return;
            }

            SchemaOrder.Set<D.ParagraphProperties>(element, A + name, value == base_ ? null : new XElement(A + name, value.Points is { } points
                ? new XElement(A + "spcPts", new XAttribute("val", (long)Math.Round(points * 100)))
                : new XElement(A + "spcPct", new XAttribute("val", (long)Math.Round((value.Share ?? (name == "lnSpc" ? 1 : 0)) * 100_000)))));
        }
    }

    private static bool Same<T>(T a, T b) => a is double x && b is double y ? Math.Abs(x - y) < 0.005 : EqualityComparer<T>.Default.Equals(a, b);

    /// <summary>Un elemento de propiedades: el texto original si no cambió, nada si es nuevo y está vacío.</summary>
    private static string Written(XElement element, XElement? original, XElement scope) =>
        original is null && !element.HasAttributes && !element.HasElements ? string.Empty : Fragments.Write(element, original?.Parent ?? scope);

    /// <param name="was">Valores con que se veía el párrafo al leerlo.</param>
    private string InlineXml(Inline inline, TextLevel was, ParagraphLook paragraph, XElement scope)
    {
        var node = NodeOf(inline);
        var snapshot = node?.Snapshot as Inline;
        if (snapshot is not null && snapshot.Fingerprint == inline.Fingerprint && Target(snapshot) == Target(inline) && (was.Size, was.Bold, was.Italic, was.Color, was.Font) == (paragraph.Shown.Size, paragraph.Shown.Bold, paragraph.Shown.Italic, paragraph.Shown.Color, paragraph.Shown.Font))
        {
            return Slice(node!.Element);
        }

        switch (inline)
        {
            case TextRun run:
                var properties = node?.Element.Element(A + "rPr");
                var read = snapshot as TextRun;
                string Properties(string name) => RunProperties(name, properties, read is null ? null : (was.With(read.Format), Target(read)), run.Format, Target(run), paragraph, node?.Element ?? scope);
                var output = new StringBuilder();
                foreach (var (line, index) in run.Text.Split('\n').Select((l, i) => (l, i)))
                {
                    if (index > 0)
                    {
                        output.Append("<a:br>").Append(Properties("rPr")).Append("</a:br>");
                    }

                    if (line.Length > 0)
                    {
                        output.Append("<a:r>").Append(Properties("rPr")).Append("<a:t>").Append(Escape.Text(Clean(line))).Append("</a:t></a:r>");
                    }
                }

                return output.ToString();
            case Equation equation when equation.Latex.Trim().Length > 0:
                return $"<a14:m xmlns:a14=\"{Math2010}\">{LatexToOmml.Convert(equation.Latex, equation.Display)}</a14:m>";
            case PreservedInline field when node?.Element is { } element && element.Name == A + "fld":
                var edits = new TextEdits(_from!.Xml);
                var old = (snapshot as PreservedInline)?.Format ?? default;
                var changed = RunProperties("rPr", element.Element(A + "rPr"), (was.With(old), null), field.Format, null, paragraph, element);
                if (element.Element(A + "rPr") is { } own)
                {
                    edits.Replace(own, changed);
                }
                else
                {
                    var open = XmlSpans.Of(element).OpenEnd;
                    edits.Replace(open, open, changed);
                }

                // El número de una diapositiva movida.
                if (field.Text != (snapshot as PreservedInline)?.Text && element.Element(A + "t") is { } shown)
                {
                    edits.Replace(shown, $"<a:t>{Escape.Text(field.Text)}</a:t>");
                }

                var span = XmlSpans.Of(element);
                return edits.Apply(span.Start, span.End);
            case PreservedInline { Kind: Slides.NumberField } number:
                return $"<a:fld id=\"{{B6F15528-21DE-4FAA-801E-634DDDAF4B2B}}\" type=\"slidenum\">{RunProperties("rPr", null, null, number.Format, null, paragraph, scope)}<a:t>{Escape.Text(number.Text)}</a:t></a:fld>";
            default:
                return inline.PlainText.Length == 0 ? string.Empty : $"<a:r><a:t>{Escape.Text(Clean(inline.PlainText))}</a:t></a:r>";
        }
    }

    private const string Math2010 = "http://schemas.microsoft.com/office/drawing/2010/main";

    /// <summary>Sin los caracteres de control que XML no admite.</summary>
    private static string Clean(string text) => text.Any(c => c < ' ' && c != '\t') ? new string([.. text.Where(c => c >= ' ' || c == '\t')]) : text;

    private static string? Target(Inline inline)
    {
        for (var wrapper = inline.Wrapper; wrapper is not null; wrapper = wrapper.Outer)
        {
            if (wrapper is { Kind: Wrapper.Link, Target: { Length: > 0 } target } && !target.StartsWith('#'))
            {
                return target;
            }
        }

        return null;
    }

    /// <summary>Escribe el relleno, la línea y los efectos de unas letras que cambian de aspecto.</summary>
    private static void WritePaint(XElement element, Shape? before, Shape? after, string? color)
    {
        var plain = new Shape(default, default, []) { Fill = color ?? "000000", Line = null };
        var (was, now) = (before ?? plain, after ?? plain);
        static string? Fill(Shape look) => look is { Pattern: null, FillPicture: null } ? DrawingWriter.Fill(look, _ => throw new NotSupportedException()) : null;
        if (Fill(now) is { } fill && fill != Fill(was))
        {
            element.Elements().Where(e => e.Name.LocalName is "solidFill" or "gradFill" or "noFill" or "pattFill" or "blipFill" or "grpFill").Remove();
            var written = DrawingWriter.Parse(fill)[0];
            SchemaOrder.Set<D.RunProperties>(element, written.Name, written);
        }

        if (DrawingWriter.Line(now) is var line && line != DrawingWriter.Line(was))
        {
            SchemaOrder.Set<D.RunProperties>(element, A + "ln", DrawingWriter.Parse(line)[0]);
        }

        if (was.Effects != now.Effects)
        {
            SchemaOrder.Set<D.RunProperties>(element, A + "effectLst", DrawingWriter.Parse(DrawingWriter.Effects(now.Effects)).Find(e => e.Name.LocalName == "effectLst") ?? new XElement(A + "effectLst"));
        }
    }

    /// <param name="old">Valores y vínculo con los que se leyó; <c>null</c> si es nuevo.</param>
    private string RunProperties(string name, XElement? original, (TextLevel Shown, string? Link)? old, RunFormat format, string? link,
        ParagraphLook paragraph, XElement scope)
    {
        var element = original is null ? new XElement(A + name) : Fragments.Copy(original);
        var inherited = paragraph.Inherited;
        var after = paragraph.Shown.With(format);
        var before = old?.Shown ?? inherited;

        // El color y el subrayado de un vínculo los pone PowerPoint.
        if (link is not null && old?.Link is null)
        {
            after = after with { Color = before.Color, Underlined = before.Underlined, Underline = before.Underline };
        }

        Set("sz", before.Size, after.Size, inherited.Size, v => v is { } size ? (long)Math.Round(size * 100) : null);
        Set("b", before.Bold == true, after.Bold == true, inherited.Bold == true, v => v ? "1" : "0");
        Set("i", before.Italic == true, after.Italic == true, inherited.Italic == true, v => v ? "1" : "0");
        Set("u", Underline(before), Underline(after), Underline(inherited), v => v is null ? "none" : TextLevel.UnderlineValue(v));
        Set("strike", before.Strike ?? 0, after.Strike ?? 0, inherited.Strike ?? 0, v => v switch { 1 => "sngStrike", 2 => "dblStrike", _ => "noStrike" });
        Set("baseline", before.Script ?? default, after.Script ?? default, inherited.Script ?? default, v => v switch { ScriptPosition.Superscript => 30_000, ScriptPosition.Subscript => -25_000, _ => 0 });
        Set("cap", before.Caps ?? 0, after.Caps ?? 0, inherited.Caps ?? 0, v => v switch { 1 => "small", 2 => "all", _ => "none" });
        Set("spc", before.LetterSpacing ?? 0, after.LetterSpacing ?? 0, inherited.LetterSpacing ?? 0, v => (long)Math.Round(v * 100));

        if (before.Color != after.Color)
        {
            element.Elements().Where(e => e.Name.LocalName is "solidFill" or "gradFill" or "noFill" or "pattFill" or "blipFill" or "grpFill").Remove();
            SchemaOrder.Set<D.RunProperties>(element, A + "solidFill", after.Color is null || after.Color == inherited.Color ? null : Solid("solidFill", after.Color));
        }

        if (before.Seen is var was && TextLevel.Seeing(format, after.Color) is var seen && was != seen)
        {
            WritePaint(element, was?.Look, seen?.Look, after.Color);
        }

        if (before.Highlight != after.Highlight)
        {
            SchemaOrder.Set<D.RunProperties>(element, A + "highlight", after.Highlight is null || after.Highlight == inherited.Highlight ? null : Solid("highlight", after.Highlight));
        }

        if (before.Font != after.Font)
        {
            var own = after.Font is null || after.Font == inherited.Font ? null : after.Font;
            SchemaOrder.Set<D.RunProperties>(element, A + "latin", own is null ? null : new XElement(A + "latin", new XAttribute("typeface", own)));
            if (element.Element(A + "cs") is not null || own is not null)
            {
                SchemaOrder.Set<D.RunProperties>(element, A + "cs", own is null ? null : new XElement(A + "cs", new XAttribute("typeface", own)));
            }
        }

        if (old?.Link != link)
        {
            SchemaOrder.Set<D.RunProperties>(element, A + "hlinkClick", link is null ? null : new XElement(A + "hlinkClick", new XAttribute(R + "id", Fresh(_parts.LinkFor(link)))));
        }

        if (original is null)
        {
            return Written(element, null, scope);
        }

        return XNode.DeepEquals(element, original) ? Slice(original) : Written(element, original, scope);

        static UnderlineKind? Underline(TextLevel level) => level.Underlined == true ? level.Underline ?? UnderlineKind.Line : null;

        static XElement Solid(string element, string color) => new(A + element, new XElement(A + "srgbClr", new XAttribute("val", color)));

        void Set<T>(string attribute, T was, T value, T base_, Func<T, object?> write)
        {
            if (!Same(was, value))
            {
                element.SetAttributeValue(attribute, Same(value, base_) ? null : write(value));
            }
        }
    }
}
