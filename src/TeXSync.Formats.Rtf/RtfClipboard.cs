using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.Rtf;

/// <summary>
/// El RTF del portapapeles, el formato con formato más antiguo de Windows: lo ofrecen Word, WordPad, Outlook y
/// muchos programas que no dan HTML. Se lee con un analizador propio y ligero, de una sola pasada.
/// </summary>
public static class RtfClipboard
{
    /// <summary>
    /// Lee el RTF del portapapeles como un trozo con formato: párrafos, títulos, listas, negrita, cursiva, subrayado,
    /// fuente, tamaño, color, alineación, sangrías, espaciado, tablas, imágenes y formas. <c>null</c> si no es RTF o
    /// no tiene contenido.
    /// </summary>
    public static Clipping? Read(byte[] rtf)
    {
        ArgumentNullException.ThrowIfNull(rtf);

        // Cada byte es un carácter: el texto de 8 bits y los \'hh se descodifican con la página de códigos de su fuente.
        var text = Encoding.Latin1.GetString(rtf);
        if (!text.TrimStart().StartsWith("{\\rtf", StringComparison.Ordinal))
        {
            return null;
        }

        var clipping = new RtfReader(text).Read();
        return clipping.Blocks.IsEmpty ? null : clipping;
    }

    /// <summary>
    /// Escribe un trozo como RTF de 7 bits, para pegarlo con formato en los programas que no leen HTML: títulos, listas,
    /// formato de letra y de párrafo resueltos, tablas (también anidadas), imágenes PNG, JPEG, EMF y WMF, y formas.
    /// </summary>
    /// <param name="png">Convierte a PNG las imágenes que RTF no tiene (GIF, BMP, TIFF); <c>null</c> si no puede con una. Sin él, no van.</param>
    /// <param name="equation">El OMML de una ecuación, para que en Word siga siendo una ecuación. Sin él, va como código LaTeX.</param>
    public static string Write(Clipping clipping, Func<Resource, byte[]?>? png = null, Func<Equation, string>? equation = null)
    {
        ArgumentNullException.ThrowIfNull(clipping);
        return new RtfWriter(DisplayEquations.Apart(clipping), png, equation).Write();
    }
}
