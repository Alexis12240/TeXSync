using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TeXSync.Rendering;

/// <summary>
/// Los marcadores del PDF (el panel de títulos de los visores), como los que Word crea «a partir de los títulos». El
/// lienzo PDF de Skia no los escribe: se añaden al archivo ya hecho con una actualización incremental (los objetos
/// nuevos, el catálogo con <c>/Outlines</c> y una tabla de referencias que remite a la anterior), sin tocar sus bytes.
/// </summary>
internal static partial class PdfOutline
{
    /// <summary>Un título: en qué página (desde 0), dónde (en puntos desde arriba a la izquierda), su nivel y su texto.</summary>
    public readonly record struct Entry(int Page, double X, double Y, int Level, string Title);

    /// <summary>El PDF con los marcadores, o el mismo si no hay títulos o su estructura no es la esperada.</summary>
    /// <param name="heights">Alto de cada página en puntos, para medir desde abajo como PDF.</param>
    public static byte[] Add(byte[] pdf, IReadOnlyList<Entry> entries, IReadOnlyList<double> heights)
    {
        if (entries.Count == 0)
        {
            return pdf;
        }

        var text = Encoding.Latin1.GetString(pdf);
        if (StartXref().Matches(text) is not { Count: > 0 } starts || Trailer().Matches(text) is not { Count: > 0 } trailers)
        {
            return pdf;
        }

        var previous = long.Parse(starts[^1].Groups[1].Value, CultureInfo.InvariantCulture);
        var trailer = trailers[^1].Groups[1].Value;
        if (Reference("Root").Match(trailer) is not { Success: true } rootMatch || SizeOf().Match(trailer) is not { Success: true } sizeMatch)
        {
            return pdf;
        }

        var root = int.Parse(rootMatch.Groups[1].Value, CultureInfo.InvariantCulture);
        var size = int.Parse(sizeMatch.Groups[1].Value, CultureInfo.InvariantCulture);
        if (Dictionary(text, root) is not { } catalog || catalog.Contains("/Outlines", StringComparison.Ordinal)
            || Reference("Pages").Match(catalog) is not { Success: true } pagesMatch)
        {
            return pdf;
        }

        var pages = new List<int>();
        Collect(text, int.Parse(pagesMatch.Groups[1].Value, CultureInfo.InvariantCulture), pages, 0);
        var usable = entries.Where(e => e.Page >= 0 && e.Page < pages.Count && e.Page < heights.Count).ToList();
        if (usable.Count == 0)
        {
            return pdf;
        }

        // El árbol: cada título cuelga del último anterior de nivel menor.
        var outlines = size;
        var first = size + 1;
        var parent = new int[usable.Count];
        var stack = new List<int>();
        for (var i = 0; i < usable.Count; i++)
        {
            while (stack.Count > 0 && usable[stack[^1]].Level >= usable[i].Level)
            {
                stack.RemoveAt(stack.Count - 1);
            }

            parent[i] = stack.Count > 0 ? stack[^1] : -1;
            stack.Add(i);
        }

        List<int> Children(int of) => [.. Enumerable.Range(0, usable.Count).Where(i => parent[i] == of)];
        int Descendants(int of) => Children(of).Sum(c => 1 + Descendants(c));
        string Ref(int item) => $"{first + item} 0 R";

        var output = new MemoryStream();
        output.Write(pdf);
        var offsets = new SortedDictionary<int, long>();
        void Write(int number, string body)
        {
            var bytes = Encoding.Latin1.GetBytes($"\n{number} 0 obj\n{body}\nendobj");
            offsets[number] = output.Length + 1;
            output.Write(bytes);
        }

        var top = Children(-1);
        Write(outlines, $"<< /Type /Outlines /First {Ref(top[0])} /Last {Ref(top[^1])} /Count {usable.Count} >>");
        for (var i = 0; i < usable.Count; i++)
        {
            var siblings = Children(parent[i]);
            var index = siblings.IndexOf(i);
            var children = Children(i);
            var entry = usable[i];
            var body = new StringBuilder($"<< /Title {Utf16(entry.Title)} /Parent {(parent[i] < 0 ? $"{outlines} 0 R" : Ref(parent[i]))}");
            if (index > 0)
            {
                body.Append(CultureInfo.InvariantCulture, $" /Prev {Ref(siblings[index - 1])}");
            }

            if (index + 1 < siblings.Count)
            {
                body.Append(CultureInfo.InvariantCulture, $" /Next {Ref(siblings[index + 1])}");
            }

            if (children.Count > 0)
            {
                body.Append(CultureInfo.InvariantCulture, $" /First {Ref(children[0])} /Last {Ref(children[^1])} /Count {Descendants(i)}");
            }

            body.Append(CultureInfo.InvariantCulture, $" /Dest [{pages[entry.Page]} 0 R /XYZ {Number(entry.X)} {Number(heights[entry.Page] - entry.Y)} null] >>");
            Write(first + i, body.ToString());
        }

        Write(root, catalog[..catalog.LastIndexOf(">>", StringComparison.Ordinal)] + $" /Outlines {outlines} 0 R /PageMode /UseOutlines >>");

        // Tabla de referencias de lo nuevo, en subsecciones de números seguidos, y el tráiler que remite a la anterior.
        var xref = output.Length + 1;
        var table = new StringBuilder("\nxref\n0 1\n0000000000 65535 f\r\n");
        var numbers = offsets.Keys.ToList();
        for (var start = 0; start < numbers.Count;)
        {
            var end = start;
            while (end + 1 < numbers.Count && numbers[end + 1] == numbers[end] + 1)
            {
                end++;
            }

            table.Append(CultureInfo.InvariantCulture, $"{numbers[start]} {end - start + 1}\n");
            for (var k = start; k <= end; k++)
            {
                table.Append(CultureInfo.InvariantCulture, $"{offsets[numbers[k]]:D10} 00000 n\r\n");
            }

            start = end + 1;
        }

        var info = Reference("Info").Match(trailer) is { Success: true } infoMatch ? $" /Info {infoMatch.Groups[1].Value} 0 R" : string.Empty;
        table.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {first + usable.Count} /Root {root} 0 R{info} /Prev {previous} >>\nstartxref\n{xref}\n%%EOF\n");
        output.Write(Encoding.Latin1.GetBytes(table.ToString()));
        return output.ToArray();
    }

    /// <summary>Las páginas de un nodo del árbol de páginas, en orden.</summary>
    private static void Collect(string text, int node, List<int> pages, int depth)
    {
        if (depth > 32 || Dictionary(text, node) is not { } dictionary)
        {
            return;
        }

        if (Kids().Match(dictionary) is not { Success: true } kids)
        {
            pages.Add(node);
            return;
        }

        foreach (Match kid in Indirect().Matches(kids.Groups[1].Value))
        {
            Collect(text, int.Parse(kid.Groups[1].Value, CultureInfo.InvariantCulture), pages, depth + 1);
        }
    }

    /// <summary>El diccionario del objeto <paramref name="number"/> (de su último «n 0 obj»), con sus diccionarios anidados.</summary>
    private static string? Dictionary(string text, int number)
    {
        var header = Regex.Matches(text, $@"(?m)^{number} 0 obj\s*", RegexOptions.CultureInvariant);
        if (header.Count == 0)
        {
            return null;
        }

        var start = header[^1].Index + header[^1].Length;
        if (string.CompareOrdinal(text, start, "<<", 0, 2) != 0)
        {
            return null;
        }

        var depth = 0;
        for (var i = start; i + 1 < text.Length; i++)
        {
            if (text[i] == '<' && text[i + 1] == '<')
            {
                depth++;
                i++;
            }
            else if (text[i] == '>' && text[i + 1] == '>')
            {
                depth--;
                i++;
                if (depth == 0)
                {
                    return text[start..(i + 1)];
                }
            }
        }

        return null;
    }

    /// <summary>Un texto como cadena PDF en UTF-16 (hexadecimal, con su marca de orden).</summary>
    private static string Utf16(string value) => "<FEFF" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(value)) + ">";

    private static string Number(double value) => Math.Round(value, 2).ToString(CultureInfo.InvariantCulture);

    private static Regex Reference(string key) => new($@"/{key}\s+(\d+)\s+0\s+R", RegexOptions.CultureInvariant);

    [GeneratedRegex(@"startxref\s+(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex StartXref();

    [GeneratedRegex(@"trailer\s*(<<.*?>>)\s*startxref", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Trailer();

    [GeneratedRegex(@"/Size\s+(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex SizeOf();

    [GeneratedRegex(@"/Kids\s*\[([^\]]*)\]", RegexOptions.CultureInvariant)]
    private static partial Regex Kids();

    [GeneratedRegex(@"(\d+)\s+0\s+R", RegexOptions.CultureInvariant)]
    private static partial Regex Indirect();
}
