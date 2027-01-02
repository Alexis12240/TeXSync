using System.Globalization;
using System.Text;

namespace TeXSync.Model;

/// <summary>
/// El código de LaTeX del que sale una imagen (un diagrama de TikZ, una gráfica de pgfplots...). Viaja dentro del propio PNG,
/// así que Word y PowerPoint lo conservan sin saberlo y al volver a LaTeX se escribe el código y no la imagen.
/// </summary>
/// <param name="Code">Lo que se escribe en el documento.</param>
/// <param name="Preamble">Lo que necesita del preámbulo, una orden por elemento: paquetes, bibliotecas, estilos, colores y macros.</param>
/// <param name="Width">Ancho con el que sale, en puntos.</param>
/// <param name="Height">Alto con el que sale, en puntos.</param>
public sealed record LatexDrawing(string Code, string[] Preamble, double Width, double Height)
{
    private const string Keyword = "TeXSync-LaTeX";
    private const char Separator = '\u001E';

    /// <summary>El PNG con el código dentro, en un bloque de texto (<c>iTXt</c>) que los programas que no lo conocen dejan igual.</summary>
    public byte[] Embed(byte[] png)
    {
        ArgumentNullException.ThrowIfNull(png);
        var text = string.Join(Separator, [Width.ToString("0.##", CultureInfo.InvariantCulture), Height.ToString("0.##", CultureInfo.InvariantCulture), Code, .. Preamble]);
        return Png.With(png, "iTXt"u8, [.. Encoding.ASCII.GetBytes(Keyword), 0, 0, 0, 0, 0, .. Encoding.UTF8.GetBytes(text)]);
    }

    /// <summary>El código que lleva dentro un PNG; <c>null</c> si no lleva ninguno.</summary>
    public static LatexDrawing? Read(ReadOnlySpan<byte> png)
    {
        var data = Png.Find(png, "iTXt"u8, [.. Encoding.ASCII.GetBytes(Keyword), 0]);
        if (data.Length <= Keyword.Length + 5)
        {
            return null;
        }

        var parts = Encoding.UTF8.GetString(data[(Keyword.Length + 5)..]).Split(Separator);
        return parts.Length >= 3 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var width) && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var height)
            ? new LatexDrawing(parts[2], parts[3..], width, height) : null;
    }
}
