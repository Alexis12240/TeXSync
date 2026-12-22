using System.Collections.Immutable;
using Avalonia.Platform.Storage;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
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

    private static readonly FilePickerFileType WordFiles = new("Documento de Word") { Patterns = ["*.docx"] };
    private static readonly FilePickerFileType LatexFiles = new("Documento de LaTeX") { Patterns = ["*.tex"] };

    public static IReadOnlyList<FilePickerFileType> OpenTypes { get; } =
        [new FilePickerFileType("Documentos (Word y LaTeX)") { Patterns = ["*.docx", "*.tex"] }, WordFiles, LatexFiles];

    /// <summary>Extensión del formato de un archivo; la de Word si aún no tiene nombre o no es de los que se conocen.</summary>
    public static string FormatOf(string name) => Path.GetExtension(name).Equals(Latex, StringComparison.OrdinalIgnoreCase) ? Latex : Word;

    /// <summary>Formatos para guardar, con el del documento primero.</summary>
    public static IReadOnlyList<FilePickerFileType> SaveTypes(string format) => format == Latex ? [LatexFiles, WordFiles] : [WordFiles, LatexFiles];

    public static Document Load(string path) => FormatOf(path) == Latex ? LatexFile.Load(path) : DocxFile.Load(path);

    public static Document Load(Stream stream, string name)
    {
        if (FormatOf(name) != Latex)
        {
            return DocxFile.Load(stream);
        }

        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return LatexFile.Load(buffer.ToArray());
    }

    /// <summary>Abre una copia guardada en otra carpeta (la de recuperación); un .tex busca sus figuras en <paramref name="directory"/>.</summary>
    public static Document Load(byte[] content, string name, string? directory)
    {
        if (FormatOf(name) != Latex)
        {
            return DocxFile.Load(new MemoryStream(content));
        }

        return LatexFile.Load(content, directory, name);
    }

    /// <summary>Guarda en el formato de la extensión. Devuelve avisos de lo que no tiene equivalente en él.</summary>
    public static ImmutableArray<string> Save(Document document, string path)
    {
        if (FormatOf(path) == Latex)
        {
            return LatexFile.Save(document, path, Painter);
        }

        DocxFile.Save(ForWord(document), path);
        return [];
    }

    public static ImmutableArray<string> Save(Document document, Stream stream, string name)
    {
        if (FormatOf(name) == Latex)
        {
            return LatexFile.Save(document, stream, Painter);
        }

        DocxFile.Save(ForWord(document), stream);
        return [];
    }

    /// <summary>LaTeX no admite gráficos ni imágenes SVG, EMF, GIF...: las lleva dibujadas.</summary>
    private static readonly LatexPainter Painter = new(Pictures.ToPng, Pictures.Draw);

    /// <summary>Word no entiende las figuras en PDF de LaTeX: lleva su copia en PNG.</summary>
    private static Document ForWord(Document document) => Pictures.WithPixels(document);
}
