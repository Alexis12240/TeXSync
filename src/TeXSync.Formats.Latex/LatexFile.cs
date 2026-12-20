using System.Collections.Immutable;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

/// <summary>Imagen que acompaña al <c>.tex</c>: su ruta relativa (con barras <c>/</c>) y sus bytes.</summary>
public sealed record LatexFigure(string Path, ReadOnlyMemory<byte> Bytes);

/// <summary>
/// Resultado de exportar a LaTeX: el texto del <c>.tex</c>, las imágenes que usa y los avisos sobre lo que no tiene
/// equivalente en LaTeX (contenido conservado de Word, imágenes en formatos que LaTeX no admite...).
/// </summary>
public sealed record LatexExport(string Tex, ImmutableArray<LatexFigure> Figures, ImmutableArray<string> Warnings);

/// <summary>Salida a LaTeX (<c>.tex</c>) de cualquier documento del modelo, venga del formato que venga.</summary>
public static class LatexFile
{
    /// <summary>Traduce el documento a LaTeX. Las imágenes se nombran dentro de <paramref name="figureFolder"/>.</summary>
    public static LatexExport Export(Document document, string figureFolder = "figuras")
    {
        ArgumentNullException.ThrowIfNull(document);
        return new LatexWriter(document, figureFolder).Write();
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
        foreach (var figure in export.Figures)
        {
            var target = Path.Combine(directory, figure.Path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, figure.Bytes.ToArray());
        }

        File.WriteAllText(path, export.Tex, new System.Text.UTF8Encoding(false));
        return export.Warnings;
    }
}
