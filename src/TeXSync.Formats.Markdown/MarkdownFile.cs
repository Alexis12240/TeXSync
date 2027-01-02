using System.Collections.Immutable;
using TeXSync.Model;

namespace TeXSync.Formats.Markdown;

/// <summary>Una imagen encontrada para un Markdown, con el tamaño con que se ve.</summary>
public sealed record MarkdownPicture(Resource Resource, Length Width, Length Height);

/// <summary>Imagen que acompaña a un <c>.md</c>: su ruta relativa (con barras <c>/</c>) y sus bytes.</summary>
public sealed record MarkdownFigure(string Path, ReadOnlyMemory<byte> Bytes);

/// <summary>
/// Markdown, el de GitHub: títulos, listas, tablas, código, citas, notas al pie, vínculos, imágenes y fórmulas entre
/// <c>$</c>. Lo que no entiende se queda en su texto.
/// </summary>
public static class MarkdownFile
{
    /// <param name="picture">Busca la imagen de esa ruta; sin él, o si no está, queda su texto alternativo.</param>
    public static Clipping Read(string text, Func<string, MarkdownPicture?>? picture = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new MarkdownReader(picture).Read(text);
    }

    /// <param name="figureFolder">Carpeta de las imágenes, junto al <c>.md</c>.</param>
    /// <param name="png">Convierte a PNG las imágenes que un navegador no muestra.</param>
    public static (string Text, ImmutableArray<MarkdownFigure> Figures) Write(Clipping clipping, string figureFolder, Func<Resource, byte[]?>? png = null)
    {
        ArgumentNullException.ThrowIfNull(clipping);
        return new MarkdownWriter(DisplayEquations.Apart(clipping), figureFolder, png).Write();
    }
}
