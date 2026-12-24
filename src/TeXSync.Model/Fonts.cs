using System.Collections.Frozen;

namespace TeXSync.Model;

/// <summary>
/// Lo que hay que saber de una fuente sin tenerla: qué otras miden lo mismo y cuánto ocupa una de sus líneas. Con
/// eso un documento ocupa las mismas páginas en un equipo sin las fuentes de Office y en LaTeX.
/// </summary>
public static class Fonts
{
    /// <summary>La fuente de un documento que no dice cuál usa.</summary>
    public const string Default = "Times New Roman";

    /// <summary>Fuentes con el mismo ancho en cada letra, la de Office primero.</summary>
    private static readonly string[][] Groups =
    [
        ["Times New Roman", "Liberation Serif", "Tinos", "TeX Gyre Termes", "Nimbus Roman", "Times", "Tms Rmn"],
        ["Arial", "Liberation Sans", "Arimo", "Helvetica", "TeX Gyre Heros", "Nimbus Sans", "Helv"],
        ["Courier New", "Liberation Mono", "Cousine", "TeX Gyre Cursor", "Nimbus Mono PS", "Courier"],
        ["Calibri", "Carlito"],
        ["Cambria", "Caladea"],
        ["Georgia", "Gelasio"],
        ["Arial Narrow", "Liberation Sans Narrow"],
        ["Palatino Linotype", "TeX Gyre Pagella", "Palatino"],
        ["Bookman Old Style", "TeX Gyre Bonum"],
        ["Century Schoolbook", "TeX Gyre Schola"],
        ["Century Gothic", "TeX Gyre Adventor"],
    ];

    private static readonly FrozenDictionary<string, string[]> Families =
        Groups.SelectMany(g => g.Select(name => (name, g))).ToFrozenDictionary(p => p.name, p => p.g, StringComparer.OrdinalIgnoreCase);

    /// <summary>Alto de una línea sencilla respecto al tamaño de la letra: ascendente, descendente e interlínea de la fuente.</summary>
    private static readonly FrozenDictionary<string, double> LineHeights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
    {
        ["Times New Roman"] = 1.1499, ["Arial"] = 1.1499, ["Courier New"] = 1.1328, ["Calibri"] = 1.2207, ["Calibri Light"] = 1.2207, ["Cambria"] = 1.1724,
        ["Georgia"] = 1.1362, ["Arial Narrow"] = 1.1475, ["Palatino Linotype"] = 1.3491, ["Bookman Old Style"] = 1.1738, ["Century Schoolbook"] = 1.2021,
        ["Century Gothic"] = 1.2261, ["Century"] = 1.2021, ["Aptos"] = 1.2207, ["Aptos Display"] = 1.2207, ["Book Antiqua"] = 1.2056, ["Candara"] = 1.2207, ["Constantia"] = 1.2207,
        ["Corbel"] = 1.2075, ["Consolas"] = 1.1709, ["Garamond"] = 1.125, ["Gill Sans MT"] = 1.1597, ["Segoe UI"] = 1.3301, ["Tahoma"] = 1.207,
        ["Trebuchet MS"] = 1.1611, ["Verdana"] = 1.2153, ["Franklin Gothic Book"] = 1.1338, ["Rockwell"] = 1.1743, ["Comic Sans MS"] = 1.3936,
        ["LM Roman 5"] = 1.429, ["LM Roman 6"] = 1.423, ["LM Roman 7"] = 1.416, ["LM Roman 8"] = 1.417, ["LM Roman 9"] = 1.420, ["LM Roman 10"] = 1.417,
        ["LM Roman 12"] = 1.407, ["LM Roman 17"] = 1.411, ["LM Roman Slanted 8"] = 1.417, ["LM Roman Slanted 9"] = 1.420, ["LM Roman Slanted 10"] = 1.417, ["LM Roman Slanted 12"] = 1.407,
        ["LM Roman Slanted 17"] = 1.411, ["LM Roman Caps 10"] = 1.390, ["LM Mono 8"] = 1.334, ["LM Mono 9"] = 1.334, ["LM Mono 10"] = 1.332, ["LM Mono 12"] = 1.330,
        ["LM Mono Slanted 10"] = 1.332, ["LM Sans 8"] = 1.468, ["LM Sans 9"] = 1.468, ["LM Sans 10"] = 1.463, ["LM Sans 12"] = 1.462,
        ["LM Sans 17"] = 1.464,
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// La letra de Office con la que se ve en Word una de LaTeX (Latin Modern), que va dentro de TeXSync y Word no tiene; <c>null</c>
    /// en las demás. Es la de la misma clase que ocupa casi lo mismo de ancho.
    /// </summary>
    public static string? InWord(string font)
    {
        ArgumentNullException.ThrowIfNull(font);
        return !font.StartsWith("LM ", StringComparison.OrdinalIgnoreCase) ? null
            : font.StartsWith("LM Mono", StringComparison.OrdinalIgnoreCase) ? "Consolas"
            : font.StartsWith("LM Sans", StringComparison.OrdinalIgnoreCase) ? "Calibri" : "Cambria";
    }

    /// <summary>La fuente y las que la sustituyen sin mover el texto, por orden de preferencia.</summary>
    public static IEnumerable<string> WithSubstitutes(string font) =>
        Families.TryGetValue(font, out var group) ? group.Where(name => !name.Equals(font, StringComparison.OrdinalIgnoreCase)).Prepend(font) : [font];

    /// <summary>Alto de una línea sencilla de la fuente respecto a su tamaño; el de una fuente corriente si no se conoce.</summary>
    public static double LineHeight(string? font) =>
        font is null || !LineHeights.TryGetValue(Families.TryGetValue(font, out var group) ? group[0] : font, out var height) ? font is null ? LineHeights[Default] : 1.17 : height;
}
