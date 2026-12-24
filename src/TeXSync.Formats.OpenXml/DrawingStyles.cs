using System.Collections.Immutable;
using System.Xml.Linq;

namespace TeXSync.Formats.OpenXml;

/// <summary>
/// Estilos de formato de un tema (<c>a:fmtScheme</c>): los rellenos, líneas y efectos a los que apunta el estilo de una forma
/// (<c>a:fillRef</c>, <c>a:lnRef</c>, <c>a:effectRef</c>), y sus fuentes.
/// </summary>
internal sealed class DrawingStyles
{
    private static readonly XNamespace A = OfficeNames.Drawing;

    /// <param name="root">El tema; <c>null</c> si no lo hay.</param>
    /// <param name="picture">Recurso al que apunta una relación del tema (la imagen de uno de sus rellenos).</param>
    public DrawingStyles(XElement? root, Func<string, string?, string?>? picture = null)
    {
        Picture = picture ?? ((_, _) => null);
        ImmutableArray<XElement> List(string name) => [.. root?.Descendants(A + name).FirstOrDefault()?.Elements() ?? []];
        Fills = List("fillStyleLst");
        Backgrounds = List("bgFillStyleLst");
        Lines = List("lnStyleLst");
        Effects = List("effectStyleLst");
        var fonts = root?.Descendants(A + "fontScheme").FirstOrDefault();
        Major = Latin(fonts?.Element(A + "majorFont"));
        Minor = Latin(fonts?.Element(A + "minorFont"));
    }

    public Func<string, string?, string?> Picture { get; }

    public ImmutableArray<XElement> Fills { get; }

    public ImmutableArray<XElement> Backgrounds { get; }

    public ImmutableArray<XElement> Lines { get; }

    public ImmutableArray<XElement> Effects { get; }

    /// <summary>Fuente de los títulos (<c>+mj-lt</c>).</summary>
    public string? Major { get; }

    /// <summary>Fuente del texto (<c>+mn-lt</c>).</summary>
    public string? Minor { get; }

    /// <summary>El relleno número <paramref name="index"/>: desde 1, los de forma; desde 1001, los de fondo.</summary>
    public XElement? Fill(long index) => index >= 1001 ? Backgrounds.ElementAtOrDefault((int)(index - 1001)) : index >= 1 ? Fills.ElementAtOrDefault((int)(index - 1)) : null;

    private static string? Latin(XElement? font) => (string?)font?.Element(A + "latin")?.Attribute("typeface") is { Length: > 0 } name ? name : null;
}
