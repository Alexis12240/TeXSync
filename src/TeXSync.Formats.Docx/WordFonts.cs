using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Las letras que van dentro de un documento de Word (<see cref="EmbeddedFont"/>): su tabla de fuentes y los archivos, ofuscados
/// como pide el formato (ECMA-376, parte 4, 2.8.1). La tabla dice además con cuál verla donde no se admitan las incrustadas.
/// </summary>
internal static class WordFonts
{
    private const string Relationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    public const string Relationship = Relationships + "/fontTable";
    public const string ContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.fontTable+xml";
    private const string FontContentType = "application/vnd.openxmlformats-officedocument.obfuscatedFont";

    /// <summary>La tabla de fuentes con las letras de un documento y las partes que cuelgan de ella; <c>null</c> si no lleva ninguna.</summary>
    public static (byte[] Table, List<(string Type, string Path, string ContentType, byte[] Content)> Files)? Write(ResourceSet resources)
    {
        var fonts = resources.Ids.Select(id => (Font: EmbeddedFont.Of(id), Resource: resources.Find(id)!)).Where(f => f.Font is not null)
            .Select(f => (Font: f.Font!.Value, f.Resource)).OrderBy(f => f.Font.Family, StringComparer.Ordinal).ThenBy(f => (f.Font.Italic ? 2 : 0) + (f.Font.Bold ? 1 : 0)).ToList();
        if (fonts.Count == 0)
        {
            return null;
        }

        var files = new List<(string, string, string, byte[])>();
        var xml = new StringBuilder($"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:fonts xmlns:w=\"{WordNames.Main}\" xmlns:r=\"{Relationships}\">");
        foreach (var family in fonts.GroupBy(f => f.Font.Family))
        {
            var other = Fonts.InWord(family.Key);
            var (kind, pitch) = other switch { "Consolas" => ("modern", "fixed"), "Calibri" => ("swiss", "variable"), _ => ("roman", "variable") };
            xml.Append("<w:font w:name=\"").Append(Escape.Attribute(family.Key)).Append("\">")
                .Append(other is null ? string.Empty : $"<w:altName w:val=\"{other}\"/>").Append(CultureInfo.InvariantCulture, $"<w:charset w:val=\"00\"/><w:family w:val=\"{kind}\"/><w:pitch w:val=\"{pitch}\"/>");
            foreach (var (font, resource) in family)
            {
                var bytes = resource.Bytes.ToArray();
                var key = new Guid(SHA256.HashData(bytes).AsSpan(0, 16)); // Siempre la misma para la misma letra: guardar dos veces da lo mismo.
                files.Add((Relationships + "/font", "fonts/font.odttf", FontContentType, Hidden(bytes, key)));
                xml.Append(CultureInfo.InvariantCulture, $"<w:embed{(font.Bold ? "Bold" : string.Empty)}{(font.Italic ? "Italic" : string.Empty)}{(font.Bold || font.Italic ? string.Empty : "Regular")} r:id=\"rId{files.Count}\" w:fontKey=\"{key.ToString("B").ToUpperInvariant()}\"/>");
            }

            xml.Append("</w:font>");
        }

        return (Encoding.UTF8.GetBytes(xml.Append("</w:fonts>").ToString()), files);
    }

    /// <summary>Los primeros 32 bytes, mezclados con las cifras de la clave leídas de atrás adelante.</summary>
    private static byte[] Hidden(byte[] font, Guid key)
    {
        var digits = Convert.FromHexString(key.ToString("N"));
        for (var i = 0; i < 32; i++)
        {
            font[i] ^= digits[15 - (i % 16)];
        }

        return font;
    }
}
