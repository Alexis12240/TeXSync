using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.OpenXml;

/// <summary>El relleno, el contorno y los efectos de unas letras (<c>a:rPr</c>, o los elementos <c>w14</c> de Word).</summary>
internal static class TextPaints
{
    private static readonly XNamespace A = OfficeNames.Drawing;

    /// <summary>El aspecto de unas propiedades de texto con los nombres de DrawingML; <c>null</c> si es un color liso.</summary>
    /// <param name="color">Color del texto, el primero de su relleno.</param>
    public static TextPaint? Read(XElement properties, DrawingReader reader, string? color)
    {
        ArgumentNullException.ThrowIfNull(properties);
        var look = reader.Look(properties);
        var filled = properties.Elements().Any(e => e.Name == A + "noFill" || e.Name == A + "gradFill" || e.Name == A + "pattFill" || e.Name == A + "blipFill") || look.FillOpacity < 1
            || (look.Fill is { } fill && color is not null && fill != color);
        return filled || look.Line is not null || look.LineGradient is not null || look.Effects is not null ? new TextPaint(look, filled, color) : null;
    }

    /// <summary>
    /// Un efecto de texto de Word 2010 como el de DrawingML que le corresponde. Sus atributos llevan espacio de nombres, y su
    /// <c>alpha</c> dice lo transparente y no lo opaco.
    /// </summary>
    public static XElement? FromWord(XElement effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        static XElement Plain(XElement element) => new(
            A + element.Name.LocalName,
            element.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => new XAttribute(
                a.Name.LocalName,
                element.Name.LocalName == "alpha" && Measures.Integer(a.Value) is { } clear ? (100_000 - clear).ToString(System.Globalization.CultureInfo.InvariantCulture) : a.Value)),
            element.Elements().Select(Plain));
        var plain = Plain(effect);
        switch (effect.Name.LocalName)
        {
            case "textOutline":
                plain.Name = A + "ln";
                return plain;
            case "textFill":
                return plain.Elements().FirstOrDefault();
            case "shadow":
                plain.Name = A + "outerShdw";
                return plain;
            case "glow" or "reflection":
                return plain;
            case "props3d":
                plain.Name = A + "sp3d";
                return plain;
            default:
                return null;
        }
    }

    /// <summary>Reúne los efectos de texto de un <c>w:rPr</c> en unas propiedades de DrawingML.</summary>
    public static XElement Gather(IEnumerable<XElement> effects)
    {
        var properties = new XElement(A + "rPr");
        var list = new XElement(A + "effectLst");
        foreach (var effect in effects)
        {
            (effect.Name.LocalName is "outerShdw" or "glow" or "reflection" ? list : properties).Add(effect);
        }

        if (list.HasElements)
        {
            properties.Add(list);
        }

        return properties;
    }

    /// <summary>
    /// Los elementos <c>w14</c> del detalle de unas letras, por su nombre: solo de lo que sigue como se leyó, que lo demás
    /// ya lo escribe quien lo cambia.
    /// </summary>
    public static IEnumerable<(string Name, XElement Element)> ToWord(RunFormat format)
    {
        if (format.Paint is not { } paint)
        {
            yield break;
        }

        var kept = paint.On(format);
        if (paint.Filled && paint.Color == format.Color && kept.Gradient == format.Gradient && paint.Look is { Pattern: null, FillPicture: null })
        {
            yield return ("textFill", Word("textFill", DrawingWriter.Parse(DrawingWriter.Fill(paint.Look, _ => throw new NotSupportedException()))));
        }

        if (format.Outline is not null && kept.Outline == format.Outline)
        {
            var line = DrawingWriter.Parse(DrawingWriter.Line(paint.Look with { HeadArrow = false, TailArrow = false }))[0];
            yield return ("textOutline", Word("textOutline", [.. line.Attributes(), .. line.Elements()]));
        }

        var kinds = kept.Effects & format.Effects;
        var effects = new ShapeEffects
        {
            Shadow = kinds.HasFlag(TextEffects.Shadow) ? paint.Look.Effects?.Shadow : null,
            Reflection = kinds.HasFlag(TextEffects.Reflection) ? paint.Look.Effects?.Reflection : null,
            Glow = format.Glow is not null && kept.Glow == format.Glow ? paint.Look.Effects?.Glow : null,
        };
        foreach (var effect in DrawingWriter.Parse(DrawingWriter.Effects(effects)).SelectMany(l => l.Elements()))
        {
            var name = effect.Name.LocalName == "outerShdw" ? "shadow" : effect.Name.LocalName;
            var element = Word(name, [.. effect.Attributes(), .. effect.Elements()]);
            foreach (var (missing, value) in name == "glow" ? [] : new[] { ("sx", "100000"), ("sy", "100000"), ("kx", "0"), ("ky", "0") })
            {
                // Word los escribe siempre.
                element.SetAttributeValue(W14 + missing, (string?)element.Attribute(W14 + missing) ?? value);
            }

            yield return (name, element);
        }
    }

    private static readonly XNamespace W14 = "http://schemas.microsoft.com/office/word/2010/wordml";

    private static XElement Word(string name, IEnumerable<XObject> content) =>
        new(W14 + name, new XAttribute(XNamespace.Xmlns + "w14", W14), content.Select(ToWord).OfType<XObject>());

    /// <summary>Lo contrario de <see cref="FromWord"/>; <c>null</c> si Word no lo tiene en las letras.</summary>
    private static XObject? ToWord(XObject part) => part switch
    {
        XAttribute { IsNamespaceDeclaration: false, Name.LocalName: not ("rotWithShape" or "flip") } a => new XAttribute(
            W14 + a.Name.LocalName,
            a.Parent?.Name.LocalName == "alpha" && Measures.Integer(a.Value) is { } opaque ? (100_000 - opaque).ToString(System.Globalization.CultureInfo.InvariantCulture) : a.Value),
        XElement { Name.LocalName: not "tileRect" } e => new XElement(W14 + e.Name.LocalName, e.Attributes().Select(ToWord).OfType<XObject>(), e.Elements().Select(ToWord).OfType<XObject>()),
        _ => null,
    };
}
