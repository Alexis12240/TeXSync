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

    /// <summary>Se abre tal cual (<see cref="MainWindow.ShowPdf"/>); como documento, solo se lee.</summary>
    public const string Pdf = ".pdf";

    private const string WordMacros = ".docm";
    private const string PowerPointMacros = ".pptm";

    /// <summary>Extensiones de los formatos que se guardan, sin la de los proyectos (<see cref="ProjectFile"/>).</summary>
    public static IReadOnlyList<string> Extensions { get; } = [Word, Latex, PowerPoint, WordMacros, PowerPointMacros];

    private static readonly FilePickerFileType ProjectFiles = new("Proyecto de TeXSync") { Patterns = ["*.tsync"] };
    private static readonly FilePickerFileType WordFiles = new("Documento de Word") { Patterns = ["*.docx"] };
    private static readonly FilePickerFileType LatexFiles = new("Documento de LaTeX") { Patterns = ["*.tex"] };
    private static readonly FilePickerFileType PowerPointFiles = new("Presentación de PowerPoint") { Patterns = ["*.pptx"] };

    private static readonly FilePickerFileType WordMacroFiles = new("Documento de Word con macros") { Patterns = ["*.docm"] };
    private static readonly FilePickerFileType PowerPointMacroFiles = new("Presentación de PowerPoint con macros") { Patterns = ["*.pptm"] };
    private static readonly FilePickerFileType TemplateFiles = new("Plantillas de Word y PowerPoint") { Patterns = ["*.dotx", "*.dotm", "*.potx", "*.potm"] };

    public static readonly FilePickerFileType PdfFiles = new("PDF") { Patterns = ["*.pdf"], MimeTypes = ["application/pdf"] };

    public static IReadOnlyList<FilePickerFileType> OpenTypes { get; } =
    [
        new FilePickerFileType("Documentos (TeXSync, Word, PowerPoint, LaTeX y PDF)")
        {
            Patterns = ["*.tsync", "*.docx", "*.docm", "*.dotx", "*.dotm", "*.pptx", "*.pptm", "*.potx", "*.potm", "*.tex", "*.pdf"],
        },
        ProjectFiles, WordFiles, PowerPointFiles, LatexFiles, PdfFiles, TemplateFiles, WordMacroFiles, PowerPointMacroFiles,
    ];

    public static bool IsPdf(string name) => Path.GetExtension(name).Equals(Pdf, StringComparison.OrdinalIgnoreCase);

    /// <summary>¿Es una plantilla? Se abre como un documento nuevo sin nombre, y nunca se guarda en ella.</summary>
    public static bool IsTemplate(string name) => TemplateOf(name) is not null;

    private static string? TemplateOf(string name) => Path.GetExtension(name).ToUpperInvariant() switch
    {
        ".DOTX" or ".DOTM" => Word,
        ".POTX" or ".POTM" => PowerPoint,
        _ => null,
    };

    /// <summary>¿El documento viene de un archivo con macros? No se ejecutan nunca.</summary>
    public static bool HasMacros(Document document) => DocxFile.HasMacros(document) || PptxFile.HasMacros(document);

    /// <summary>La extensión con la que se guarda entero lo que trae el documento: si trae macros, la que las admite.</summary>
    public static string ExtensionFor(string format, Document document) => format switch
    {
        Word when DocxFile.HasMacros(document) => WordMacros,
        PowerPoint when PptxFile.HasMacros(document) => PowerPointMacros,
        _ => format,
    };

    private static bool KeepsMacros(string name) => Path.GetExtension(name).ToUpperInvariant() is ".DOCM" or ".PPTM";

    /// <summary>
    /// Extensión del formato de un archivo: la de Word o PowerPoint también para sus plantillas y archivos con macros. Si aún no tiene nombre o no es de los que se conocen, la de su
    /// <paramref name="document"/>: LaTeX si se leyó de su código, PowerPoint si es una presentación y, si no, Word.
    /// </summary>
    public static string FormatOf(string name, Document? document = null) =>
        TemplateOf(name) ?? Path.GetExtension(name).ToUpperInvariant() switch
        {
            ".DOCX" or ".DOCM" => Word,
            ".PPTX" or ".PPTM" => PowerPoint,
            ".TEX" => Latex,
            _ when document is not null && LatexFile.IsSourceOf(document) => Latex,
            _ => document?.Kind == DocumentKind.Presentation ? PowerPoint : Word,
        };

    /// <summary>Formatos para Guardar como: el proyecto y los demás; primero <paramref name="project"/> o el del documento.</summary>
    public static IReadOnlyList<FilePickerFileType> SaveTypes(string format, Document document, bool project) =>
        project ? [ProjectFiles, .. SaveTypes(format, document)] : [.. SaveTypes(format, document).Take(1), ProjectFiles, .. SaveTypes(format, document).Skip(1)];

    /// <summary>Formatos para exportar, con el del documento primero.</summary>
    public static IReadOnlyList<FilePickerFileType> SaveTypes(string format, Document document) => ExtensionFor(format, document) switch
    {
        WordMacros => [WordMacroFiles, WordFiles, LatexFiles, PowerPointFiles],
        PowerPointMacros => [PowerPointMacroFiles, PowerPointFiles, LatexFiles, WordFiles],
        PowerPoint => [PowerPointFiles, LatexFiles, WordFiles],
        Latex => [LatexFiles, WordFiles, PowerPointFiles],
        _ => [WordFiles, LatexFiles, PowerPointFiles],
    };

    /// <summary>Las letras de Windows, de Office y de TeXSync, para que un PDF se abra con la suya.</summary>
    private static PdfFonts InstalledFonts => new(OfficeFonts.All, (family, bold, italic) => OfficeFonts.Measure(family, bold, italic) is var (above, below, advance) ? new PdfFontMeasure(above, below, advance) : null) { FormulaHeight = FormulaView.HeightOf };

    public static Document Load(string path) => IsPdf(path) ? PdfImport.Load(path, InstalledFonts) : ProjectFile.IsProject(path) ? ProjectFile.Read(path) : FormatOf(path) switch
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
    public static Document Load(byte[] content, string name, string? directory) => IsPdf(name) ? PdfImport.Load(content, InstalledFonts) : FormatOf(name) switch
    {
        Latex => LatexFile.Load(content, directory, name),
        PowerPoint => PptxFile.Load(new MemoryStream(content)),
        _ => DocxFile.Load(new MemoryStream(content)),
    };

    /// <summary>Un documento nuevo a partir de una plantilla, con cada marca cambiada por su texto.</summary>
    /// <param name="directory">Dónde están las imágenes y los demás archivos de una de LaTeX; si no, van en <paramref name="files"/>.</param>
    public static Document FromTemplate(byte[] content, string format, string? directory, IReadOnlyDictionary<string, string> marks, Dictionary<string, ReadOnlyMemory<byte>>? files = null) => format switch
    {
        Latex => LatexFile.LoadTemplate(content, directory, marks, files),
        PowerPoint => PptxFile.LoadTemplate(content, marks),
        _ => DocxFile.LoadTemplate(content, marks),
    };

    /// <summary>Guarda en el formato de la extensión. Devuelve avisos de lo que no tiene equivalente en él.</summary>
    public static ImmutableArray<string> Save(Document document, string path)
    {
        var lost = LostMacros(document, path);
        switch (FormatOf(path))
        {
            case Latex:
                return LatexFile.Save(document, path, Painter).AddRange(lost);
            case PowerPoint:
                PptxFile.Save(ForOffice(document, PowerPoint), path);
                return lost;
            default:
                DocxFile.Save(ForOffice(document, Word), path);
                return lost;
        }
    }

    /// <summary>El aviso de que las macros del documento no caben en ese archivo; vacío si no se pierde ninguna.</summary>
    private static ImmutableArray<string> LostMacros(Document document, string name) =>
        KeepsMacros(name) || !HasMacros(document) ? [] : ["sus macros no se guardaron: solo caben en un archivo .docm o .pptm"];

    public static ImmutableArray<string> Save(Document document, Stream stream, string name)
    {
        var lost = LostMacros(document, name);
        switch (FormatOf(name))
        {
            case Latex:
                return LatexFile.Save(document, stream, Painter).AddRange(lost);
            case PowerPoint:
                PptxFile.Save(ForOffice(document, PowerPoint), stream, KeepsMacros(name));
                return lost;
            default:
                DocxFile.Save(ForOffice(document, Word), stream, KeepsMacros(name));
                return lost;
        }
    }

    /// <summary>LaTeX no admite gráficos ni imágenes SVG, EMF, GIF...: las lleva dibujadas.</summary>
    public static readonly LatexPainter Painter = new(Pictures.ToPng, Pictures.Draw);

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
    public static string Language => Settings.Language is { Length: > 0 } chosen ? chosen : CultureInfo.CurrentCulture.Name is { Length: > 0 } name ? name : "es-ES";

    /// <summary>
    /// Con el tipo que guarda su formato (en Word todo es un artículo, y en PowerPoint, una presentación) y las figuras en
    /// PDF de LaTeX, que Office no entiende, con su copia en PNG.
    /// </summary>
    private static Document ForOffice(Document document, string format)
    {
        document = TexDrawings.Complete(document);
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

        else if (!PptxFile.IsSourceOf(document) && document.Page is { } sheet)
        {
            document = document.OnTemplate(PptxFile.New(sheet.Width, sheet.Height, document.Styles.DefaultParagraph.Language ?? Language)); // La de un .tex con diseño (ADR-0047).
        }

        return Pictures.WithPixels(document);
    }
}
