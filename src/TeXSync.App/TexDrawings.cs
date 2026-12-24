using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Formats.Latex;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>
/// Hace con el LaTeX instalado los dibujos que TeXSync no sabe dibujar (<see cref="LatexDrawings"/>). Compila solo esos trozos,
/// en una carpeta temporal, sin permitir que el documento ejecute programas ni escriba fuera de ella.
/// </summary>
internal static partial class TexDrawings
{
    /// <summary>Dónde está un programa de LaTeX (<c>pdflatex</c>, <c>xelatex</c>); <c>null</c> si no está.</summary>
    public static Func<string, string?> FindEngine { get; set; } = OnPath;

    /// <summary>
    /// Agrega los paquetes que pide el registro de una compilación y dice si agregó alguno, para compilar otra vez;
    /// <c>null</c> si el LaTeX instalado no se amplía solo.
    /// </summary>
    public static Func<string, bool>? AddPackages { get; set; }

    /// <summary>Los dibujos hechos se guardan entre sesiones.</summary>
    public static void Start()
    {
        LatexDrawings.Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TeXSync", "Dibujos");
        LatexDrawings.CleanUp();
    }

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(90);
    private static readonly Lock Working = new();

    public static bool IsAvailable => FindEngine("pdflatex") is not null || FindEngine("xelatex") is not null;

    /// <summary>
    /// Hace los dibujos que le falten al documento y devuelve cuántos intentó: si es más de cero, hay que volver a leerlo. No
    /// toca la interfaz, así que se puede llamar desde otro hilo.
    /// </summary>
    /// <param name="directory">Carpeta del documento, donde están sus datos y archivos.</param>
    public static int Draw(Document document, string? directory)
    {
        lock (Working)
        {
            var pending = LatexDrawings.Pending(document);
            if (pending.IsEmpty || !IsAvailable)
            {
                return 0;
            }

            foreach (var group in pending.GroupBy(d => d.Preamble))
            {
                Draw([.. group], directory);
            }

            return pending.Length;
        }
    }

    /// <summary>El documento con todos sus dibujos hechos, antes de convertirlo a otro formato.</summary>
    public static Document Complete(Document document)
    {
        if (LatexDrawings.Pending(document).IsEmpty)
        {
            return document;
        }

        var path = LatexFile.PathOf(document);
        return Draw(document, Path.GetDirectoryName(path)) > 0 && LatexCode.Apply(document, LatexCode.Of(document, path, DocumentFile.Painter), path, DocumentFile.Painter) is { } drawn ? drawn : document;
    }

    private static void Draw(IReadOnlyList<PendingDrawing> drawings, string? directory)
    {
        var tex = LatexDrawings.Compose(drawings);
        var (pdf, log) = Run(tex, directory);
        if (AddPackages?.Invoke(log) == true)
        {
            (pdf, log) = Run(tex, directory);
        }

        var pages = new byte[]?[drawings.Count];
        if (pdf is not null)
        {
            var sheets = Pictures.PagesOf(pdf);
            var marks = PageMark().Matches(log);
            var from = 0;
            for (var i = 0; i < Math.Min(marks.Count, sheets.Length); i++)
            {
                var number = int.Parse(marks[i].Groups[1].ValueSpan, System.Globalization.CultureInfo.InvariantCulture);
                // Un entorno que no se conoce y da errores se deja como texto; un dibujo con algún error se ve como en LaTeX.
                var failed = drawings[number].IsBlock && Error().IsMatch(log.AsSpan(from, marks[i].Index - from));
                pages[number] = failed ? null : sheets[i];
                from = marks[i].Index;
            }
        }

        for (var i = 0; i < drawings.Count; i++)
        {
            if (pages[i] is null && drawings.Count > 1)
            {
                Draw([drawings[i]], directory); // El fallo puede ser de otro: cada uno por su lado.
            }
            else
            {
                LatexDrawings.Keep(drawings[i].Key, pages[i]);
            }
        }
    }

    private static (byte[]? Pdf, string Log) Run(string tex, string? directory)
    {
        // LuaLaTeX puede ejecutar programas del documento: lo que lo pide se hace con XeLaTeX.
        var unicode = UnicodeFonts().IsMatch(tex);
        if ((FindEngine(unicode ? "xelatex" : "pdflatex") ?? FindEngine(unicode ? "pdflatex" : "xelatex")) is not { } engine)
        {
            return (null, string.Empty);
        }

        var folder = Directory.CreateTempSubdirectory("texsync-dibujo-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "dibujos.tex"), tex, new UTF8Encoding(false));
            var start = new ProcessStartInfo(engine, ["-interaction=nonstopmode", "-no-shell-escape", "dibujos.tex"])
            {
                WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            };
            start.Environment["openout_any"] = "p";
            start.Environment["shell_escape"] = "f";
            start.Environment["max_print_line"] = "1000";
            if (directory is not null)
            {
                start.Environment["TEXINPUTS"] = "." + Path.PathSeparator + directory + Path.PathSeparator + Environment.GetEnvironmentVariable("TEXINPUTS") + Path.PathSeparator;
            }

            using var process = Process.Start(start);
            if (process is null)
            {
                return (null, string.Empty);
            }

            process.StandardInput.Close();
            process.OutputDataReceived += (_, _) => { };
            process.ErrorDataReceived += (_, _) => { };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            if (!process.WaitForExit(Limit))
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }

            var (pdf, log) = (Path.Combine(folder, "dibujos.pdf"), Path.Combine(folder, "dibujos.log"));
            return (File.Exists(pdf) ? File.ReadAllBytes(pdf) : null, File.Exists(log) ? File.ReadAllText(log, Encoding.Latin1) : string.Empty);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return (null, string.Empty);
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Un antivirus puede tenerlo abierto: la carpeta temporal la limpia el sistema.
            }
        }
    }

    private static string? OnPath(string program)
    {
        var name = OperatingSystem.IsWindows() ? program + ".exe" : program;
        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(Path.IsPathFullyQualified).Select(folder => Path.Combine(folder, name)).FirstOrDefault(File.Exists);
    }

    [GeneratedRegex(@"^" + LatexDrawings.Mark + @"(\d+)", RegexOptions.Multiline)]
    private static partial Regex PageMark();

    [GeneratedRegex(@"^! ", RegexOptions.Multiline)]
    private static partial Regex Error();

    [GeneratedRegex(@"^[^%\r\n]*\\(?:usepackage|RequirePackage)\s*(?:\[[^\]]*\])?\s*\{[^}]*\b(?:fontspec|unicode-math|polyglossia|xeCJK|luacode)\b", RegexOptions.Multiline)]
    private static partial Regex UnicodeFonts();
}
