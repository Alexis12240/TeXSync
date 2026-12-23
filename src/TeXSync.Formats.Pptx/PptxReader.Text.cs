using System.Collections.Immutable;
using System.Globalization;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.Pptx;

/// <content>El texto de las formas: niveles heredados, párrafos y tramos.</content>
internal sealed partial class PptxReader
{
    private static readonly XNamespace M = OmmlToLatex.MathNamespace;

    /// <summary>Los nueve niveles con los valores por defecto de la presentación.</summary>
    private TextLevel[] Defaults(SlideLook look)
    {
        var plain = new TextLevel { Size = 18, Font = look.Text.Minor, Color = look.Colors.GetValueOrDefault("tx1") };
        return Over([.. Enumerable.Repeat(plain, 9)], _presentation.Element(P + "defaultTextStyle"), look.Text);
    }

    /// <summary>Unos niveles con una lista de estilos (<c>a:lstStyle</c>, <c>p:bodyStyle</c>...) encima.</summary>
    private static TextLevel[] Over(TextLevel[] levels, XElement? list, TextLook look) => list is null || !list.HasElements ? levels
        : [.. levels.Select((level, i) => level.With(list.Element(A + "defPPr"), look).With(list.Element(A + string.Create(CultureInfo.InvariantCulture, $"lvl{i + 1}pPr")), look))];

    /// <summary>
    /// Los niveles que hereda el texto de una forma: los de la presentación, los del patrón para su papel, los de los
    /// marcadores de los que hereda, el color y la fuente del estilo de la forma, y los suyos.
    /// </summary>
    private TextLevel[] Levels(XElement shape, Context context)
    {
        var look = context.Look.Text;
        var levels = Defaults(context.Look);
        if (PptxNames.Placeholder(shape) is { } placeholder)
        {
            var styles = context.Master.Root.Element(P + "txStyles");
            levels = Over(levels, styles?.Element(P + PptxNames.Family((string?)placeholder.Attribute("type")) switch
            {
                "title" => "titleStyle",
                "body" => "bodyStyle",
                _ => "otherStyle",
            }), look);
            foreach (var ancestor in Enumerable.Reverse(Ancestors(placeholder, context)))
            {
                levels = Over(levels, ancestor.Element(P + "txBody")?.Element(A + "lstStyle"), look);
            }
        }

        if (shape.Element(P + "style")?.Element(A + "fontRef") is { } reference)
        {
            var color = look.Color(reference.Elements().FirstOrDefault());
            var font = (string?)reference.Attribute("idx") switch { "major" => look.Major, "minor" => look.Minor, _ => null };
            levels = [.. levels.Select(l => l with { Color = color ?? l.Color, Font = font ?? l.Font })];
        }

        return Over(levels, shape.Element(P + "txBody")?.Element(A + "lstStyle"), look);
    }

    private ImmutableArray<Block> ReadBody(XElement body, TextLevel[] levels, SlideRole role, Context context) =>
        [.. body.Elements(A + "p").Select(p => (Block)ReadParagraph(p, levels, role, context))];

    private Paragraph ReadParagraph(XElement element, TextLevel[] levels, SlideRole role, Context context)
    {
        var properties = element.Element(A + "pPr");
        var number = (int)Math.Clamp(Measures.Integer((string?)properties?.Attribute("lvl")) ?? 0, 0, 8);
        var style = levels[number];
        // Un tramo no puede quitar la negrita de su estilo: si el archivo lo hace, el estilo es el mismo sin ella.
        bool Off(string name) => element.Elements(A + "r").Any(r => (string?)r.Element(A + "rPr")?.Attribute(name) is "0" or "false");
        var plain = style with { Bold = style.Bold == true && Off("b") ? false : style.Bold, Italic = style.Italic == true && Off("i") ? false : style.Italic };
        var own = plain == style ? levels : [.. levels.Select((l, i) => i == number ? plain : l)];
        var shown = style.With(properties, context.Look.Text);

        var inlines = ImmutableArray.CreateBuilder<Inline>();
        foreach (var child in element.Elements())
        {
            if (ReadInline(child, shown, plain, context) is { } inline)
            {
                inlines.Add(Remember(inline, child, context));
            }
        }

        var paragraph = new Paragraph(_styles.Style(own, number, role), inlines.ToImmutable())
        {
            Alignment = shown.Alignment == style.Alignment ? null : shown.Alignment,
            List = shown.Bullet == style.Bullet && shown.BulletFont == style.BulletFont ? null
                : shown.Bullet is not { Format: not NumberFormat.None } ? ListItem.None
                : new ListItem(_styles.List([.. levels.Select((l, i) => i == number ? shown : l)]), number),
            Format = shown.FormatOver(style),
        };
        return Remember(paragraph, element, context);
    }

    /// <summary>El nodo con su elemento original, si es de una diapositiva.</summary>
    private T Remember<T>(T node, XElement original, Context context, TextLevel[]? levels = null)
        where T : Node
    {
        if (context.Slide is not { } slide)
        {
            return node;
        }

        var key = _source.Add(new SlideNode(slide, original) { Snapshot = node, Levels = levels }).Key;
        return (T)(node with { Origin = new Origin(key, node.Fingerprint) });
    }

    /// <param name="shown">Formato del texto del párrafo, con lo que dice el párrafo.</param>
    /// <param name="style">Formato del estilo del párrafo.</param>
    private static Inline? ReadInline(XElement element, TextLevel shown, TextLevel style, Context context)
    {
        var properties = element.Element(A + "rPr");
        var format = shown.WithRun(properties, context.Look.Text).Over(style);
        switch (element.Name.LocalName)
        {
            case "r" when element.Name.Namespace == A:
                var run = new TextRun(element.Element(A + "t")?.Value ?? string.Empty, format);
                return (string?)properties?.Element(A + "hlinkClick")?.Attribute(R + "id") is { Length: > 0 } id && context.Index.Link(id) is { } address
                    ? run with
                    {
                        Wrapper = new Wrapper(Wrapper.Link) { Target = address },
                        Format = format with { Color = context.Look.Colors.GetValueOrDefault("hlink") ?? format.Color, Underline = true },
                    }
                    : run;
            case "br" when element.Name.Namespace == A:
                return new TextRun("\n", format);
            case "fld" when element.Name.Namespace == A:
                var type = (string?)element.Attribute("type") ?? "fld";
                var text = type == "slidenum" && context.Slide is not null ? context.Number.ToString(CultureInfo.InvariantCulture) : element.Element(A + "t")?.Value ?? string.Empty;
                return new PreservedInline(type, text) { Format = format };
            case "pPr" or "endParaRPr":
                return null;
            default:
                // Una ecuación (a14:m), sola o dentro de un mc:AlternateContent.
                var math = element.DescendantsAndSelf().FirstOrDefault(e => e.Name == M + "oMathPara" || e.Name == M + "oMath");
                return math is not null && OmmlToLatex.Convert(new XElement(math)) is { } latex
                    ? new Equation(latex, math.Name == M + "oMathPara")
                    : new PreservedInline(element.Name.LocalName, math is null ? string.Empty : string.Concat(math.Descendants(M + "t").Select(t => t.Value)));
        }
    }
}
