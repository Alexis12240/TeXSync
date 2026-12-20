using System.Text;
using System.Text.RegularExpressions;

namespace TeXSync.Formats.Latex;

/// <summary>
/// Archivos que un <c>.tex</c> necesita de su carpeta para compilar (clase, paquetes propios, bibliografía y figuras): van con
/// él al guardarlo en otra.
/// </summary>
internal static partial class LatexCompanions
{
    private static readonly string[] Extensions = [string.Empty, ".cls", ".sty", ".clo", ".bib", ".bst", ".bbx", ".cbx", ".pdf", ".eps", ".ps", ".png", ".jpg", ".jpeg", ".tex"];

    /// <summary>Copia los que existan junto al original, con la misma ruta relativa. No sustituye los que ya haya.</summary>
    /// <param name="original">Ruta del archivo que se abrió, si se conoce.</param>
    /// <param name="saved">Ruta donde se guardó.</param>
    public static void Copy(string tex, string home, string? original, string saved)
    {
        var target = Path.GetDirectoryName(Path.GetFullPath(saved))!;
        var folders = FigureFolders().Matches(tex).SelectMany(m => m.Groups["folder"].Captures.Select(c => c.Value)).Prepend(string.Empty).ToList();
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<string>([tex]);
        while (pending.TryDequeue(out var text))
        {
            foreach (var name in Mentions().Matches(text).SelectMany(m => m.Groups["names"].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)))
            {
                foreach (var relative in folders.SelectMany(folder => Extensions.Select(extension => folder + name + extension)))
                {
                    if (!IsInside(relative) || !File.Exists(Path.Combine(home, relative)) || !done.Add(relative))
                    {
                        continue;
                    }

                    Take(Path.Combine(home, relative), Path.Combine(target, relative));
                    if (Path.GetExtension(relative) is ".sty" or ".cls")
                    {
                        pending.Enqueue(File.ReadAllText(Path.Combine(home, relative), Encoding.Latin1)); // Solo se buscan nombres.
                    }
                }
            }
        }

        // La bibliografía ya compuesta se llama como el documento.
        if (original is not null && Path.ChangeExtension(original, ".bbl") is var bibliography && File.Exists(bibliography))
        {
            Take(bibliography, Path.ChangeExtension(saved, ".bbl"));
        }
    }

    private static bool IsInside(string path) =>
        path.IndexOfAny(Path.GetInvalidPathChars()) < 0 && path.IndexOfAny(['*', '?', '\\', '#']) < 0 && !Path.IsPathRooted(path) && !path.Contains("..", StringComparison.Ordinal);

    private static void Take(string from, string to)
    {
        if (!File.Exists(to))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(from, to);
        }
    }

    [GeneratedRegex(@"\\(?:documentclass|LoadClass(?:WithOptions)?|usepackage|RequirePackage|bibliography|bibliographystyle|addbibresource|includegraphics\*?|input|include)\s*(?:\[[^\]]*\]\s*)*\{(?<names>[^{}]+)\}")]
    private static partial Regex Mentions();

    [GeneratedRegex(@"\\graphicspath\s*\{\s*(?:\{(?<folder>[^{}]*)\}\s*)+\}")]
    private static partial Regex FigureFolders();
}
