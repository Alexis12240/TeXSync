using System.Collections.Immutable;
using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

/// <summary>Imagen que acompaña al <c>.tex</c>: su ruta relativa (con barras <c>/</c>) y sus bytes.</summary>
public sealed record LatexFigure(string Path, ReadOnlyMemory<byte> Bytes);

/// <summary>
/// Quien dibuja lo que LaTeX no admite, que este módulo no sabe dibujar: una imagen en otro formato (SVG, EMF, WMF, GIF,
/// TIFF...) o un gráfico con su ancho y su alto, como PNG; <c>null</c> si no se puede.
/// </summary>
public sealed record LatexPainter(Func<Resource, byte[]?> ToPng, Func<Chart, Length, Length, byte[]?> Draw);

/// <summary>
/// Resultado de exportar a LaTeX: el texto del <c>.tex</c>, las imágenes que usa y los avisos sobre lo que no tiene
/// equivalente en LaTeX (contenido conservado de Word, imágenes en formatos que LaTeX no admite...).
/// </summary>
public sealed record LatexExport(string Tex, ImmutableArray<LatexFigure> Figures, ImmutableArray<string> Warnings)
{
    /// <summary>El archivo principal, si el documento se guarda repartido en los mismos archivos de los que vino.</summary>
    public string Main { get; init; } = Tex;

    /// <summary>Los demás archivos del documento y su texto.</summary>
    internal List<(LatexInclude Include, string Text)> Parts { get; init; } = [];

    /// <summary>Rutas de los archivos traídos con <c>\input</c> que cambian.</summary>
    public IEnumerable<string> ChangedParts => Parts.Where(p => p.Text != p.Include.Saved).Select(p => p.Include.Path);
}

/// <summary>
/// Entrada y salida de LaTeX (<c>.tex</c>). Un documento abierto de un <c>.tex</c> se guarda copiando el original y
/// cambiando solo lo editado; uno de cualquier otro formato se exporta entero.
/// </summary>
public static class LatexFile
{
    public static Document Load(string path)
    {
        var document = Load(File.ReadAllBytes(path), Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFileNameWithoutExtension(path));
        ((LatexSource)document.Source!).Path = Path.GetFullPath(path);
        return document;
    }

    /// <summary>Interpreta un <c>.tex</c> en memoria; sin <paramref name="directory"/> no se cargan sus imágenes ni otros archivos.</summary>
    /// <param name="name">Nombre del archivo sin extensión: el de su bibliografía ya compuesta (<c>.bbl</c>).</param>
    public static Document Load(byte[] content, string? directory = null, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        return LatexReader.Import(content, directory, name);
    }

    /// <summary>Un documento nuevo a partir de una plantilla: cada marca, como <c>[Título]</c>, sale como su texto.</summary>
    /// <param name="files">Sus imágenes, por su nombre, si no están en <paramref name="directory"/>: se escriben junto al documento al guardarlo.</param>
    public static Document LoadTemplate(byte[] content, string? directory, IReadOnlyDictionary<string, string> marks, Dictionary<string, ReadOnlyMemory<byte>>? files = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(marks);
        var (text, encoding) = LatexReader.Decode(content);
        text = marks.Aggregate(text, (tex, mark) => tex.Replace(mark.Key, LatexWriter.Escape(mark.Value), StringComparison.Ordinal));
        return LatexReader.Import(text, EncodingOf(encoding, text), directory, name: null, files ?? []);
    }

    /// <summary>¿El documento se leyó de un código de LaTeX?</summary>
    public static bool IsSourceOf(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.Source is LatexSource;
    }

    /// <summary>De qué archivo se leyó un documento de LaTeX; <c>null</c> si no se abrió desde el disco.</summary>
    public static string? PathOf(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return (document.Source as LatexSource)?.Path;
    }

    /// <summary>Los archivos de la carpeta de <paramref name="path"/> que usa el documento, además de él: los que trae con <c>\input</c>, su bibliografía y sus imágenes.</summary>
    public static IReadOnlyList<string> FilesOf(Document document, string path)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Source is not LatexSource source || Path.GetDirectoryName(Path.GetFullPath(path)) is not { } home)
        {
            return [];
        }

        var relative = source.Images.Values.SelectMany(i => Path.HasExtension(i) ? [i] : LatexFigures.Extensions.Select(e => i + e)).Append(source.BibPath).OfType<string>();
        return [.. source.Includes.Select(i => i.Path).Concat(relative.Select(r => Path.GetFullPath(Path.Combine(home, r))))
            .Where(f => f.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && File.Exists(f))];
    }

    /// <summary>Traduce el documento a LaTeX. Las imágenes se nombran dentro de <paramref name="figureFolder"/>.</summary>
    public static LatexExport Export(Document document, string figureFolder = "figuras", LatexPainter? painter = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Source is not LatexSource source)
        {
            return new LatexWriter(document, figureFolder, painter).Write();
        }

        var export = WithSources(document, source, LatexSourceWriter.Write(document, source, figureFolder, painter));
        export = export with { Figures = export.Figures.AddRange(source.Loose.Where(l => !export.Figures.Any(f => f.Path == l.Key) && export.Tex.Contains(Path.ChangeExtension(l.Key, null), StringComparison.Ordinal)).Select(l => new LatexFigure(l.Key, l.Value))) };
        if (source.Includes.Count == 0)
        {
            return export;
        }

        var (main, parts) = LatexIncludes.Split(export.Tex, source.Includes);
        return new LatexExport(LatexIncludes.Join(export.Tex), export.Figures, export.Warnings) { Main = main, Parts = parts };
    }

    /// <summary>
    /// Lo que cambió de las fuentes de un <c>.tex</c> abierto: el <c>.bib</c> con las obras de ahora, como un archivo más
    /// que se guarda junto a él, y el estilo en <c>\bibliographystyle</c>.
    /// </summary>
    private static LatexExport WithSources(Document document, LatexSource source, LatexExport export)
    {
        var original = source.Original;
        var figures = export.Figures;
        var warnings = export.Warnings;
        var tex = export.Tex;
        if (original is not null && !document.Works.SequenceEqual(original.Works))
        {
            if (source.BibFiles > 1)
            {
                warnings = warnings.Add("las fuentes vienen de varios .bib: sus cambios no se guardan");
            }
            else
            {
                var path = source.BibPath ?? LatexWriter.SourcesFile + ".bib";
                var bib = source.BibText is { } text ? BibFile.Update(text, document.Works) : BibFile.Write(document.Works);
                figures = figures.Add(new LatexFigure(path.Replace('\\', '/'), (source.Encoding.CodePage == Encoding.Latin1.CodePage && bib.Any(c => c > '\u00FF') ? Encoding.UTF8 : source.Encoding).GetBytes(bib)));
                if (!source.HasBibliographyFiles && !tex.Contains("\\bibliography{", StringComparison.Ordinal))
                {
                    warnings = warnings.Add("las fuentes se guardaron en " + path + ": pon \\bibliography{" + LatexWriter.SourcesFile + "} donde va la bibliografía");
                }
            }
        }

        if (original is not null && document.CitationStyle != original.CitationStyle)
        {
            var at = tex.IndexOf("\\bibliographystyle{", StringComparison.Ordinal);
            var close = at < 0 ? -1 : tex.IndexOf('}', at);
            if (close > at && at >= 0)
            {
                var start = at + "\\bibliographystyle{".Length;
                tex = string.Concat(tex.AsSpan(0, start), BibFile.BstOf(document.CitationStyle), tex.AsSpan(close));
            }
            else if (source.HasBibliographyFiles)
            {
                warnings = warnings.Add("el estilo de las citas va en \\bibliographystyle, que el documento no tiene");
            }
        }

        return ReferenceEquals(tex, export.Tex) && figures == export.Figures && warnings == export.Warnings
            ? export
            : export with { Tex = tex, Main = ReferenceEquals(tex, export.Tex) ? export.Main : tex, Figures = figures, Warnings = warnings };
    }

    /// <summary>
    /// Guarda el documento como <paramref name="path"/> y sus imágenes en una carpeta junto a él
    /// (<c>nombre-figuras</c>). Devuelve los avisos.
    /// </summary>
    public static ImmutableArray<string> Save(Document document, string path, LatexPainter? painter = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        var export = Export(document, LatexCode.FigureFolder(path), painter);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var source = document.Source as LatexSource;
        var figures = export.Figures.AsEnumerable();
        if (source?.Directory is { } home && !string.Equals(Path.GetFullPath(home), directory, StringComparison.OrdinalIgnoreCase))
        {
            // Guardado en otra carpeta: las imágenes que cita por una ruta relativa van con él.
            figures = figures.Concat(source.Images.Where(i => !Path.IsPathRooted(i.Value) && !i.Value.Contains("..", StringComparison.Ordinal) && document.Resources.Find(i.Key) is not null)
                .Select(i => new LatexFigure(Path.HasExtension(i.Value) ? i.Value : i.Value + LatexFigures.Extension(document.Resources.Find(i.Key)!.ContentType), document.Resources.Find(i.Key)!.Bytes)));
        }

        foreach (var figure in figures)
        {
            var target = Path.Combine(directory, figure.Path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, figure.Bytes.ToArray());
        }

        // Con otro nombre o en otra carpeta se guarda todo en un archivo: los que trae el original siguen siendo suyos.
        var same = source?.Path is { } own && string.Equals(own, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
        var encoding = EncodingOf(source, export.Tex);
        if (same)
        {
            static bool IsLatin(Encoding encoding) => encoding.CodePage == Encoding.Latin1.CodePage;

            // Los archivos en Latin-1 comparten la codificación que dice el principal: cambian todos o ninguno.
            var widened = IsLatin(source!.Encoding) && export.Parts.Where(p => IsLatin(p.Include.Encoding)).Select(p => p.Text).Append(export.Main).Any(t => t.Any(c => c > '\u00FF'));
            encoding = widened ? new UTF8Encoding(false) : source.Encoding;
            foreach (var (include, text) in export.Parts.Where(p => p.Text != p.Include.Saved || (widened && IsLatin(p.Include.Encoding))))
            {
                Replace(include.Path, text, widened && IsLatin(include.Encoding) ? encoding : EncodingOf(include.Encoding, text));
                include.Saved = text;
            }
        }

        Replace(path, same ? export.Main : export.Tex, encoding);
        if (source?.Directory is { } from && !string.Equals(Path.GetFullPath(from), directory, StringComparison.OrdinalIgnoreCase))
        {
            LatexCompanions.Copy(export.Tex, from, source.Path, path);
        }

        return export.Warnings;
    }

    /// <summary>Escribe un archivo aparte y lo mueve al final, para no dejarlo a medias.</summary>
    private static void Replace(string path, string text, Encoding encoding)
    {
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, text, encoding);
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Guarda solo el <c>.tex</c>, donde no hay una carpeta para sus imágenes. Devuelve los avisos.</summary>
    public static ImmutableArray<string> Save(Document document, Stream output, LatexPainter? painter = null)
    {
        ArgumentNullException.ThrowIfNull(output);
        var export = Export(document, painter: painter);
        using var writer = new StreamWriter(output, EncodingOf(document.Source as LatexSource, export.Tex), leaveOpen: true);
        writer.Write(export.Tex);
        return export.Figures.IsEmpty ? export.Warnings : export.Warnings.Add($"{export.Figures.Length} imágenes no se guardaron: aquí solo cabe el .tex");
    }

    /// <summary>La codificación del archivo original, o UTF-8 si es nuevo o su texto ya no cabe en Latin-1.</summary>
    private static Encoding EncodingOf(LatexSource? source, string tex) => EncodingOf(source?.Encoding, tex);

    private static Encoding EncodingOf(Encoding? encoding, string tex) =>
        encoding is null || (encoding.CodePage == Encoding.Latin1.CodePage && tex.Any(c => c > '\u00FF')) ? new UTF8Encoding(false) : encoding;
}
