using System.Collections.Immutable;
using System.Globalization;
using Avalonia.Platform.Storage;
using TeXSync.Conversion;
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

    /// <summary>Los formatos sin páginas: se abren como un documento nuevo y se exportan, pero no se guarda en ellos.</summary>
    public static IReadOnlyList<FilePickerFileType> LightTypes { get; } =
    [
        new("Markdown") { Patterns = ["*.md", "*.markdown"] },
        new("Texto enriquecido (RTF)") { Patterns = ["*.rtf"] },
        new("Página web") { Patterns = ["*.html", "*.htm"] },
        new("Texto sin formato") { Patterns = ["*.txt"] },
    ];

    public static IReadOnlyList<FilePickerFileType> OpenTypes { get; } =
    [
        new FilePickerFileType("Documentos (TeXSync, Word, PowerPoint, LaTeX y PDF)")
        {
            Patterns = ["*.tsync", "*.docx", "*.docm", "*.dotx", "*.dotm", "*.pptx", "*.pptm", "*.potx", "*.potm", "*.tex", "*.pdf", "*.md", "*.markdown", "*.rtf", "*.html", "*.htm", "*.txt"],
        },
        ProjectFiles, WordFiles, PowerPointFiles, LatexFiles, PdfFiles, TemplateFiles, WordMacroFiles, PowerPointMacroFiles, .. LightTypes,
    ];

    public static bool IsPdf(string name) => Path.GetExtension(name).Equals(Pdf, StringComparison.OrdinalIgnoreCase);

    /// <summary>¿Es una plantilla? Se abre como un documento nuevo sin nombre, y nunca se guarda en ella.</summary>
    public static bool IsTemplate(string name) => TemplateOf(name) is not null;

    /// <summary>¿Se abre como un documento nuevo? Una plantilla, y los formatos en los que no cabe todo lo que se edita.</summary>
    public static bool OpensAsNew(string name) => IsTemplate(name) || LightOf(name) is not null;

    /// <summary>El formato sin páginas de ese archivo; <c>null</c> si es de otro.</summary>
    public static FileFormat? LightOf(string name) => Path.GetExtension(name).ToUpperInvariant() switch
    {
        ".MD" or ".MARKDOWN" => FileFormat.Markdown,
        ".RTF" => FileFormat.Rtf,
        ".HTML" or ".HTM" => FileFormat.Html,
        ".TXT" => FileFormat.Text,
        _ => null,
    };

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

    public static Document Load(string path) => ProjectFile.IsProject(path) ? ProjectFile.Read(path) : Converter.Load(path, KindOf(path), Defaults);

    public static Document Load(Stream stream, string name)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return Load(buffer.ToArray(), name, null);
    }

    /// <summary>Abre una copia guardada en otra carpeta (la de recuperación); un .tex busca sus figuras en <paramref name="directory"/>.</summary>
    public static Document Load(byte[] content, string name, string? directory) => Converter.Load(content, KindOf(name), directory, name, Defaults);

    /// <summary>El formato de un archivo para el motor de conversión.</summary>
    private static FileFormat KindOf(string name) => IsPdf(name) ? FileFormat.Pdf : LightOf(name) ?? FormatOf(name) switch
    {
        Latex => FileFormat.Latex,
        PowerPoint => FileFormat.PowerPoint,
        _ => FileFormat.Word,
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
        if (LightOf(path) is { } light)
        {
            var (content, figures, notices) = Light(document, light, path);
            foreach (var figure in figures)
            {
                var target = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, figure.Path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, figure.Bytes.Span);
            }

            File.WriteAllBytes(path, content);
            return notices;
        }

        var (ready, lost) = Prepared(document, path);
        switch (FormatOf(path))
        {
            case Latex:
                return LatexFile.Save(ready, path, Converter.Painter).AddRange(lost);
            case PowerPoint:
                PptxFile.Save(ready, path);
                return lost;
            default:
                DocxFile.Save(ready, path);
                return lost;
        }
    }

    /// <summary>El aviso de que las macros del documento no caben en ese archivo; vacío si no se pierde ninguna.</summary>
    private static ImmutableArray<string> LostMacros(Document document, string name) =>
        KeepsMacros(name) || !HasMacros(document) ? [] : ["sus macros no se guardaron: solo caben en un archivo .docm o .pptm"];

    public static ImmutableArray<string> Save(Document document, Stream stream, string name)
    {
        if (LightOf(name) is { } light)
        {
            var (content, figures, notices) = Light(document, light, name);
            stream.Write(content);
            return figures.IsEmpty ? notices : notices.Add("sus imágenes no se guardaron: aquí no se puede crear su carpeta");
        }

        var (ready, lost) = Prepared(document, name);
        switch (FormatOf(name))
        {
            case Latex:
                return LatexFile.Save(ready, stream, Converter.Painter).AddRange(lost);
            case PowerPoint:
                PptxFile.Save(ready, stream, KeepsMacros(name));
                return lost;
            default:
                DocxFile.Save(ready, stream, KeepsMacros(name));
                return lost;
        }
    }

    private static ConversionDefaults Defaults => new(RegionalPage, Language);

    /// <summary>Escribe una copia en un formato sin páginas, con sus imágenes en una carpeta al lado si van aparte.</summary>
    private static (byte[] Content, ImmutableArray<CompanionFile> Figures, ImmutableArray<string> Notices) Light(Document document, FileFormat format, string name)
    {
        var result = Converter.Convert(TexDrawings.Complete(document), format, Defaults, Path.GetFileNameWithoutExtension(name) + "_imagenes");
        return (result.Content, result.Figures, result.Notices(format).AddRange(LostMacros(document, name)));
    }

    /// <summary>El documento listo para el formato de ese archivo, con los dibujos de LaTeX que Office no sabe hacer, y lo que no cabe en él.</summary>
    private static (Document Ready, ImmutableArray<string> Lost) Prepared(Document document, string name)
    {
        var format = KindOf(name);
        var complete = format == FileFormat.Latex ? document : TexDrawings.Complete(document);
        var ready = Converter.Prepare(complete, format, Defaults);
        return (ready, Converter.Lost(complete, ready, format).AddRange(LostMacros(document, name)));
    }

    /// <summary>El pintor de figuras de LaTeX del motor.</summary>
    public static LatexPainter Painter => Converter.Painter;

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
}
