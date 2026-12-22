using System.Collections.Immutable;
using Avalonia.Platform.Storage;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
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

    /// <summary>Extensiones de los formatos que se guardan.</summary>
    public static IReadOnlyList<string> Extensions { get; } = [Word, Latex, PowerPoint];

    private static readonly FilePickerFileType WordFiles = new("Documento de Word") { Patterns = ["*.docx"] };
    private static readonly FilePickerFileType LatexFiles = new("Documento de LaTeX") { Patterns = ["*.tex"] };
    private static readonly FilePickerFileType PowerPointFiles = new("Presentación de PowerPoint") { Patterns = ["*.pptx"] };

    public static IReadOnlyList<FilePickerFileType> OpenTypes { get; } =
        [new FilePickerFileType("Documentos (Word, PowerPoint y LaTeX)") { Patterns = ["*.docx", "*.pptx", "*.tex"] }, WordFiles, PowerPointFiles, LatexFiles];

    /// <summary>
    /// Extensión del formato de un archivo. Si aún no tiene nombre o no es de los que se conocen, la de su
    /// <paramref name="document"/>: PowerPoint si tiene diapositivas y, si no, Word.
    /// </summary>
    public static string FormatOf(string name, Document? document = null) =>
        Extensions.FirstOrDefault(e => Path.GetExtension(name).Equals(e, StringComparison.OrdinalIgnoreCase)) ?? (document?.ArePlaced() == true ? PowerPoint : Word);

    /// <summary>Formatos para guardar, con el del documento primero.</summary>
    public static IReadOnlyList<FilePickerFileType> SaveTypes(string format) => format switch
    {
        PowerPoint => [PowerPointFiles],
        Latex => [LatexFiles, WordFiles],
        _ => [WordFiles, LatexFiles],
    };

    public static Document Load(string path) => FormatOf(path) switch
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
    public static Document Load(byte[] content, string name, string? directory) => FormatOf(name) switch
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
                return LatexFile.Save(document, path);
            case PowerPoint:
                PptxFile.Save(ForOffice(document), path);
                return [];
            default:
                DocxFile.Save(ForOffice(document), path);
                return [];
        }
    }

    public static ImmutableArray<string> Save(Document document, Stream stream, string name)
    {
        switch (FormatOf(name))
        {
            case Latex:
                return LatexFile.Save(document, stream);
            case PowerPoint:
                PptxFile.Save(ForOffice(document), stream);
                return [];
            default:
                DocxFile.Save(ForOffice(document), stream);
                return [];
        }
    }

    /// <summary>Office no entiende las figuras en PDF de LaTeX: lleva su copia en PNG.</summary>
    private static Document ForOffice(Document document) => Pictures.WithPixels(document);
}
