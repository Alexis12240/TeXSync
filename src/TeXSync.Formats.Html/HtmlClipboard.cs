using System.Globalization;
using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.Html;

/// <summary>
/// El HTML del portapapeles, el formato con el que Word, los navegadores y otros editores intercambian texto con
/// formato. Se lee y se escribe con un analizador propio y ligero: sin DOM, sin motor web.
/// </summary>
public static class HtmlClipboard
{
    /// <summary>
    /// Lee el HTML del portapapeles (con o sin la cabecera CF_HTML de Windows) como un trozo con formato:
    /// párrafos, títulos, listas, negrita, cursiva, subrayado, fuente, tamaño, color, tablas e imágenes incrustadas
    /// o en archivos locales. <c>null</c> si no tiene contenido.
    /// </summary>
    public static Clipping? Read(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        var clipping = new HtmlReader(Fragment(html)).Read();
        return clipping.Blocks.IsEmpty ? null : clipping;
    }

    /// <summary>
    /// Escribe un trozo como HTML del portapapeles; con <paramref name="windowsHeader"/>, con la cabecera CF_HTML
    /// que espera Windows (desplazamientos en bytes UTF-8).
    /// </summary>
    public static string Write(Clipping clipping, bool windowsHeader)
    {
        ArgumentNullException.ThrowIfNull(clipping);
        const string Start = "<html><head><meta charset=\"utf-8\"></head><body><!--StartFragment-->";
        const string End = "<!--EndFragment--></body></html>";
        var html = Start + HtmlWriter.Write(clipping) + End;
        if (!windowsHeader)
        {
            return html;
        }

        // La cabecera tiene longitud fija (números de 10 cifras): se calcula antes de saber los desplazamientos.
        static string Header(int startHtml, int endHtml, int startFragment, int endFragment) => string.Format(
            CultureInfo.InvariantCulture,
            "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n",
            startHtml, endHtml, startFragment, endFragment);
        var header = Encoding.UTF8.GetByteCount(Header(0, 0, 0, 0));
        var startFragment = header + Encoding.UTF8.GetByteCount(Start);
        var endFragment = header + Encoding.UTF8.GetByteCount(html) - Encoding.UTF8.GetByteCount(End);
        return Header(header, header + Encoding.UTF8.GetByteCount(html), startFragment, endFragment) + html;
    }

    /// <summary>
    /// El fragmento copiado: entre las marcas <c>StartFragment</c> y <c>EndFragment</c> si las hay (CF_HTML), o el
    /// cuerpo. Las reglas de estilo de la cabecera no se usan: el formato que importa va en las etiquetas.
    /// </summary>
    private static string Fragment(string html)
    {
        var start = html.IndexOf("<!--StartFragment-->", StringComparison.OrdinalIgnoreCase);
        var end = html.IndexOf("<!--EndFragment-->", StringComparison.OrdinalIgnoreCase);
        if (start >= 0 && end > start)
        {
            start += "<!--StartFragment-->".Length;
            return html[start..end];
        }

        var body = html.IndexOf("<body", StringComparison.OrdinalIgnoreCase);
        if (body >= 0 && html.IndexOf('>', body) is var open and > 0)
        {
            var close = html.IndexOf("</body", open, StringComparison.OrdinalIgnoreCase);
            return close > open ? html[(open + 1)..close] : html[(open + 1)..];
        }

        return html; // Sin cuerpo: la cabecera (título, estilos) la salta el lector.
    }
}
