namespace TeXSync.Formats.Docx;

/// <summary>
/// Los colores de resaltado de Word (<c>w:highlight</c>) tienen nombre; el modelo guarda RGB. Un color que no es
/// uno de ellos se escribe como sombreado del texto (<c>w:shd</c>), que se ve igual.
/// </summary>
internal static class Highlights
{
    private static readonly (string Name, string Rgb)[] Table =
    [
        ("yellow", "FFFF00"),
        ("green", "00FF00"),
        ("cyan", "00FFFF"),
        ("magenta", "FF00FF"),
        ("blue", "0000FF"),
        ("red", "FF0000"),
        ("darkBlue", "000080"),
        ("darkCyan", "008080"),
        ("darkGreen", "008000"),
        ("darkMagenta", "800080"),
        ("darkRed", "800000"),
        ("darkYellow", "808000"),
        ("darkGray", "808080"),
        ("lightGray", "C0C0C0"),
        ("black", "000000"),
        ("white", "FFFFFF"),
    ];

    /// <summary>RGB de un nombre de resaltado; <c>null</c> para <c>none</c> o un nombre desconocido.</summary>
    public static string? ToRgb(string? name) =>
        Table.FirstOrDefault(entry => entry.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Rgb;

    /// <summary>Nombre de resaltado de Word para un RGB; <c>null</c> si no es uno de los suyos.</summary>
    public static string? ToName(string rgb) =>
        Table.FirstOrDefault(entry => entry.Rgb.Equals(rgb, StringComparison.OrdinalIgnoreCase)).Name;
}
