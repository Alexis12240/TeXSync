using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

/// <summary>Un dibujo que falta por hacer.</summary>
/// <param name="Key">Huella de todo lo que cambia su aspecto.</param>
/// <param name="Preamble">Desde <c>\documentclass</c> hasta antes de <c>\begin{document}</c>, y las definiciones del cuerpo.</param>
/// <param name="Body">Lo que hay que componer.</param>
/// <param name="LineWidth">Ancho del texto donde está, en puntos.</param>
/// <param name="IsBlock">Ocupa el ancho del texto, como un algoritmo; si no, es una caja de su tamaño.</param>
public sealed record PendingDrawing(string Key, string Preamble, string Body, double LineWidth, bool IsBlock);

/// <summary>
/// Los dibujos que solo LaTeX sabe hacer (TikZ, pgfplots, circuitos, algoritmos...), ya compuestos en un PDF cada uno. Este
/// módulo no ejecuta TeX: dice qué falta (<see cref="Pending"/>) y cómo pedirlo (<see cref="Compose"/>), y quien lo ejecuta
/// deja aquí el resultado (<see cref="Keep"/>). Al volver a leer el documento, el dibujo es una imagen más. ADR-0038.
/// </summary>
public static partial class LatexDrawings
{
    private static readonly ConcurrentDictionary<string, byte[]?> Known = new(StringComparer.Ordinal);

    /// <summary>Carpeta donde se guardan entre una sesión y otra; <c>null</c> = solo en memoria.</summary>
    public static string? Folder { get; set; }

    /// <summary>Los dibujos de un documento de LaTeX que aún no están hechos.</summary>
    public static ImmutableArray<PendingDrawing> Pending(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.Source is LatexSource source ? [.. source.PendingDrawings.DistinctBy(d => d.Key).Where(d => !Known.ContainsKey(d.Key))] : [];
    }

    /// <summary>¿Se leyó el documento antes de que se hiciera alguno de sus dibujos? Entonces, al volver a leerlo, se verá.</summary>
    public static bool IsStale(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.Source is LatexSource source && source.PendingDrawings.Exists(d => Known.ContainsKey(d.Key));
    }

    /// <summary>Borra de la carpeta los que llevan más de noventa días sin usarse.</summary>
    public static void CleanUp()
    {
        try
        {
            if (Folder is null || !Directory.Exists(Folder))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(Folder, "*.pdf").Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-90)))
            {
                File.Delete(file);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Se intenta otra vez la próxima.
        }
    }

    /// <summary>Guarda un dibujo hecho; <c>null</c> si LaTeX no pudo con él, para no intentarlo otra vez.</summary>
    public static void Keep(string key, byte[]? pdf)
    {
        Known[key] = pdf;
        if (pdf is null || Folder is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllBytes(Path.Combine(Folder, key + ".pdf"), pdf);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Sin sitio en el disco se queda en memoria.
        }
    }

    internal static byte[]? Find(string key)
    {
        if (Known.TryGetValue(key, out var known))
        {
            return known;
        }

        try
        {
            if (Folder is not null && Path.Combine(Folder, key + ".pdf") is var file && File.Exists(file))
            {
                var pdf = File.ReadAllBytes(file);
                File.SetLastWriteTimeUtc(file, DateTime.UtcNow); // Los que llevan meses sin usarse se borran.
                Known[key] = pdf;
                return pdf;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    /// <summary>Olvida los que no salieron: con LaTeX recién instalado, o con más paquetes, pueden salir.</summary>
    public static void ForgetFailures()
    {
        foreach (var (key, _) in Known.Where(k => k.Value is null))
        {
            Known.TryRemove(key, out _);
        }
    }

    internal static bool HasFailed(string key) => Known.TryGetValue(key, out var pdf) && pdf is null;

    internal static string KeyOf(IEnumerable<string> parts)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var part in parts)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(part));
            hash.AppendData([0]);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset().AsSpan(0, 16));
    }

    /// <summary>La marca del registro que cierra cada página; la sigue el número del dibujo.</summary>
    public const string Mark = "TeXSync-dibujo:";

    /// <summary>
    /// Un documento con cada dibujo en una página de su tamaño exacto. Todos comparten preámbulo. Van en cajas y no como
    /// argumentos de una orden, para que valgan dentro el <c>&amp;</c> de una matriz y los finales de línea.
    /// </summary>
    public static string Compose(IReadOnlyList<PendingDrawing> drawings)
    {
        ArgumentNullException.ThrowIfNull(drawings);
        var tex = new StringBuilder(drawings[0].Preamble).Append('\n').Append(Setup.ReplaceLineEndings("\n")).Append("\n\\begin{document}\n");
        foreach (var (drawing, i) in drawings.Select((d, i) => (d, i)))
        {
            var width = drawing.LineWidth.ToString("0.##", CultureInfo.InvariantCulture);
            tex.Append("\\begingroup\\hsize=").Append(width).Append("bp\\relax\\textwidth\\hsize\\columnwidth\\hsize\\linewidth\\hsize\n")
                .Append(drawing.IsBlock ? "\\setbox0=\\hbox\\bgroup\\begin{minipage}{\\linewidth}\\TeXSyncFloats\n" : "\\setbox0=\\hbox\\bgroup\\ignorespaces\n")
                .Append(drawing.Body).Append(drawing.IsBlock ? "\n\\end{minipage}\\egroup" : "\n\\unskip\\egroup").Append("\\TeXSyncPage{").Append(i).Append("}\\endgroup\n");
        }

        return tex.Append("\\end{document}\n").ToString();
    }

    private const string Setup = """
        \makeatletter
        \def\TeXSyncFamily{cmr}\ifx\rmdefault\TeXSyncFamily\IfFileExists{lmodern.sty}{\usepackage{lmodern}}{}\fi
        \providecommand\RawShipout{\shipout}
        \def\TeXSyncFloats{\def\@xfloat##1[##2]{\def\@captype{##1}\par}\def\end@float{\par}\let\@dblfloat\@float\let\end@dblfloat\end@float}
        \def\TeXSyncPage#1{\dimen@\ht0 \advance\dimen@\dp0
          \ifdim\wd0<1pt \wd0=1pt \fi \ifdim\dimen@<1pt \dimen@1pt \fi
          \ifdefined\directlua \pagewidth\wd0 \pageheight\dimen@ \else \pdfpagewidth\wd0 \pdfpageheight\dimen@ \fi
          \paperwidth\wd0 \paperheight\dimen@ \hoffset-1in \voffset-1in
          \immediate\write-1{}\typeout{^^JTeXSync-dibujo:#1}\RawShipout\box0 }
        \makeatother
        """;

    /// <summary>¿Hay un dibujo en este trozo?</summary>
    internal static bool IsIn(string latex) => latex.Contains('\\', StringComparison.Ordinal) && DrawingStart().Matches(latex).Any(m =>
        m.Groups["environment"].Success ? LatexCommands.DrawingEnvironments.Contains(m.Groups["environment"].Value) : LatexCommands.DrawingCommands.Contains(m.Groups["command"].Value));

    [GeneratedRegex(@"\\begin\{(?<environment>[a-zA-Z0-9]+)\}|\\(?<command>[a-zA-Z]+)")]
    private static partial Regex DrawingStart();
}
