using System.Collections.Immutable;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

/// <summary>El código de un documento, para verlo y escribirlo al lado de sus páginas.</summary>
public static class LatexCode
{
    /// <summary>
    /// El texto que guardaría <see cref="LatexFile.Save(Document, string, LatexPainter?)"/> en <paramref name="path"/>: el
    /// mismo del archivo si no se ha cambiado nada.
    /// </summary>
    public static string Of(Document document, string? path = null, LatexPainter? painter = null) =>
        LatexFile.Export(document, FigureFolder(path), painter).Main;

    /// <summary>Lo mismo que <see cref="Of"/>, con las rutas de las imágenes que se guardarían con él y si cambia algún archivo traído con <c>\input</c>.</summary>
    public static (string Code, ImmutableArray<string> Figures, bool ChangesParts) With(Document document, string? path = null, LatexPainter? painter = null)
    {
        var export = LatexFile.Export(document, FigureFolder(path), painter);
        return (export.Main, [.. export.Figures.Select(f => f.Path)], export.ChangedParts.Any());
    }

    /// <summary>
    /// El documento que resulta de escribir <paramref name="code"/> en lugar del código de <paramref name="document"/>, del
    /// mismo archivo. Las imágenes y fuentes que aún no se han guardado siguen con él. <c>null</c> si hay cambios sin guardar
    /// en los archivos que trae con <c>\input</c>, que se volverían a leer del disco.
    /// </summary>
    public static Document? Apply(Document document, string code, string? path = null, LatexPainter? painter = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(code);
        var export = LatexFile.Export(document, FigureFolder(path), painter);
        if (export.ChangedParts.Any())
        {
            return null;
        }

        var source = document.Source as LatexSource;
        var loose = new Dictionary<string, ReadOnlyMemory<byte>>(source?.Loose ?? [], StringComparer.OrdinalIgnoreCase);
        foreach (var figure in export.Figures)
        {
            loose[figure.Path] = figure.Bytes;
        }

        var directory = path is null ? source?.Directory : Path.GetDirectoryName(Path.GetFullPath(path));
        var applied = LatexReader.Import(code, source?.Encoding ?? new System.Text.UTF8Encoding(false), directory, path is null ? null : Path.GetFileNameWithoutExtension(path), loose);
        ((LatexSource)applied.Source!).Path = path is null ? source?.Path : Path.GetFullPath(path);
        return applied;
    }

    /// <summary>
    /// Dónde empieza en el código cada bloque del cuerpo de un documento recién leído de él; -1 en los que no están escritos
    /// ahí. Vacío si no se sabe: no viene de LaTeX, o reparte su texto en varios archivos.
    /// </summary>
    public static ImmutableArray<int> BlockStarts(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.Source is LatexSource { Includes.Count: 0 } source
            ? [.. document.Blocks.Select(b => source.Find<SourceBlock>(b) is { IsGenerated: false } block ? block.Remote?.Start.Value ?? block.Start : -1)]
            : [];
    }

    /// <summary>La carpeta de las imágenes que se guardan junto a <paramref name="path"/>.</summary>
    internal static string FigureFolder(string? path) => path is null ? "figuras" : Path.GetFileNameWithoutExtension(path) + "-figuras";
}
