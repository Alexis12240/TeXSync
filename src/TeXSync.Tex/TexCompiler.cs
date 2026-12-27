using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Distribution;

namespace TeXSync.Tex;

/// <summary>Un documento para compilar.</summary>
/// <param name="Code">El código principal, tal como está en pantalla.</param>
/// <param name="Files">Lo que va con él y aún puede no estar en el disco: imágenes, bibliografía, partes. Con su ruta relativa.</param>
/// <param name="Directory">La carpeta del documento, donde se busca lo demás; <c>null</c> si no tiene.</param>
/// <param name="Tex">Con cuál LaTeX; <c>null</c>, con el general.</param>
public sealed record TexJob(string Code, IReadOnlyList<(string Path, ReadOnlyMemory<byte> Bytes)> Files, string? Directory, TexDistribution? Tex = null);

/// <param name="Pdf">El PDF; <c>null</c> si no salió, o si solo se quería comprobar.</param>
/// <param name="Added">Los paquetes que se agregaron por el camino.</param>
public sealed record TexResult(byte[]? Pdf, ImmutableArray<TexIssue> Issues, ImmutableArray<string> Added);

/// <summary>
/// Compila con el LaTeX del equipo en una carpeta temporal: junto al documento no aparece ni un archivo. Los paquetes que
/// falten se agregan y se sigue. LaTeX no puede ejecutar otros programas.
/// </summary>
public sealed partial class TexCompiler : IDisposable
{
    private const string Name = "documento";

    /// <summary>LaTeX se detiene en el primer paquete que falta: uno por vuelta, y cada uno puede pedir otros.</summary>
    private const int MostPackages = 25;

    /// <summary>
    /// MiKTeX no lee del entorno el largo de las líneas del registro. Y no agrega paquetes por su cuenta al compilar: los agrega
    /// TeXSync, si tiene permiso, para poder decir cuáles.
    /// </summary>
    public static IReadOnlyList<string> OptionsFor(TexDistribution tex, string program)
    {
        ArgumentNullException.ThrowIfNull(tex);
        return tex.Kind != TexKind.MiKTeX ? []
            : program == "lualatex" ? ["--disable-installer"] // La otra no la conoce, y se niega a compilar.
            : ["-disable-installer", "-max-print-line=10000"];
    }

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "TeXSync-latex", Guid.NewGuid().ToString("N"));
    private readonly SemaphoreSlim _turn = new(1);

    private TexCompiler()
    {
    }

    /// <summary>Se están agregando estos paquetes; vacío cuando ya están. Llega en cualquier hilo.</summary>
    public event Action<IReadOnlyList<string>>? Adding;

    /// <summary>Uno por documento: recuerda sus referencias de una vez a la siguiente.</summary>
    public static TexCompiler Create() => new();

    /// <summary>Con qué se compila: lo que diga su primera línea (<c>% !TeX program = xelatex</c>) o lo que pidan sus paquetes.</summary>
    public static string ProgramFor(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return Magic().Match(code) is { Success: true } magic ? magic.Groups["program"].Value.ToLowerInvariant()
            : NeedsLua().IsMatch(code) ? "lualatex"
            : NeedsUnicode().IsMatch(code) ? "xelatex"
            : "pdflatex";
    }

    /// <summary>
    /// Pasa el documento una vez, sin PDF, para saber si compila. <c>null</c> si no hay con qué, o si es de LuaLaTeX, que puede
    /// leer y escribir archivos: ese solo se compila cuando alguien lo pide.
    /// </summary>
    public async Task<TexResult?> CheckAsync(TexJob job, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        var program = ProgramFor(job.Code);
        return program == "lualatex" || (job.Tex ?? TexEngine.Current) is not { } tex || tex.Find(program) is null ? null : await RunAsync(job, tex, program, whole: false, token).ConfigureAwait(false);
    }

    /// <summary>El PDF, con sus referencias y su bibliografía.</summary>
    /// <exception cref="FileNotFoundException">No hay LaTeX en el equipo, o no tiene el programa que hace falta.</exception>
    public async Task<TexResult> CompileAsync(TexJob job, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        var program = ProgramFor(job.Code);
        var tex = job.Tex ?? TexEngine.Current ?? throw new FileNotFoundException("No hay LaTeX en este equipo.");
        return tex.Find(program) is null
            ? throw new FileNotFoundException($"{tex.Name} no tiene {program}, que es lo que pide este documento. Elige otro en Configuración, LaTeX.")
            : await RunAsync(job, tex, program, whole: true, token).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _turn.Dispose();
        try
        {
            if (Directory.Exists(_folder))
            {
                Directory.Delete(_folder, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Es la carpeta temporal: Windows la limpia.
        }
    }

    private async Task<TexResult> RunAsync(TexJob job, TexDistribution tex, string program, bool whole, CancellationToken token)
    {
        await _turn.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Write(job);
            var added = ImmutableArray.CreateBuilder<string>();
            var log = await PassAsync().ConfigureAwait(false);
            var asked = new HashSet<string>(StringComparer.Ordinal);
            string? failure = null;
            while (added.Count < MostPackages && TexPackages.Missing(log).Where(asked.Add).ToList() is { Count: > 0 } missing)
            {
                IReadOnlyList<string> names;
                try
                {
                    names = await TexPackages.AddAsync(tex, missing, n => Adding?.Invoke(n), token).ConfigureAwait(false);
                }
                catch (IOException exception)
                {
                    // Lo demás que diga LaTeX sigue valiendo.
                    failure = SystemErrors.Tell(exception, "No se pudieron agregar los paquetes que faltan");
                    Adding?.Invoke([]);
                    break;
                }

                if (names.Count == 0)
                {
                    failure = tex.CanManage && !TexEngine.MayChange(tex)
                        ? $"Si es tuyo, tiene que estar en la carpeta del documento. Si es de un paquete, {tex.Name} no lo tiene: en Configuración, LaTeX, puedes permitir que TeXSync se lo agregue."
                        : null;
                    break;
                }

                Adding?.Invoke([]);
                added.AddRange(names);
                log = await PassAsync().ConfigureAwait(false);
            }

            var pdf = Path.Combine(_folder, Name + ".pdf");
            if (whole && File.Exists(pdf))
            {
                var again = await BibliographyAsync(job, tex, token).ConfigureAwait(false) ? 2 : 0;
                for (var i = 0; i < 4 && (again-- > 0 || Rerun().IsMatch(log)); i++)
                {
                    log = await PassAsync().ConfigureAwait(false);
                }
            }

            var issues = TexLog.Read(log, Name);
            if (failure is not null)
            {
                var files = TexPackages.Missing(log).Select(f => Path.GetFileNameWithoutExtension(f)).ToHashSet(StringComparer.Ordinal);
                issues = [.. issues.Select(i => files.Contains(i.Near) ? i with { Reason = failure } : i)];
            }

            if (issues.Any(i => i.IsError))
            {
                // Lo que quedó a medias estropearía la próxima vez.
                File.Delete(Path.Combine(_folder, Name + ".aux"));
            }

            return new(whole && File.Exists(pdf) ? await File.ReadAllBytesAsync(pdf, token).ConfigureAwait(false) : null, issues, added.ToImmutable());
        }
        finally
        {
            _turn.Release();
        }

        async Task<string> PassAsync()
        {
            TexFonts.Prepare(tex);
            File.Delete(Path.Combine(_folder, Name + ".pdf"));
            string[] arguments = ["-interaction=nonstopmode", "-file-line-error", "-no-shell-escape", .. (IEnumerable<string>)(program == "lualatex" ? ["--nosocket"] : []), .. OptionsFor(tex, program), .. (IEnumerable<string>)(whole ? [] : program == "xelatex" ? ["-no-pdf"] : ["-draftmode"]), Name + ".tex"];
            await TexProcess.RunAsync(tex.Find(program)!, arguments, _folder, TimeSpan.FromMinutes(whole ? 5 : 1), Paths(job, tex), token).ConfigureAwait(false);
            var log = Path.Combine(_folder, Name + ".log");
            return File.Exists(log) ? await File.ReadAllTextAsync(log, Encoding.UTF8, token).ConfigureAwait(false) : string.Empty;
        }
    }

    /// <summary>La bibliografía con BibTeX o Biber, si el documento la pide.</summary>
    private async Task<bool> BibliographyAsync(TexJob job, TexDistribution tex, CancellationToken token)
    {
        var aux = Path.Combine(_folder, Name + ".aux");
        var program = File.Exists(Path.Combine(_folder, Name + ".bcf")) ? "biber"
            : File.Exists(aux) && (await File.ReadAllTextAsync(aux, token).ConfigureAwait(false)).Contains(@"\bibdata", StringComparison.Ordinal) ? "bibtex"
            : null;
        if (program is null)
        {
            return false;
        }

        if (tex.Find(program) is null)
        {
            Adding?.Invoke([program]);
            await TexPackages.AddByNameAsync(tex, [program], token).ConfigureAwait(false);
            Adding?.Invoke([]);
        }

        if (tex.Find(program) is not { } path)
        {
            return false;
        }

        var (_, output) = await TexProcess.RunAsync(path, [Name], _folder, TimeSpan.FromMinutes(2), Paths(job, tex), token).ConfigureAwait(false);
        if (await TexPackages.AddAsync(tex, TexPackages.Missing(output), n => Adding?.Invoke(n), token).ConfigureAwait(false) is { Count: > 0 })
        {
            Adding?.Invoke([]);
            await TexProcess.RunAsync(path, [Name], _folder, TimeSpan.FromMinutes(2), Paths(job, tex), token).ConfigureAwait(false);
        }

        return true;
    }

    private void Write(TexJob job)
    {
        Directory.CreateDirectory(_folder);
        var root = _folder + Path.DirectorySeparatorChar;
        foreach (var (path, bytes) in job.Files)
        {
            var target = Path.GetFullPath(Path.Combine(_folder, path));
            if (target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, bytes.Span);
            }
        }

        // \include escribe un archivo por parte, en la misma carpeta que ella.
        foreach (Match include in Included().Matches(job.Code))
        {
            var target = Path.GetFullPath(Path.Combine(_folder, include.Groups["file"].Value.Trim()));
            if (target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            }
        }

        File.WriteAllText(Path.Combine(_folder, Name + ".tex"), job.Code, new UTF8Encoding(false));
    }

    /// <summary>Dónde busca LaTeX: su carpeta temporal, la del documento y, con el separador del final, sus paquetes.</summary>
    private static Dictionary<string, string> Paths(TexJob job, TexDistribution tex)
    {
        var environment = new Dictionary<string, string> { ["max_print_line"] = "10000" }; // Que no parta las líneas del registro.
        if (job.Directory is { } directory)
        {
            var places = $".{Path.PathSeparator}{directory.Replace('\\', '/')}{Path.PathSeparator}";
            foreach (var name in new[] { "TEXINPUTS", "BIBINPUTS", "BSTINPUTS" })
            {
                environment[name] = places;
            }
        }

        if (TexFonts.ForLua(tex) is { } fonts)
        {
            environment["OSFONTDIR"] = fonts;
        }

        return environment;
    }

    [GeneratedRegex(@"\A(?:%[^\n]*\n){0,4}%\s*!\s*TeX\s+(?:TS-)?program\s*=\s*(?<program>pdflatex|xelatex|lualatex)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Magic();

    [GeneratedRegex(@"^[^%\n]*(?:\\directlua|\\usepackage(?:\[[^\]]*\])?\{[^}]*\b(?:luacode|luatexja|emoji)\b)", RegexOptions.Multiline)]
    private static partial Regex NeedsLua();

    [GeneratedRegex(@"^[^%\n]*\\(?:usepackage|RequirePackage)(?:\[[^\]]*\])?\{[^}]*\b(?:fontspec|unicode-math|polyglossia|xltxtra|mathspec|xeCJK)\b", RegexOptions.Multiline)]
    private static partial Regex NeedsUnicode();

    [GeneratedRegex(@"Rerun to get|Rerun LaTeX|Label\(s\) may have changed|No file \S+\.(?:toc|lof|lot|out)|Please rerun")]
    private static partial Regex Rerun();

    [GeneratedRegex(@"\\include\s*\{(?<file>[^}]*)\}")]
    private static partial Regex Included();
}
