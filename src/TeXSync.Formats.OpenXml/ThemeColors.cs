using System.Collections.Immutable;
using System.Xml.Linq;

namespace TeXSync.Formats.OpenXml;

/// <summary>Los colores de un tema de Office (<c>a:clrScheme</c>) en RGB, por su nombre (<c>dk1</c>, <c>accent1</c>...).</summary>
internal static class ThemeColors
{
    private static readonly XNamespace A = OfficeNames.Drawing;

    public static ImmutableDictionary<string, string> Read(XElement theme)
    {
        var colors = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        foreach (var color in theme.Descendants(A + "clrScheme").FirstOrDefault()?.Elements() ?? [])
        {
            var value = color.Elements().FirstOrDefault() switch
            {
                { } e when e.Name == A + "srgbClr" => (string?)e.Attribute("val"),
                { } e when e.Name == A + "sysClr" => (string?)e.Attribute("lastClr"),
                _ => null,
            };
            if (value is { Length: 6 })
            {
                colors[color.Name.LocalName] = value.ToUpperInvariant();
            }
        }

        return colors.ToImmutable();
    }
}
