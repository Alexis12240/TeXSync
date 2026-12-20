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
    /// fuente, tamaño, color, alineación, sangrías, espaciado, tablas e imágenes PNG o JPEG. <c>null</c> si no es RTF o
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
}
