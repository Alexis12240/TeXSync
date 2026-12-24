using System.Collections.Frozen;
using System.Globalization;
using System.Xml.Linq;

namespace TeXSync.Formats.OpenXml;

/// <summary>Un color de DrawingML ya calculado: su RGB en hexadecimal y su opacidad (0 a 1).</summary>
internal readonly record struct Paint(string Rgb, double Opacity);

/// <summary>
/// Colores de DrawingML (<c>a:srgbClr</c>, <c>a:schemeClr</c>...) con sus modificadores, calculados como Office: el tinte y la
/// sombra, sobre la luz; la saturación, la luminosidad y el tono, sobre el color tal cual, sin recortar hasta el final.
/// </summary>
internal static class DrawingColor
{
    /// <summary>El color de un elemento; <c>null</c> si no se entiende.</summary>
    /// <param name="theme">Color del tema con ese nombre.</param>
    public static Paint? Read(XElement? element, Func<string, string?> theme)
    {
        if (element is null)
        {
            return null;
        }

        var value = (string?)element.Attribute("val") ?? string.Empty;
        (double R, double G, double B)? found = element.Name.LocalName switch
        {
            "srgbClr" => Parse(value),
            "sysClr" => Parse((string?)element.Attribute("lastClr") ?? (value == "window" ? "FFFFFF" : "000000")),
            "schemeClr" => Parse(theme(value)),
            "prstClr" => Parse(Presets.GetValueOrDefault(value)),
            "scrgbClr" => (LinearColor.Encode(Percent(element, "r")), LinearColor.Encode(Percent(element, "g")), LinearColor.Encode(Percent(element, "b"))),
            "hslClr" => Rgb((Measures.Integer((string?)element.Attribute("hue")) ?? 0) / 21_600_000.0, Percent(element, "sat"), Percent(element, "lum")),
            _ => null,
        };
        if (found is not { } color)
        {
            return null;
        }

        var opacity = 1d;
        foreach (var modifier in element.Elements())
        {
            var name = modifier.Name.LocalName;
            var amount = (Measures.Integer((string?)modifier.Attribute("val")) ?? 100_000) / (name is "hueOff" or "hue" ? 21_600_000.0 : 100_000.0);
            switch (name)
            {
                case "alpha":
                    opacity = amount;
                    break;
                case "alphaMod":
                    opacity *= amount;
                    break;
                case "alphaOff":
                    opacity += amount;
                    break;
                case "shade":
                    color = (LinearColor.Shade(color.R, amount), LinearColor.Shade(color.G, amount), LinearColor.Shade(color.B, amount));
                    break;
                case "tint":
                    color = (LinearColor.Tint(color.R, amount), LinearColor.Tint(color.G, amount), LinearColor.Tint(color.B, amount));
                    break;
                case "inv":
                    color = (LinearColor.Encode(1 - LinearColor.Decode(color.R)), LinearColor.Encode(1 - LinearColor.Decode(color.G)), LinearColor.Encode(1 - LinearColor.Decode(color.B)));
                    break;
                case "gray":
                    // Sobre el valor sRGB, y sin redondear hacia arriba.
                    var gray = Math.Floor(((0.2126 * color.R) + (0.7152 * color.G) + (0.0722 * color.B)) * 255 + 1e-6) / 255;
                    color = (gray, gray, gray);
                    break;
                default:
                    var (h, s, l) = Hsl(color);
                    color = name switch
                    {
                        "satMod" => Rgb(h, s * amount, l),
                        "satOff" => Rgb(h, Math.Max(s + amount, 0), l),
                        "sat" => Rgb(h, amount, l),
                        "lumMod" => Rgb(h, s, Math.Clamp(l * amount, 0, 1)),
                        "lumOff" => Rgb(h, s, Math.Clamp(l + amount, 0, 1)),
                        "lum" => Rgb(h, s, Math.Clamp(amount, 0, 1)),
                        "hueMod" => Rgb(h * amount, s, l),
                        "hueOff" => Rgb(h + amount, s, l),
                        "hue" => Rgb(amount, s, l),
                        "comp" => Rgb(h + 0.5, s, l),
                        _ => color,
                    };
                    break;
            }
        }

        return new Paint(Hex(color), Math.Clamp(opacity, 0, 1));
    }

    /// <summary>Mezcla de dos colores en RGB, de la luz de cada uno: <paramref name="weight"/> es lo que pesa el segundo.</summary>
    public static string Mix(string from, string to, double weight)
    {
        var (a, b) = (Parse(from) ?? default, Parse(to) ?? default);
        double Part(double x, double y) => LinearColor.Encode((LinearColor.Decode(x) * (1 - weight)) + (LinearColor.Decode(y) * weight));
        return Hex((Part(a.R, b.R), Part(a.G, b.G), Part(a.B, b.B)));
    }

    /// <summary>El color a esa parte del camino entre dos, por tono, saturación y luz, como los que recorre un SmartArt.</summary>
    public static string Between(string from, string to, double share)
    {
        var (a, b) = (Hsl(Parse(from) ?? default), Hsl(Parse(to) ?? default));
        return Hex(Rgb(a.H + ((b.H - a.H) * share), a.S + ((b.S - a.S) * share), a.L + ((b.L - a.L) * share)));
    }

    private static (double R, double G, double B)? Parse(string? rgb) =>
        rgb is { Length: 6 } && int.TryParse(rgb, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var packed)
            ? (((packed >> 16) & 0xFF) / 255.0, ((packed >> 8) & 0xFF) / 255.0, (packed & 0xFF) / 255.0)
            : null;

    private static string Hex((double R, double G, double B) color)
    {
        static int Byte(double v) => (int)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return $"{Byte(color.R):X2}{Byte(color.G):X2}{Byte(color.B):X2}";
    }

    private static double Percent(XElement element, string name) => Math.Clamp((Measures.Integer((string?)element.Attribute(name)) ?? 0) / 100_000.0, 0, 1);

    private static (double H, double S, double L) Hsl((double R, double G, double B) color)
    {
        var (r, g, b) = color;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2;
        var d = max - min;
        if (d < 1e-9)
        {
            return (0, 0, l);
        }

        var s = d / Math.Max(1 - Math.Abs((2 * l) - 1), 1e-9);
        var h = max == r ? ((g - b) / d) + (g < b ? 6 : 0) : max == g ? ((b - r) / d) + 2 : ((r - g) / d) + 4;
        return (h / 6, s, l);
    }

    private static (double R, double G, double B) Rgb(double h, double s, double l)
    {
        var chroma = s * (1 - Math.Abs((2 * l) - 1));
        double Part(double shift)
        {
            var t = h + shift;
            t -= Math.Floor(t);
            var share = t < 1 / 6.0 ? 6 * t : t < 0.5 ? 1 : t < 2 / 3.0 ? ((2 / 3.0) - t) * 6 : 0;
            return l + (chroma * (share - 0.5));
        }

        return (Part(1 / 3.0), Part(0), Part(-1 / 3.0));
    }

    /// <summary>Los colores con nombre (<c>a:prstClr</c>): los de la web, con <c>dk</c>, <c>lt</c> y <c>med</c> también abreviados.</summary>
    private static readonly FrozenDictionary<string, string> Presets = Names();

    private static FrozenDictionary<string, string> Names()
    {
        const string All =
            "aliceBlue F0F8FF antiqueWhite FAEBD7 aqua 00FFFF aquamarine 7FFFD4 azure F0FFFF beige F5F5DC bisque FFE4C4 black 000000 blanchedAlmond FFEBCD blue 0000FF " +
            "blueViolet 8A2BE2 brown A52A2A burlyWood DEB887 cadetBlue 5F9EA0 chartreuse 7FFF00 chocolate D2691E coral FF7F50 cornflowerBlue 6495ED cornsilk FFF8DC crimson DC143C " +
            "cyan 00FFFF darkBlue 00008B darkCyan 008B8B darkGoldenrod B8860B darkGray A9A9A9 darkGrey A9A9A9 darkGreen 006400 darkKhaki BDB76B darkMagenta 8B008B darkOliveGreen 556B2F " +
            "darkOrange FF8C00 darkOrchid 9932CC darkRed 8B0000 darkSalmon E9967A darkSeaGreen 8FBC8F darkSlateBlue 483D8B darkSlateGray 2F4F4F darkSlateGrey 2F4F4F darkTurquoise 00CED1 darkViolet 9400D3 " +
            "deepPink FF1493 deepSkyBlue 00BFFF dimGray 696969 dimGrey 696969 dodgerBlue 1E90FF firebrick B22222 floralWhite FFFAF0 forestGreen 228B22 fuchsia FF00FF gainsboro DCDCDC " +
            "ghostWhite F8F8FF gold FFD700 goldenrod DAA520 gray 808080 grey 808080 green 008000 greenYellow ADFF2F honeydew F0FFF0 hotPink FF69B4 indianRed CD5C5C indigo 4B0082 " +
            "ivory FFFFF0 khaki F0E68C lavender E6E6FA lavenderBlush FFF0F5 lawnGreen 7CFC00 lemonChiffon FFFACD lightBlue ADD8E6 lightCoral F08080 lightCyan E0FFFF lightGoldenrodYellow FAFAD2 " +
            "lightGray D3D3D3 lightGrey D3D3D3 lightGreen 90EE90 lightPink FFB6C1 lightSalmon FFA07A lightSeaGreen 20B2AA lightSkyBlue 87CEFA lightSlateGray 778899 lightSlateGrey 778899 lightSteelBlue B0C4DE lightYellow FFFFE0 " +
            "lime 00FF00 limeGreen 32CD32 linen FAF0E6 magenta FF00FF maroon 800000 mediumAquamarine 66CDAA mediumBlue 0000CD mediumOrchid BA55D3 mediumPurple 9370DB mediumSeaGreen 3CB371 " +
            "mediumSlateBlue 7B68EE mediumSpringGreen 00FA9A mediumTurquoise 48D1CC mediumVioletRed C71585 midnightBlue 191970 mintCream F5FFFA mistyRose FFE4E1 moccasin FFE4B5 navajoWhite FFDEAD navy 000080 " +
            "oldLace FDF5E6 olive 808000 oliveDrab 6B8E23 orange FFA500 orangeRed FF4500 orchid DA70D6 paleGoldenrod EEE8AA paleGreen 98FB98 paleTurquoise AFEEEE paleVioletRed DB7093 " +
            "papayaWhip FFEFD5 peachPuff FFDAB9 peru CD853F pink FFC0CB plum DDA0DD powderBlue B0E0E6 purple 800080 red FF0000 rosyBrown BC8F8F royalBlue 4169E1 " +
            "saddleBrown 8B4513 salmon FA8072 sandyBrown F4A460 seaGreen 2E8B57 seaShell FFF5EE sienna A0522D silver C0C0C0 skyBlue 87CEEB slateBlue 6A5ACD slateGray 708090 slateGrey 708090 " +
            "snow FFFAFA springGreen 00FF7F steelBlue 4682B4 tan D2B48C teal 008080 thistle D8BFD8 tomato FF6347 turquoise 40E0D0 violet EE82EE wheat F5DEB3 white FFFFFF whiteSmoke F5F5F5 yellow FFFF00 yellowGreen 9ACD32";
        var words = All.Split(' ');
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i + 1 < words.Length; i += 2)
        {
            names[words[i]] = words[i + 1];
            foreach (var (full, brief) in new[] { ("dark", "dk"), ("light", "lt"), ("medium", "med") })
            {
                if (words[i].StartsWith(full, StringComparison.Ordinal))
                {
                    names[brief + words[i][full.Length..]] = words[i + 1];
                }
            }
        }

        return names.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
