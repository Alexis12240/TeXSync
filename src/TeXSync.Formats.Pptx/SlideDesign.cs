using System.Collections.Immutable;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.Pptx;

/// <summary>Colores, fuentes y fondos con los que se ve un patrón, una maqueta o una diapositiva.</summary>
internal sealed class SlideLook
{
    public SlideLook(ThemePart theme, XElement? map)
    {
        Theme = theme;
        var colors = theme.Colors.ToBuilder();
        foreach (var name in map?.Attributes() ?? [])
        {
            if (theme.Colors.GetValueOrDefault(name.Value) is { } color)
            {
                colors[name.Name.LocalName] = color;
            }
        }

        Colors = colors.ToImmutable();
        Text = new TextLook(new DrawingReader(Colors, (_, _) => null, (_, shape) => shape).Color, theme.Major, theme.Minor);
    }

    public ThemePart Theme { get; }

    /// <summary>Colores del tema con los nombres que usa la diapositiva (<c>bg1</c>, <c>tx1</c>...) según su mapa de colores.</summary>
    public ImmutableDictionary<string, string> Colors { get; }

    public TextLook Text { get; }

    /// <summary>El fondo de un <c>p:bg</c> como una forma del tamaño de la página; <c>null</c> si no tiene relleno.</summary>
    /// <param name="index">Relaciones de la parte que contiene el fondo, para su imagen.</param>
    public Shape? Background(XElement background, PackageIndex index, Length width, Length height)
    {
        var p = background.Name.Namespace;
        XElement? fill;
        var (colors, relations) = (Colors, index);
        if (background.Element(p + "bgPr") is { } own)
        {
            fill = own.Elements().FirstOrDefault(e => e.Name.LocalName.EndsWith("Fill", StringComparison.Ordinal));
        }
        else
        {
            // Uno de los fondos del tema (1001 es el primero), con el color de la referencia.
            var reference = background.Element(p + "bgRef");
            var number = (int)(Measures.Integer((string?)reference?.Attribute("idx")) ?? 0);
            fill = number >= 1001 ? Theme.Backgrounds.ElementAtOrDefault(number - 1001) : Theme.Fills.ElementAtOrDefault(number - 1);
            if (Text.Color(reference?.Elements().FirstOrDefault()) is { } color)
            {
                colors = colors.SetItem("phClr", color);
            }

            relations = Theme.Index;
        }

        if (fill is null)
        {
            return null;
        }

        var shape = new DrawingReader(colors, relations.Picture, (_, read) => read)
            .Shape(new XElement(p + "sp", new XElement(p + "spPr", new XElement(fill))), width, height);
        return shape.Fill is null && shape.Gradient is null && shape.FillPicture is null ? null : shape with { Line = null };
    }
}

/// <summary>Un tema del paquete: sus colores, sus dos fuentes y sus rellenos.</summary>
internal sealed class ThemePart
{
    private static readonly XNamespace A = OfficeNames.Drawing;

    public ThemePart(XElement? root, PackageIndex index)
    {
        Index = index;
        Colors = root is null ? ImmutableDictionary<string, string>.Empty : ThemeColors.Read(root);
        var fonts = root?.Descendants(A + "fontScheme").FirstOrDefault();
        Major = Latin(fonts?.Element(A + "majorFont"));
        Minor = Latin(fonts?.Element(A + "minorFont"));
        Fills = [.. root?.Descendants(A + "fillStyleLst").FirstOrDefault()?.Elements() ?? []];
        Backgrounds = [.. root?.Descendants(A + "bgFillStyleLst").FirstOrDefault()?.Elements() ?? []];
    }

    public PackageIndex Index { get; }

    public ImmutableDictionary<string, string> Colors { get; }

    /// <summary>Fuente de los títulos (<c>+mj-lt</c>).</summary>
    public string? Major { get; }

    /// <summary>Fuente del texto (<c>+mn-lt</c>).</summary>
    public string? Minor { get; }

    public ImmutableArray<XElement> Fills { get; }

    public ImmutableArray<XElement> Backgrounds { get; }

    private static string? Latin(XElement? font) => (string?)font?.Element(A + "latin")?.Attribute("typeface") is { Length: > 0 } name ? name : null;
}

/// <summary>Un patrón o una maqueta: su árbol, sus relaciones y, en una maqueta, el patrón del que hereda.</summary>
internal sealed class DesignPart(string name, XElement root, PackageIndex index, SlideLook look, DesignPart? master)
{
    private static readonly XNamespace P = PptxNames.Main;

    public string Name { get; } = name;

    public XElement Root { get; } = root;

    public PackageIndex Index { get; } = index;

    public SlideLook Look { get; } = look;

    public DesignPart? Master { get; } = master;

    public IEnumerable<XElement> Objects => Root.Element(P + "cSld")?.Element(P + "spTree")?.Elements() ?? [];

    public XElement? Background => Root.Element(P + "cSld")?.Element(P + "bg");

    /// <summary>Muestra los dibujos del patrón del que hereda.</summary>
    public bool ShowsMaster => (string?)Root.Attribute("showMasterSp") is not ("0" or "false");

    public IEnumerable<XElement> Placeholders => Objects.Where(sp => sp.Name == P + "sp" && PptxNames.Placeholder(sp) is not null);

    /// <summary>
    /// El marcador del que hereda <paramref name="placeholder"/> (un <c>p:ph</c>): en una maqueta, el de su mismo número o,
    /// si no, tipo; en un patrón, el de su tipo, porque solo tiene uno de cada.
    /// </summary>
    public XElement? Find(XElement placeholder)
    {
        var (type, number) = ((string?)placeholder.Attribute("type"), (string?)placeholder.Attribute("idx"));
        var family = PptxNames.Family(type);
        var same = Placeholders.FirstOrDefault(sp => PptxNames.Family(Type(sp)) == family);
        if (Master is null)
        {
            return same;
        }

        return (number is null ? null : Placeholders.FirstOrDefault(sp => (string?)PptxNames.Placeholder(sp)!.Attribute("idx") == number))
            ?? Placeholders.FirstOrDefault(sp => Type(sp) == type) ?? (family == "body" ? null : same);
    }

    private static string? Type(XElement sp) => (string?)PptxNames.Placeholder(sp)!.Attribute("type");
}

/// <summary>Nombres de PresentationML.</summary>
internal static class PptxNames
{
    public const string Main = "http://schemas.openxmlformats.org/presentationml/2006/main";
    public const string Compatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006";
    public const string TableUri = "http://schemas.openxmlformats.org/drawingml/2006/table";

    private static readonly XNamespace P = Main;

    /// <summary>Las propiedades no visuales de un objeto (<c>p:nvSpPr</c>, <c>p:nvPicPr</c>...).</summary>
    public static XElement? NonVisual(XElement element) =>
        element.Elements().FirstOrDefault(e => e.Name.Namespace == P && e.Name.LocalName.StartsWith("nv", StringComparison.Ordinal));

    /// <summary>El <c>p:ph</c> de un objeto, si ocupa un marcador de posición.</summary>
    public static XElement? Placeholder(XElement element) => NonVisual(element)?.Element(P + "nvPr")?.Element(P + "ph");

    /// <summary>De qué marcador del patrón hereda un tipo: el título, el contenido, la fecha, el pie o el número.</summary>
    public static string Family(string? type) => type switch
    {
        "title" or "ctrTitle" => "title",
        "dt" or "ftr" or "sldNum" or "hdr" => type,
        _ => "body",
    };

    public static SlideRole Role(XElement? placeholder) => placeholder is null ? SlideRole.None : (string?)placeholder.Attribute("type") switch
    {
        "title" or "ctrTitle" => SlideRole.Title,
        "subTitle" => SlideRole.Subtitle,
        "dt" or "ftr" or "sldNum" or "hdr" => SlideRole.Footer,
        _ => SlideRole.Body,
    };

    public static bool IsOn(XAttribute? attribute) => (string?)attribute is "1" or "true" or "on";
}
