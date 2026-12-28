using System.Globalization;
using System.Text.RegularExpressions;
using TeXSync.Pdfium;

namespace TeXSync.Formats.Pdf;

/// <summary>
/// Las letras de TeX en un PDF: Computer Modern, sus versiones para letras con acento (cm-super) y Latin Modern, que es el
/// mismo dibujo con todas las letras. TeXSync lleva la última, con un tipo de letra por tamaño óptico.
/// </summary>
internal static partial class TeXFonts
{
    // El nombre de cada una dice su clase con siglas y acaba en el tamaño para el que se dibujó.
    [GeneratedRegex(@"^LM(Roman|RomanSlant|RomanCaps|RomanDemi|RomanUnsl|Sans|Mono|MonoSlant|MonoCaps|MonoLt|MonoProp|MathItalic)(\d+)-")]
    private static partial Regex LatinModern { get; }

    [GeneratedRegex(@"^CM(R|BX|B|BXTI|BXSL|TI|SL|CSC|TT|ITT|SLTT|TCSC|SS|SSI|SSBX|SSDC|MI|MIB|U)(\d+)$", RegexOptions.IgnoreCase)]
    private static partial Regex Computer { get; }

    [GeneratedRegex(@"^SF(RM|BX|TI|SL|CC|BI|BL|TT|IT|ST|SS|SI|SX|SO)(\d{4})$", RegexOptions.IgnoreCase)]
    private static partial Regex Super { get; }

    /// <summary>Los signos de las fórmulas que también están en Latin Modern Roman.</summary>
    public const string Signs = "−×÷±·→←∞√◦•";

    /// <summary>Los tamaños que hay de cada clase.</summary>
    private static readonly Dictionary<string, int[]> Sizes = new(StringComparer.Ordinal)
    {
        ["Roman"] = [5, 6, 7, 8, 9, 10, 12, 17], ["Roman Slanted"] = [8, 9, 10, 12, 17], ["Roman Caps"] = [10],
        ["Sans"] = [8, 9, 10, 12, 17], ["Mono"] = [8, 9, 10, 12], ["Mono Slanted"] = [10],
    };

    /// <summary>El tipo de letra de Latin Modern que es, y si va en cursiva; <c>null</c> si no es una letra de TeX.</summary>
    public static (string Family, bool Italic)? Of(PdfFont font)
    {
        var (kind, size) = Read(font.Name);
        if (kind is null)
        {
            return null;
        }

        var (family, italic) = kind.ToUpperInvariant() switch
        {
            "ROMANSLANT" or "SL" or "BXSL" or "BL" => ("Roman Slanted", false),
            "ROMANCAPS" or "CSC" or "CC" => ("Roman Caps", false),
            "SANS" or "SS" or "SSBX" or "SX" or "SSDC" => ("Sans", font.Italic),
            "SSI" or "SI" or "SO" => ("Sans", true),
            "MONO" or "MONOCAPS" or "MONOPROP" or "MONOLT" or "TT" or "TCSC" => ("Mono", font.Italic),
            "MONOSLANT" or "SLTT" or "ST" => ("Mono Slanted", false),
            "ITT" or "IT" => ("Mono", true),
            "TI" or "BXTI" or "BI" or "MI" or "MIB" or "MATHITALIC" => ("Roman", true),
            _ => ("Roman", font.Italic),
        };
        if (family == "Mono" && italic)
        {
            size = 10; // La cursiva de máquina solo se dibujó en ese tamaño.
        }

        // El que LaTeX usa para ese cuerpo: hasta 11 puntos la de 10, y desde ahí la de 12.
        var sizes = Sizes[family];
        var own = sizes.Where(s => size < s switch { 5 => 5.5, 6 => 6.5, 7 => 7.5, 8 => 8.5, 9 => 9.5, 10 => 11, 12 => 15, _ => double.MaxValue }).DefaultIfEmpty(sizes[^1]).First();
        return (string.Create(CultureInfo.InvariantCulture, $"LM {family} {own}"), italic);
    }

    private static (string? Kind, double Size) Read(string name)
    {
        double Number(Group group) => double.Parse(group.ValueSpan, CultureInfo.InvariantCulture);
        if (LatinModern.Match(name) is { Success: true } modern)
        {
            return (modern.Groups[1].Value, Number(modern.Groups[2]));
        }

        if (Computer.Match(name) is { Success: true } computer)
        {
            return (computer.Groups[1].Value, Number(computer.Groups[2]));
        }

        if (Super.Match(name) is { Success: true } super)
        {
            return (super.Groups[1].Value, Number(super.Groups[2]) / 100);
        }

        // La de las fórmulas de la web y de TeXSync es la de 10 puntos.
        return name.StartsWith("KaTeX_Main", StringComparison.OrdinalIgnoreCase) ? ("Roman", 10) : name.StartsWith("KaTeX_Math", StringComparison.OrdinalIgnoreCase) ? ("MathItalic", 10) : (null, 0);
    }
}
