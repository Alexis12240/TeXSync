using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Reparaciones al guardar un documento editado: corrige solo los elementos que incumplen el esquema de
/// WordprocessingML y deja intacto el resto del texto de cada parte. Son defectos que Word tolera al abrir
/// pero que otros lectores rechazan: construcciones retiradas (<c>w:smartTag</c>), valores fuera de rango,
/// atributos obligatorios ausentes, orden de hijos incorrecto o cuerpos duplicados.
/// </summary>
internal static class DocxRepair
{
    private const string VmlNamespace = "urn:schemas-microsoft-com:vml";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>Repara una parte XML de <c>word/</c>; devuelve los mismos bytes si no había nada que reparar.</summary>
    public static byte[] Part(string partName, byte[] content)
    {
        if (!partName.StartsWith("word/", StringComparison.Ordinal) || !partName.EndsWith(".xml", StringComparison.Ordinal))
        {
            return content;
        }

        var bom = content.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]);
        string xml;
        try
        {
            xml = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(content, bom ? 3 : 0, content.Length - (bom ? 3 : 0));
        }
        catch (DecoderFallbackException)
        {
            return content; // No es UTF-8 (UTF-16 u otra codificación): se deja como está.
        }

        var repaired = Text(partName, xml);
        if (ReferenceEquals(repaired, xml) || repaired == xml)
        {
            return content;
        }

        var bytes = Encoding.UTF8.GetBytes(repaired);
        return bom ? [0xEF, 0xBB, 0xBF, .. bytes] : bytes;
    }

    /// <summary>Repara el texto de una parte. <paramref name="partName"/> decide qué reglas aplican.</summary>
    public static string Text(string partName, string xml)
    {
        var w = Prefix(xml, WordNames.Main);
        if (w is null)
        {
            return xml;
        }

        var p = w.Length == 0 ? string.Empty : Regex.Escape(w) + ":";
        var isStyles = partName.EndsWith("/styles.xml", StringComparison.Ordinal);

        // Valores numéricos fuera de rango.
        xml = Replace(xml, $"(\\s{p}charSpace=\")(\\d{{10,}})\"", m =>
            long.TryParse(m.Groups[2].ValueSpan, CultureInfo.InvariantCulture, out var value) && value > int.MaxValue && value <= uint.MaxValue
                ? $"{m.Groups[1].Value}{(int)(uint)value}\""
                : m.Value);
        for (var pass = 0; pass < 2; pass++)
        {
            // Dos pasadas: before y after pueden estar en el mismo w:spacing.
            xml = Replace(xml, $"(<{p}spacing\\b[^>]*?\\s{p}(?:before|after)=\")-\\d+\"", m => m.Groups[1].Value + "0\"");
        }

        // Valores de enumeración retirados o de otra versión.
        xml = Replace(xml, $"(<{p}(?:header|footer)Reference\\b[^>]*?\\s{p}type=\")odd\"", m => m.Groups[1].Value + "default\"");
        xml = Replace(xml, $"<{p}tblPr\\b(?:[^>]*/>|{Until($"</{p}tblPr>")})", m => Replace(m.Value, $"(<{p}jc\\s+{p}val=\")(start|end)\"",
            j => j.Groups[1].Value + (j.Groups[2].Value == "start" ? "left" : "right") + "\""), RegexOptions.Singleline);
        xml = Replace(xml, $"(<{p}charset\\b[^>]*?)\\s{p}characterSet=\"[^\"]*\"", m => m.Groups[1].Value);

        // Etiquetas inteligentes: retiradas del formato; su contenido se conserva sin el envoltorio.
        xml = Replace(xml, $"<{p}smartTagPr\\b(?:[^>]*/>|{Until($"</{p}smartTagPr>")})", _ => string.Empty, RegexOptions.Singleline);
        xml = Replace(xml, $"</?{p}smartTag\\b[^>]*>", _ => string.Empty);
        xml = Replace(xml, $"<{p}smartTagType\\b[^>]*/>", _ => string.Empty);

        // Atributos obligatorios ausentes.
        var now = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        xml = Replace(xml, $"<{p}(?:moveFromRangeStart|moveToRangeStart)\\b[^>]*>", m => m.Value.Contains($" {(w.Length == 0 ? string.Empty : w + ":")}date=", StringComparison.Ordinal)
            ? m.Value
            : m.Value.Insert(m.Value.EndsWith("/>", StringComparison.Ordinal) ? m.Length - 2 : m.Length - 1, $" {p}date=\"{now}\""));

        if (isStyles)
        {
            xml = Replace(xml, $"<{p}style\\b[^>]*>{Until($"</{p}style>")}", m => SortStyle(m.Value, w), RegexOptions.Singleline);
        }
        else
        {
            // Una tabla debe tener w:tblGrid justo tras w:tblPr; se crea vacía (las columnas salen de las celdas).
            xml = Replace(xml, $"(<{p}tbl>\\s*<{p}tblPr\\b(?:[^>]*/>|{Until($"</{p}tblPr>")}))(?!\\s*<{p}tblGrid\\b)", m => m.Groups[1].Value + $"<{p}tblGrid/>", RegexOptions.Singleline);

            // Varios w:body: el contenido de todos pasa al primero.
            xml = Replace(xml, $"</{p}body>\\s*<{p}body>", _ => string.Empty);
        }

        return RenameDuplicateVmlIds(RenumberDuplicateRevisions(xml, p));
    }

    /// <summary>
    /// Da un <c>w:id</c> propio a cada cambio controlado que repite el de otro: al partir o pegar un texto, su copia se lleva
    /// también la marca de su cambio de formato.
    /// </summary>
    private static string RenumberDuplicateRevisions(string xml, string p)
    {
        if (!xml.Contains("Change ", StringComparison.Ordinal) && !xml.Contains("ins ", StringComparison.Ordinal) && !xml.Contains("del ", StringComparison.Ordinal))
        {
            return xml;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        long? last = null;
        return Replace(xml, $"(<{p}(?:ins|del|moveFrom|moveTo|cellIns|cellDel|cellMerge|(?:rPr|pPr|tblPr|tblPrEx|tblGrid|trPr|tcPr|sectPr)Change)\\s(?:[^>]*?\\s)?{p}id=\")(-?\\d+)\"", m =>
        {
            if (seen.Add(m.Groups[2].Value))
            {
                return m.Value;
            }

            last ??= Regex.Matches(xml, $"\\s{p}id=\"(\\d{{1,9}})\"", RegexOptions.CultureInvariant, Timeout).Select(i => long.Parse(i.Groups[1].ValueSpan, CultureInfo.InvariantCulture)).DefaultIfEmpty(0).Max();
            last++;
            return m.Groups[1].Value + last.Value.ToString(CultureInfo.InvariantCulture) + "\"";
        });
    }

    /// <summary>Todo hasta la primera aparición de <paramref name="close"/>, incluida, sin poder saltarla (evita retrocesos cuadráticos).</summary>
    private static string Until(string close) => $"(?:(?!{close}).)*{close}";

    private static string Replace(string xml, string pattern, MatchEvaluator evaluator, RegexOptions options = RegexOptions.None) =>
        Regex.Replace(xml, pattern, evaluator, options | RegexOptions.CultureInvariant, Timeout);

    /// <summary>Prefijo declarado para un espacio de nombres (vacío si es el predeterminado), o <c>null</c>.</summary>
    private static string? Prefix(string xml, string ns)
    {
        var match = Regex.Match(xml, $"xmlns(?::([\\w.-]+))?=\"{Regex.Escape(ns)}\"", RegexOptions.CultureInvariant, Timeout);
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>Los identificadores de formas VML deben ser únicos en la parte; las repeticiones reciben un sufijo.</summary>
    private static string RenameDuplicateVmlIds(string xml)
    {
        if (Prefix(xml, VmlNamespace) is not { Length: > 0 } v)
        {
            return xml;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        return Replace(xml, $"(<{Regex.Escape(v)}:\\w+\\b[^>]*?\\sid=\")([^\"]*)\"", m =>
        {
            var id = m.Groups[2].Value;
            if (seen.Add(id))
            {
                return m.Value;
            }

            var n = 2;
            while (!seen.Add($"{id}_{n}"))
            {
                n++;
            }

            return $"{m.Groups[1].Value}{id}_{n}\"";
        });
    }

    /// <summary>Reordena los hijos de un <c>w:style</c> si no siguen el orden del esquema; si hay hijos desconocidos no lo toca.</summary>
    private static string SortStyle(string style, string w)
    {
        var p = w.Length == 0 ? string.Empty : w + ":";
        var open = style.IndexOf('>', StringComparison.Ordinal) + 1;
        var close = style.LastIndexOf($"</{p}style>", StringComparison.Ordinal);
        var children = TopLevelElements(style[open..close]);
        if (children is null)
        {
            return style;
        }

        if (children.Any(c => !c.Name.StartsWith(p, StringComparison.Ordinal)))
        {
            return style;
        }

        XNamespace ns = WordNames.Main;
        var ranks = SchemaOrder.Ranks<W.Style>([.. children.Select(c => ns + c.Name[p.Length..])]);
        if (ranks.Contains(-1))
        {
            return style;
        }

        if (ranks.SequenceEqual(ranks.Order()))
        {
            return style;
        }

        var sorted = children.Select((c, i) => (c.Text, Rank: ranks[i], Index: i)).OrderBy(c => c.Rank).ThenBy(c => c.Index);
        return style[..open] + string.Concat(sorted.Select(c => c.Text)) + style[close..];
    }

    /// <summary>
    /// Elementos hijos de primer nivel de un fragmento, cada uno con el espacio que lo precede.
    /// Devuelve <c>null</c> si el fragmento tiene texto, comentarios u otra cosa que no sean elementos.
    /// </summary>
    private static List<(string Name, string Text)>? TopLevelElements(string inner)
    {
        var result = new List<(string, string)>();
        var depth = 0;
        var start = 0;
        string? name = null;
        var position = 0;
        foreach (Match tag in Regex.Matches(inner, "<(/?)([\\w.:-]+)[^>]*?(/?)>", RegexOptions.CultureInvariant, Timeout))
        {
            if (inner.AsSpan(position, tag.Index - position).Trim().Length > 0)
            {
                return null;
            }

            position = tag.Index + tag.Length;
            var closing = tag.Groups[1].Length > 0;
            var selfClosing = tag.Groups[3].Length > 0;
            if (depth == 0)
            {
                if (closing)
                {
                    return null;
                }

                name = tag.Groups[2].Value;
            }

            depth += closing ? -1 : selfClosing ? 0 : 1;
            if (depth == 0)
            {
                result.Add((name!, inner[start..position]));
                start = position;
            }
        }

        return depth == 0 && inner.AsSpan(position).Trim().Length == 0 ? result : null;
    }
}
