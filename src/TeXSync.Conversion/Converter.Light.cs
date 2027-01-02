using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Html;
using TeXSync.Formats.Markdown;
using TeXSync.Formats.OpenXml;
using TeXSync.Formats.Rtf;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Conversion;

/// <summary>
/// Los formatos sin páginas ni estilos propios (Markdown, HTML, RTF y texto): al abrirlos, su contenido pasa a un documento
/// nuevo de Word; al escribirlos, el documento va seguido, como un artículo.
/// </summary>
public static partial class Converter
{
    /// <summary>Una imagen más grande no se lee: será otra cosa.</summary>
    private const long LargestPicture = 64L << 20;

    /// <summary>Ancho del texto de una hoja corriente, en puntos.</summary>
    private const double TextWidth = 450;

    private static Document Import(byte[] content, FileFormat format, string? directory, ConversionDefaults? defaults, ImmutableArray<CompanionFile> companions = default)
    {
        (byte[] Bytes, string ContentType)? Find(string path) =>
            TypeOf(path) is not { } type ? null
            : !companions.IsDefaultOrEmpty && companions.FirstOrDefault(c => c.Path == path) is { } companion ? (companion.Bytes.ToArray(), type)
            : directory is not null && Beside(directory, path) is { } bytes ? (bytes, type) : null;

        MarkdownPicture? Picture(string path)
        {
            if (Find(path) is not var (bytes, type) || new Resource(type, bytes) is not { } resource || Pictures.SizeOf(resource) is not { Width: > 0, Height: > 0 } size)
            {
                return null;
            }

            var scale = Math.Min(0.75, TextWidth / size.Width);
            return new MarkdownPicture(resource, Length.FromPoints(size.Width * scale), Length.FromPoints(size.Height * scale));
        }

        var clipping = format switch
        {
            FileFormat.Markdown => MarkdownFile.Read(Decoded(content), Picture),
            FileFormat.Html => HtmlClipboard.Read(Decoded(content), OfficeMath.Read, Find),
            FileFormat.Rtf => content.AsSpan().IndexOf("{\\rtf"u8) is >= 0 and < 16 ? RtfClipboard.Read(content) : throw new InvalidDataException("El archivo no es RTF."),
            _ => new Clipping([.. Decoded(content).ReplaceLineEndings("\n").TrimEnd('\n').Split('\n').Select(l => new Paragraph(null, l.Length > 0 ? [new TextRun(l)] : []))]),
        };
        var blank = DocxFile.New(defaults?.Page ?? PageSetup.Default, defaults?.Language ?? "es-ES");
        return clipping is null || clipping.Blocks.IsEmpty ? blank : blank.Receive(new Document(clipping.Blocks) { Styles = clipping.Styles, Resources = clipping.Resources });
    }

    private static (byte[] Content, ImmutableArray<CompanionFile> Figures) Export(Document document, FileFormat target, string figureFolder)
    {
        document = WithDrawnCharts(document);
        var figures = ImmutableArray<CompanionFile>.Empty;
        string text;
        switch (target)
        {
            case FileFormat.Markdown:
                (text, var pictures) = MarkdownFile.Write(ClippingOf(document), figureFolder, Pictures.ToPng);
                figures = [.. pictures.Select(p => new CompanionFile(p.Path, p.Bytes))];
                break;
            case FileFormat.Html:
                document = WithNotesAtEnd(WithOpenBoxes(document));
                text = HtmlClipboard.WritePage(ClippingOf(document), document.Info.Title ?? string.Empty, Pictures.ToPng, Pictures.ToPng);
                break;
            case FileFormat.Rtf:
                text = RtfClipboard.Write(ClippingOf(document), Pictures.ToPng, OfficeMath.Write);
                break;
            default:
                text = PlainText(WithNotesAtEnd(document));
                break;
        }

        return (new UTF8Encoding(false).GetBytes(text), figures);
    }

    private static Clipping ClippingOf(Document document) => new(document.Blocks) { Styles = document.Styles, Resources = document.Resources };

    /// <summary>El texto de un archivo: con su marca, en UTF-8 o, si no lo es, con la página de códigos de Windows.</summary>
    private static string Decoded(byte[] content)
    {
        using var reader = new StreamReader(new MemoryStream(content), new UTF8Encoding(false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: true);
        try
        {
            return reader.ReadToEnd();
        }
        catch (DecoderFallbackException)
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetString(content);
        }
    }

    private static string? TypeOf(string path) => Path.GetExtension(path.Split('?', '#')[0]).ToUpperInvariant() switch
    {
        ".PNG" => "image/png",
        ".JPG" or ".JPEG" => "image/jpeg",
        ".GIF" => "image/gif",
        ".BMP" => "image/bmp",
        ".TIF" or ".TIFF" => "image/tiff",
        ".SVG" => "image/svg+xml",
        _ => null,
    };

    /// <summary>
    /// Una imagen de la carpeta del archivo o de las de dentro. No sale de ahí ni va a la red: un archivo ajeno no debe poder
    /// meter en el documento otra cosa del equipo, ni avisar a nadie de que se abrió.
    /// </summary>
    private static byte[]? Beside(string directory, string path)
    {
        try
        {
            path = Uri.UnescapeDataString(path);
            if (path.Contains(':', StringComparison.Ordinal) || path.StartsWith('/') || path.StartsWith('\\'))
            {
                return null;
            }

            var root = Path.GetFullPath(directory);
            var file = new FileInfo(Path.GetFullPath(Path.Combine(root, path)));
            return file.FullName.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, StringComparison.Ordinal) && file is { Exists: true, LinkTarget: null, Length: < LargestPicture }
                ? File.ReadAllBytes(file.FullName) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Las notas, con su número donde estaban y su texto al final: HTML y el texto no tienen pie de página.</summary>
    private static Document WithNotesAtEnd(Document document)
    {
        var notes = new List<Block>();
        var body = Mapped(document.Blocks, inline =>
        {
            if (inline is not Note note)
            {
                return inline;
            }

            var mark = string.Create(CultureInfo.InvariantCulture, $"[{notes.Count + 1}]");
            notes.Add(note.Blocks is [Paragraph first, ..] ? new Paragraph(null, [new TextRun(mark + " "), .. first.Inlines]) : new Paragraph(null, [new TextRun(mark)]));
            notes.AddRange(note.Blocks.Skip(1));
            return new TextRun(mark, new RunFormat(Script: ScriptPosition.Superscript));
        });
        return notes.Count == 0 ? document : document with { Blocks = [.. body, .. notes] };
    }

    /// <summary>
    /// Para HTML, que no tiene formas: el contenido de cada cuadro va detrás del párrafo donde está anclado. Y un título con
    /// número es un título y no un elemento de una lista.
    /// </summary>
    private static Document WithOpenBoxes(Document document)
    {
        return document with { Blocks = Open(document.Blocks) };

        ImmutableArray<Block> Open(ImmutableArray<Block> blocks) => [.. blocks.SelectMany(IEnumerable<Block> (block) => block switch
        {
            Paragraph paragraph =>
            [
                document.Styles.Resolve(paragraph.StyleId) is { } style && (style.HeadingLevel ?? style.UnlistedLevel) is not null ? paragraph with { List = ListItem.None } : paragraph,
                .. paragraph.Inlines.OfType<PreservedInline>().Select(i => i.Shape).OfType<Shape>().SelectMany(s => s.Leaves())
                    .SelectMany(l => (l.Picture is { Length: > 0 } picture ? [new Paragraph(null, [new Image(picture, l.Width, l.Height, Crop: l.Crop)])] : Enumerable.Empty<Block>()).Concat(Open(l.Blocks))),
            ],
            Table table => [table with { Rows = [.. table.Rows.Select(r => r with { Cells = [.. r.Cells.Select(c => c with { Blocks = Open(c.Blocks) })] })] }],
            _ => [block],
        })];
    }

    /// <summary>Lo que cada formato no puede llevar, de lo que se echó en falta al volver a leerlo.</summary>
    private static ImmutableArray<ContentLoss> Real(ImmutableArray<ContentLoss> losses, FileFormat target) => [.. losses.Where(l => target switch
    {
        FileFormat.Text => l.Kind == ContentKind.Pictures, // Que el texto no lleva formato se sabe al elegirlo.
        FileFormat.Html => l.Kind is ContentKind.Words or ContentKind.Pictures or ContentKind.Tables or ContentKind.Equations or ContentKind.Comments,
        FileFormat.Rtf => l.Kind is ContentKind.Pictures or ContentKind.Comments, // Las notas, fórmulas y vínculos van, para Word: el lector de TeXSync no los recupera.
        _ => true,
    })];

    /// <summary>Los gráficos, dibujados como imágenes.</summary>
    private static Document WithDrawnCharts(Document document)
    {
        var resources = document.Resources;
        var blocks = Mapped(document.Blocks, inline =>
        {
            if (inline is not PreservedInline { Shape: { Chart: { } chart } shape } || Pictures.Draw(chart, shape.Width, shape.Height) is not { } png)
            {
                return inline;
            }

            (resources, var id) = resources.Add(new Resource("image/png", png), "png");
            return new Image(id, shape.Width, shape.Height);
        });
        return document with { Blocks = blocks, Resources = resources };
    }

    private static ImmutableArray<Block> Mapped(ImmutableArray<Block> blocks, Func<Inline, Inline> map) => [.. blocks.Select(block => block switch
    {
        Paragraph paragraph => paragraph with { Inlines = [.. paragraph.Inlines.Select(map)] },
        Table table => table with { Rows = [.. table.Rows.Select(r => r with { Cells = [.. r.Cells.Select(c => c with { Blocks = Mapped(c.Blocks, map) })] })] },
        _ => block,
    })];

    private static string PlainText(Document document)
    {
        var text = new StringBuilder();
        var numbers = new Dictionary<(int List, int Level), int>();
        Write(document.Blocks);
        return text.ToString();

        void Write(ImmutableArray<Block> blocks)
        {
            foreach (var block in blocks)
            {
                switch (block)
                {
                    case Paragraph paragraph:
                        text.Append(Mark(paragraph)).Append(TextOf(paragraph)).Append('\n');
                        foreach (var leaf in paragraph.Inlines.OfType<PreservedInline>().Select(i => i.Shape).OfType<Shape>().SelectMany(s => s.Leaves()))
                        {
                            Write(leaf.Blocks);
                        }

                        break;
                    case Table table:
                        foreach (var row in table.Rows)
                        {
                            text.AppendJoin('\t', row.Cells.Select(CellText)).Append('\n');
                        }

                        break;
                    default:
                        text.Append(block.PlainText).Append('\n');
                        break;
                }
            }
        }

        static string CellText(TableCell cell) => string.Join(' ', cell.Blocks.Select(b => b switch
        {
            Paragraph p => string.Join(' ', new[] { TextOf(p) }.Concat(p.Inlines.OfType<PreservedInline>().Select(i => i.Shape).OfType<Shape>().SelectMany(s => s.Leaves()).SelectMany(l => l.Blocks).Select(b => b.PlainText))),
            Table inner => string.Join(' ', inner.Rows.SelectMany(r => r.Cells).Select(CellText)),
            _ => b.PlainText,
        })).ReplaceLineEndings(" ").Trim();

        static string TextOf(Paragraph paragraph) => string.Concat(paragraph.Inlines
            .Where(i => i is not TextRun { Format.Hidden: true } && i.Wrapper?.Is(Wrapper.Deletion) != true)
            .Select(i => i is Equation equation ? equation.Latex : i.PlainText));

        string Mark(Paragraph paragraph)
        {
            if (document.Styles.ListOf(paragraph) is not { } item || document.Styles.Lists.GetValueOrDefault(item.List) is not { } definition)
            {
                return string.Empty;
            }

            var margin = new string(' ', 2 * item.Level);
            foreach (var deeper in numbers.Keys.Where(k => k.Level > item.Level).ToList())
            {
                numbers.Remove(deeper);
            }

            if (!definition.IsNumbered(item.Level))
            {
                return margin + "- ";
            }

            var number = numbers[(item.List, item.Level)] = numbers.TryGetValue((item.List, item.Level), out var last) ? last + 1 : definition.Level(item.Level)?.Start ?? 1;
            return string.Create(CultureInfo.InvariantCulture, $"{margin}{number}. ");
        }
    }
}
