using System.Collections.Frozen;

namespace TeXSync.Formats.Pdf;

/// <summary>
/// Cuánto sube y cuánto baja de su línea base un renglón sencillo de cada letra, respecto a su tamaño, como lo miden Windows y
/// Word (la ascendente y la descendente de su tabla OS/2, con su interlínea). Con ello se sabe dónde quedará cada renglón y qué
/// espacio hay que pedir para que caiga donde en el PDF.
/// </summary>
internal static class FontMetrics
{
    private static readonly FrozenDictionary<string, (double Above, double Below)> Known = new Dictionary<string, (double, double)>(StringComparer.OrdinalIgnoreCase)
    {
        ["Aptos"] = (0.9390, 0.2817), ["Arial"] = (0.9380, 0.2119), ["Bahnschrift"] = (0.9941, 0.2061), ["Book Antiqua"] = (0.9604, 0.2822), ["Bookman Old Style"] = (0.9429, 0.2310),
        ["Calibri"] = (0.9521, 0.2686), ["Cambria"] = (0.9502, 0.2222), ["Cambria Math"] = (0.9502, 0.2222), ["Candara"] = (0.9521, 0.2686), ["Century Gothic"] = (1.0059, 0.2202),
        ["Century"] = (0.9863, 0.2158), ["Comic Sans MS"] = (1.1021, 0.2915), ["Consolas"] = (0.9199, 0.2510), ["Constantia"] = (0.9521, 0.2686), ["Corbel"] = (0.9521, 0.2686),
        ["Courier New"] = (0.8325, 0.3003), ["Franklin Gothic Book"] = (0.9165, 0.2173), ["Garamond"] = (0.8618, 0.2632), ["Georgia"] = (0.9170, 0.2192), ["Gill Sans MT"] = (0.9292, 0.2305),
        ["Impact"] = (1.0088, 0.2109), ["Lucida Console"] = (0.7891, 0.2109), ["Palatino Linotype"] = (1.0498, 0.2993), ["Rockwell"] = (0.9458, 0.2285), ["Segoe UI"] = (1.0791, 0.2510),
        ["Tahoma"] = (1.0005, 0.2065), ["Times New Roman"] = (0.9336, 0.2163), ["Trebuchet MS"] = (0.9390, 0.2222), ["Verdana"] = (1.0054, 0.2100),
        ["LM Roman 5"] = (1.126, 0.303), ["LM Roman 6"] = (1.125, 0.298), ["LM Roman 7"] = (1.124, 0.292), ["LM Roman 8"] = (1.125, 0.292), ["LM Roman 9"] = (1.128, 0.292),
        ["LM Roman 10"] = (1.127, 0.290), ["LM Roman 12"] = (1.127, 0.280), ["LM Roman 17"] = (1.125, 0.286),
        ["LM Roman Slanted 8"] = (1.125, 0.292), ["LM Roman Slanted 9"] = (1.128, 0.292), ["LM Roman Slanted 10"] = (1.127, 0.290), ["LM Roman Slanted 12"] = (1.127, 0.280), ["LM Roman Slanted 17"] = (1.125, 0.286),
        ["LM Roman Caps 10"] = (1.100, 0.290), ["LM Mono 8"] = (1.014, 0.320), ["LM Mono 9"] = (1.016, 0.318), ["LM Mono 10"] = (1.016, 0.316), ["LM Mono 12"] = (1.019, 0.311),
        ["LM Mono Slanted 10"] = (1.016, 0.316),
        ["LM Sans 8"] = (1.154, 0.314), ["LM Sans 9"] = (1.155, 0.313), ["LM Sans 10"] = (1.154, 0.309), ["LM Sans 12"] = (1.154, 0.308), ["LM Sans 17"] = (1.159, 0.305),
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>Las negritas que no miden como su letra normal.</summary>
    private static readonly FrozenDictionary<string, (double Above, double Below)> Bold = new Dictionary<string, (double, double)>(StringComparer.OrdinalIgnoreCase)
    {
        ["LM Roman 5"] = (1.163, 0.325), ["LM Roman 6"] = (1.146, 0.313), ["LM Roman 7"] = (1.146, 0.304), ["LM Roman 8"] = (1.136, 0.307), ["LM Roman 9"] = (1.136, 0.299),
        ["LM Roman 10"] = (1.133, 0.295), ["LM Roman 12"] = (1.137, 0.289), ["LM Roman Slanted 10"] = (1.133, 0.295), ["LM Sans 10"] = (1.134, 0.297),
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>¿Se sabe lo que mide esta letra sin tenerla?</summary>
    public static bool Knows(string family) => Known.ContainsKey(family);

    public static (double Above, double Below) Of(string? family, bool bold) =>
        family is null ? Known["Times New Roman"] : bold && Bold.TryGetValue(family, out var own) ? own : Known.TryGetValue(family, out var known) ? known : (0.94, 0.23);
}
