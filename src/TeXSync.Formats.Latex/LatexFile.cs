using System.Collections.Immutable;
using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

/// <summary>Imagen que acompaña al <c>.tex</c>: su ruta relativa (con barras <c>/</c>) y sus bytes.</summary>
public sealed record LatexFigure(string Path, ReadOnlyMemory<byte> Bytes);

/// <summary>
/// Resultado de exportar a LaTeX: el texto del <c>.tex</c>, las imágenes que usa y los avisos sobre lo que no tiene
/// equivalente en LaTeX (contenido conservado de Word, imágenes en formatos que LaTeX no admite...).
/// </summary>
public sealed record LatexExport(string Tex, ImmutableArray<LatexFigure> Figures, ImmutableArray<string> Warnings);

/// <summary>
/// Entrada y salida de LaTeX (<c>.tex</c>). Un documento abierto de un <c>.tex</c> se guarda copiando el original y
/// cambiando solo lo editado; uno de cualquier otro formato se exporta entero.
/// </summary>
public static class LatexFile
{
    public static Document Load(string path) => LatexReader.Import(File.ReadAllBytes(path), Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFileNameWithoutExtension(path));

    /// <summary>Interpreta un <c>.tex</c> en memoria; sin <paramref name="directory"/> no se cargan sus imágenes.</summary>
    public static Document Load(byte[] content, string? directory = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        return LatexReader.Import(content, directory);
    }

    /// <summary>Traduce el documento a LaTeX. Las imágenes se nombran dentro de <paramref name="figureFolder"/>.</summary>
    public static LatexExport Export(Document document, string figureFolder = "figuras")
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.Source is LatexSource source ? LatexSourceWriter.Write(document, source, figureFolder) : new LatexWriter(document, figureFolder).Write();
    }

    /// <summary>
    /// Guarda el documento como <paramref name="path"/> y sus imágenes en una carpeta junto a él
    /// (<c>nombre-figuras</c>). Devuelve los avisos.
    /// </summary>
    public static ImmutableArray<string> Save(Document document, string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var folder = Path.GetFileNameWithoutExtension(path) + "-figuras";
        var export = Export(document, folder);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var source = document.Source as LatexSource;
        var figures = export.Figures.AsEnumerable();
        if (source?.Directory is { } home && !string.Equals(Path.GetFullPath(home), directory, StringComparison.OrdinalIgnoreCase))
        {
            // Guardado en otra carpeta: las imágenes que cita por una ruta relativa van con él.
            figures = figures.Concat(source.Images.Where(i => !Path.IsPathRooted(i.Value) && !i.Value.Contains("..", StringComparison.Ordinal) && document.Resources.Find(i.Key) is not null)
                .Select(i => new LatexFigure(Path.HasExtension(i.Value) ? i.Value : i.Value + (document.Resources.Find(i.Key)!.ContentType == "image/png" ? ".png" : ".jpg"), document.Resources.Find(i.Key)!.Bytes)));
        }

        foreach (var figure in figures)
        {
            var target = Path.Combine(directory, figure.Path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, figure.Bytes.ToArray());
        }

        var temporary = path + ".tmp"; // Se mueve al final, para no dejar un archivo a medias.
        File.WriteAllText(temporary, export.Tex, EncodingOf(source, export.Tex));
        File.Move(temporary, path, overwrite: true);
        return export.Warnings;
    }

    /// <summary>Guarda solo el <c>.tex</c>, donde no hay una carpeta para sus imágenes. Devuelve los avisos.</summary>
    public static ImmutableArray<string> Save(Document document, Stream output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var export = Export(document);
        using var writer = new StreamWriter(output, EncodingOf(document.Source as LatexSource, export.Tex), leaveOpen: true);
        writer.Write(export.Tex);
        return export.Figures.IsEmpty ? export.Warnings : export.Warnings.Add($"{export.Figures.Length} imágenes no se guardaron: aquí solo cabe el .tex");
    }

    /// <summary>La codificación del archivo original, o UTF-8 si es nuevo o su texto ya no cabe en Latin-1.</summary>
    private static Encoding EncodingOf(LatexSource? source, string tex) =>
        source is null || (source.Encoding.CodePage == Encoding.Latin1.CodePage && tex.Any(c => c > '\u00FF')) ? new UTF8Encoding(false) : source.Encoding;
}
