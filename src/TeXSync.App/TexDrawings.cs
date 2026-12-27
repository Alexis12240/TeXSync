using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Formats.Latex;
using TeXSync.Model;
using TeXSync.Rendering;
using TeXSync.Tex;

namespace TeXSync.App;

/// <summary>
/// Hace con el LaTeX del documento los dibujos que TeXSync no sabe dibujar (<see cref="LatexDrawings"/>). Compila solo esos trozos,
/// en una carpeta temporal, sin permitir que el documento ejecute programas ni escriba fuera de ella.
/// </summary>
internal static partial class TexDrawings
{
    /// <summary>Los paquetes que se están agregando para un dibujo; vacío al acabar. Llega desde otro hilo.</summary>
    public static event Action<IReadOnlyList<string>>? Adding;

    /// <summary>Los dibujos hechos se guardan entre sesiones.</summary>
    public static void Start()
    {
        LatexDrawings.Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TeXSync", "Dibujos");
        LatexDrawings.CleanUp();
    }

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(90);
    private static readonly Lock Working = new();

    public static bool IsAvailable => TexEngine.Current is not null;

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
            if (pending.IsEmpty || TexEngine.For(ProjectFile.OwnerOf(LatexFile.PathOf(document))) is not { } engine)
            {
                return 0;
            }

            foreach (var group in pending.GroupBy(d => d.Preamble))
            {
                Draw([.. group], directory, engine);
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

    private static void Draw(IReadOnlyList<PendingDrawing> drawings, string? directory, TexDistribution engine)
    {
        var tex = LatexDrawings.Compose(drawings);
        var (pdf, log) = Run(tex, directory, engine);
        var asked = new HashSet<string>(StringComparer.Ordinal);
        while (AddPackages(engine, log, asked))
        {
            (pdf, log) = Run(tex, directory, engine);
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
                Draw([drawings[i]], directory, engine); // El fallo puede ser de otro: cada uno por su lado.
            }
            else
            {
                LatexDrawings.Keep(drawings[i].Key, pages[i]);
            }
        }
    }

    /// <summary>Agrega a LaTeX los paquetes que pide el registro. Un paquete trae a otros: se repite hasta que no falte ninguno.</summary>
    private static bool AddPackages(TexDistribution engine, string log, HashSet<string> asked)
    {
        var missing = TexPackages.Missing(log).Where(asked.Add).ToList();
        if (missing.Count == 0)
        {
            return false;
        }

        try
        {
            return TexPackages.AddAsync(engine, missing, names => Adding?.Invoke(names)).GetAwaiter().GetResult().Count > 0;
        }
        catch (Exception exception) when (exception is IOException or TimeoutException)
        {
            return false; // Sin red no hay dibujo; el porqué sale en Problemas.
        }
        finally
        {
            Adding?.Invoke([]);
        }
    }

    private static (byte[]? Pdf, string Log) Run(string tex, string? directory, TexDistribution engine)
    {
        // LuaLaTeX puede ejecutar programas del documento: lo que lo pide se hace con XeLaTeX.
        var unicode = UnicodeFonts().IsMatch(tex);
        if ((engine.Find(unicode ? "xelatex" : "pdflatex") ?? engine.Find(unicode ? "pdflatex" : "xelatex")) is not { } program)
        {
            return (null, string.Empty);
        }

        var folder = Directory.CreateTempSubdirectory("texsync-dibujo-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "dibujos.tex"), tex, new UTF8Encoding(false));
            var start = new ProcessStartInfo(program, ["-interaction=nonstopmode", "-no-shell-escape", .. TexCompiler.OptionsFor(engine, "xelatex"), "dibujos.tex"])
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

    [GeneratedRegex(@"^" + LatexDrawings.Mark + @"(\d+)", RegexOptions.Multiline)]
    private static partial Regex PageMark();

    [GeneratedRegex(@"^! ", RegexOptions.Multiline)]
    private static partial Regex Error();

    [GeneratedRegex(@"^[^%\r\n]*\\(?:usepackage|RequirePackage)\s*(?:\[[^\]]*\])?\s*\{[^}]*\b(?:fontspec|unicode-math|polyglossia|xeCJK|luacode)\b", RegexOptions.Multiline)]
    private static partial Regex UnicodeFonts();
}
