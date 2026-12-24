using System.Collections.Immutable;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Dónde cortaba sus renglones el archivo del que vino cada párrafo (<see cref="LineBreaks"/>), que Word no tiene dónde guardar:
/// van en una parte de datos propios, que Word conserva sin tocarla. Cada párrafo se busca por su texto, así que da igual que en
/// Word se añadan o se quiten otros; los que cambiaron de texto o de letra se quedan sin ellos.
/// </summary>
internal static class WordLines
{
    private const string Namespace = "urn:texsync:lines";

    private static readonly XNamespace L = Namespace;

    /// <summary>La parte que los tiene en un paquete, si la hay.</summary>
    public static string? PartOf(ZipArchive zip, PackageIndex index) => index.PartsOfType("/customXml")
        .FirstOrDefault(p => PackageIndex.Entry(zip, p) is { } entry && PackageIndex.ReadText(zip, entry).Contains(Namespace, StringComparison.Ordinal));

    /// <summary>La parte con los de un documento; <c>null</c> si no tiene ninguno.</summary>
    public static byte[]? Write(Document document)
    {
        var root = new XElement(L + "lines", new XAttribute("xmlns", Namespace));
        foreach (var paragraph in Paragraphs(document.Blocks))
        {
            if (paragraph.Breaks is { } breaks && breaks.Valid(paragraph, document.Styles.Resolve(paragraph)).Select(v => v.Line).ToImmutableArray() is { IsEmpty: false } lines)
            {
                root.Add(new XElement(L + "p", new XAttribute("t", KeyOf(paragraph)), new XAttribute("w", breaks.Width.ToString(CultureInfo.InvariantCulture)), new XAttribute("h", Together(lines)),
                    string.Join(' ', lines.Select(l => string.Create(CultureInfo.InvariantCulture, $"{l.Length}{(l.IsDivided ? "-" : string.Empty)}{(l.Room is { } room ? $":{room}" : string.Empty)}")))));
            }
        }

        return root.HasElements ? Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" + root.ToString(SaveOptions.DisableFormatting)) : null;
    }

    /// <summary>Devuelve a cada párrafo los suyos.</summary>
    public static ImmutableArray<Block> Read(string xml, ImmutableArray<Block> blocks, StyleSheet styles)
    {
        var read = XDocument.Parse(xml).Root!.Elements(L + "p").GroupBy(p => (string?)p.Attribute("t") ?? string.Empty).ToDictionary(g => g.Key, g => new Queue<XElement>(g), StringComparer.Ordinal);
        return Map(blocks);

        ImmutableArray<Block> Map(ImmutableArray<Block> from) => [.. from.Select(block => block switch
        {
            Paragraph paragraph when read.TryGetValue(KeyOf(paragraph), out var same) && same.TryDequeue(out var lines) => Of(paragraph, lines),
            Table table => table with { Rows = [.. table.Rows.Select(r => r with { Cells = [.. r.Cells.Select(c => c with { Blocks = Map(c.Blocks) })] })] },
            _ => block,
        })];

        Paragraph Of(Paragraph paragraph, XElement element)
        {
            var ends = ImmutableArray.CreateBuilder<WrittenLine>();
            foreach (var part in element.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var fields = part.Split(':');
                if (!int.TryParse(fields[0].TrimEnd('-'), NumberStyles.None, CultureInfo.InvariantCulture, out var length))
                {
                    return paragraph;
                }

                double? room = fields.Length > 1 && double.TryParse(fields[1], CultureInfo.InvariantCulture, out var free) ? free : null;
                ends.Add(new WrittenLine(length, fields[0].EndsWith('-'), Room: room));
            }

            if (!double.TryParse((string?)element.Attribute("w"), CultureInfo.InvariantCulture, out var width))
            {
                return paragraph;
            }

            // Con otra letra o en negrita, el mismo texto ya no mide lo mismo.
            var breaks = new LineBreaks(width, ends.ToImmutable()).Sealed(paragraph, styles.Resolve(paragraph));
            return Together(breaks.Ends) == (string?)element.Attribute("h") ? paragraph with { Breaks = breaks } : paragraph;
        }
    }

    private static IEnumerable<Paragraph> Paragraphs(IEnumerable<Block> blocks) => blocks.SelectMany(b => b switch
    {
        Paragraph paragraph => [paragraph],
        Table table => Paragraphs(table.Rows.SelectMany(r => r.Cells).SelectMany(c => c.Blocks)),
        _ => Enumerable.Empty<Paragraph>(),
    });

    private static string KeyOf(Paragraph paragraph) => Print(paragraph.PlainText);

    private static string Together(ImmutableArray<WrittenLine> lines) => Print(string.Join(' ', lines.Select(l => l.Hash.ToString("x", CultureInfo.InvariantCulture))));

    /// <summary>Huella corta y siempre igual de un texto.</summary>
    private static string Print(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 8));
}
