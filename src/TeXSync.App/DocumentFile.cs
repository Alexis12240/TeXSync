using System.Collections.Immutable;
using System.Globalization;
using Avalonia.Platform.Storage;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Formats.Pdf;
using TeXSync.Formats.Pptx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>
/// Formatos de archivo que abre y guarda la app, según la extensión. Guardar un documento en el formato del que vino
/// conserva lo no editado; en otro, lo convierte.
/// </summary>
internal static class DocumentFile
{
    public const string Latex = ".tex";
    public const string Word = ".docx";
    public const string PowerPoint = ".pptx";

    /// <summary>Se abre, pero no se guarda en él: se exporta.</summary>
    private const string Pdf = ".pdf";

    /// <summary>Extensiones de los formatos que se guardan.</summary>
    public static IReadOnlyList<string> Extensions { get; } = [Word, Latex, PowerPoint];

    private static readonly FilePickerFileType WordFiles = new("Documento de Word") { Patterns = ["*.docx"] };
    private static readonly FilePickerFileType LatexFiles = new("Documento de LaTeX") { Patterns = ["*.tex"] };
    private static readonly FilePickerFileType PowerPointFiles = new("Presentación de PowerPoint") { Patterns = ["*.pptx"] };

    private static readonly FilePickerFileType PdfFiles = new("PDF") { Patterns = ["*.pdf"] };

    public static IReadOnlyList<FilePickerFileType> OpenTypes { get; } =
        [new FilePickerFileType("Documentos (Word, PowerPoint, LaTeX y PDF)") { Patterns = ["*.docx", "*.pptx", "*.tex", "*.pdf"] }, WordFiles, PowerPointFiles, LatexFiles, PdfFiles];

    /// <summary>¿Es de un formato que solo se abre? Al guardar hay que elegir otro archivo, para no pisar el original.</summary>
    public static bool IsReadOnly(string name) => Path.GetExtension(name).Equals(Pdf, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Extensión del formato de un archivo. Si aún no tiene nombre o no es de los que se conocen, la de su
    /// <paramref name="document"/>: PowerPoint si es una presentación y, si no, Word.
    /// </summary>
    public static string FormatOf(string name, Document? document = null) =>
        Extensions.FirstOrDefault(e => Path.GetExtension(name).Equals(e, StringComparison.OrdinalIgnoreCase)) ?? (document?.Kind == DocumentKind.Presentation ? PowerPoint : Word);

    /// <summary>Formatos para guardar, con el del documento primero.</summary>
    public static IReadOnlyList<FilePickerFileType> SaveTypes(string format) => format switch
    {
        PowerPoint => [PowerPointFiles, LatexFiles, WordFiles],
        Latex => [LatexFiles, WordFiles, PowerPointFiles],
        _ => [WordFiles, LatexFiles, PowerPointFiles],
    };

    public static Document Load(string path) => IsReadOnly(path) ? PdfImport.Load(path) : FormatOf(path) switch
    {
        Latex => LatexFile.Load(path),
        PowerPoint => PptxFile.Load(path),
        _ => DocxFile.Load(path),
    };

    public static Document Load(Stream stream, string name)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return Load(buffer.ToArray(), name, null);
    }

    /// <summary>Abre una copia guardada en otra carpeta (la de recuperación); un .tex busca sus figuras en <paramref name="directory"/>.</summary>
    public static Document Load(byte[] content, string name, string? directory) => IsReadOnly(name) ? PdfImport.Load(content) : FormatOf(name) switch
    {
        Latex => LatexFile.Load(content, directory, name),
        PowerPoint => PptxFile.Load(new MemoryStream(content)),
        _ => DocxFile.Load(new MemoryStream(content)),
    };

    /// <summary>Guarda en el formato de la extensión. Devuelve avisos de lo que no tiene equivalente en él.</summary>
    public static ImmutableArray<string> Save(Document document, string path)
    {
        switch (FormatOf(path))
        {
            case Latex:
                return LatexFile.Save(document, path, Painter);
            case PowerPoint:
                PptxFile.Save(ForOffice(document, PowerPoint), path);
                return [];
            default:
                DocxFile.Save(ForOffice(document, Word), path);
                return [];
        }
    }

    public static ImmutableArray<string> Save(Document document, Stream stream, string name)
    {
        switch (FormatOf(name))
        {
            case Latex:
                return LatexFile.Save(document, stream, Painter);
            case PowerPoint:
                PptxFile.Save(ForOffice(document, PowerPoint), stream);
                return [];
            default:
                DocxFile.Save(ForOffice(document, Word), stream);
                return [];
        }
    }

    /// <summary>LaTeX no admite gráficos ni imágenes SVG, EMF, GIF...: las lleva dibujadas.</summary>
    private static readonly LatexPainter Painter = new(Pictures.ToPng, Pictures.Draw);

    /// <summary>
    /// El documento convertido al otro tipo, como quedaría guardado y vuelto a abrir: un artículo pasa a presentación de
    /// PowerPoint, y una presentación, a artículo de Word (ADR-0033).
    /// </summary>
    public static Document Converted(Document document)
    {
        var format = document.Kind == DocumentKind.Article ? PowerPoint : Word;
        using var buffer = new MemoryStream();
        Save(document, buffer, format);
        return Load(buffer.ToArray(), format, null);
    }

    /// <summary>Página de un documento nuevo en la región del sistema.</summary>
    public static PageSetup RegionalPage => PageSetup.ForRegion(RegionInfo.CurrentRegion.TwoLetterISORegionName);

    /// <summary>Idioma de un documento nuevo.</summary>
    public static string Language => CultureInfo.CurrentCulture.Name is { Length: > 0 } name ? name : "es-ES";

    /// <summary>
    /// Con el tipo que guarda su formato (en Word todo es un artículo, y en PowerPoint, una presentación) y las figuras en
    /// PDF de LaTeX, que Office no entiende, con su copia en PNG.
    /// </summary>
    private static Document ForOffice(Document document, string format)
    {
        if (format == Word)
        {
            document = document.AsArticle(RegionalPage);
        }
        else if (!document.ArePlaced())
        {
            // Una de Beamer conserva su proporción; un artículo estrena una panorámica.
            var width = document is { Kind: DocumentKind.Presentation, Page: { } page } ? Slides.WideHeight * (page.Width.Emu / (double)page.Height.Emu) : Slides.WideWidth;
            document = document.AsSlides(PptxFile.New(width, Slides.WideHeight, document.Styles.DefaultParagraph.Language ?? Language));
        }

        return Pictures.WithPixels(document);
    }
}
