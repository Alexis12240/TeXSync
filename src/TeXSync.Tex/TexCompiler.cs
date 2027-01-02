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
/// <param name="Settled">Es el definitivo. Si no, puede faltarle un número de página, una cita o una entrada del índice.</param>
public sealed record TexResult(byte[]? Pdf, ImmutableArray<TexIssue> Issues, ImmutableArray<string> Added, bool Settled = true);

/// <summary>
/// Compila con el LaTeX del equipo en una carpeta temporal: junto al documento no aparece ni un archivo. Los paquetes que
/// falten se agregan y se sigue. LaTeX no puede ejecutar otros programas. Mientras se escribe basta una pasada rápida
/// (ADR-0043); el definitivo sale siempre de una pasada corriente.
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

    /// <summary>Lo que ya está en la carpeta temporal.</summary>
    private readonly Dictionary<string, ReadOnlyMemory<byte>> _written = [];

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
        return program == "lualatex" || (job.Tex ?? TexEngine.Current) is not { } tex || tex.Find(program) is null ? null : await Task.Run(() => RunAsync(job, tex, program, whole: false, early: null, token), token).ConfigureAwait(false);
    }

    /// <summary>El PDF definitivo, con sus referencias y su bibliografía.</summary>
    /// <param name="early">Recibe el de la primera pasada si aún hacen falta más, en cualquier hilo.</param>
    /// <exception cref="FileNotFoundException">No hay LaTeX en el equipo, o no tiene el programa que hace falta.</exception>
    public Task<TexResult> CompileAsync(TexJob job, Action<byte[]>? early = null, CancellationToken token = default)
    {
        var (tex, program) = With(job);
        return Task.Run(() => RunAsync(job, tex, program, whole: true, early, token), token);
    }

    /// <summary>
    /// El PDF en una sola pasada, para verlo mientras se escribe. Las referencias son las de la vez anterior y no agrega paquetes:
    /// de eso se ocupa <see cref="CompileAsync"/> al parar.
    /// </summary>
    /// <exception cref="FileNotFoundException">No hay LaTeX en el equipo, o no tiene el programa que hace falta.</exception>
    public Task<TexResult> GlanceAsync(TexJob job, CancellationToken token = default)
    {
        var (tex, program) = With(job);
        return Task.Run(() => GlanceAsync(job, tex, program, token), token);
    }

    private async Task<TexResult> GlanceAsync(TexJob job, TexDistribution tex, string program, CancellationToken token)
    {
        await _turn.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Write(job);
            var before = Notes();
            try
            {
                var run = new Run(job, tex, program);
                var quick = await QuickAsync(run, token).ConfigureAwait(false);
                var pass = await PassAsync(run, quick is null ? PassKind.Whole : PassKind.Quick, token).ConfigureAwait(false);
                if (quick is not null && pass.Pdf is null && !pass.HasErrors)
                {
                    Distrust(); // No llegó a empezar.
                    pass = await PassAsync(run, PassKind.Whole, token).ConfigureAwait(false);
                }

                if (pass.HasErrors)
                {
                    Restore(before);
                }

                return new(pass.Pdf, pass.Issues, [], pass is { Kind: PassKind.Whole, HasErrors: false, Changed: false } && !Rerun().IsMatch(pass.Log) && !IsBibliographyDue(job));
            }
            catch (Exception exception) when (exception is OperationCanceledException or TimeoutException)
            {
                Restore(before);
                throw;
            }
        }
        finally
        {
            _turn.Release();
        }
    }

    private static (TexDistribution Tex, string Program) With(TexJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var program = ProgramFor(job.Code);
        var tex = job.Tex ?? TexEngine.Current ?? throw new FileNotFoundException("No hay LaTeX en este equipo.");
        return tex.Find(program) is null
            ? throw new FileNotFoundException($"{tex.Name} no tiene {program}, que es lo que pide este documento. Elige otro en Configuración, LaTeX.")
            : (tex, program);
    }

    public void Dispose()
    {
        StopOwnReady();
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

    /// <summary>Lo que no cambia de una pasada a otra.</summary>
    private sealed record Run(TexJob Job, TexDistribution Tex, string Program);

    private enum PassKind
    {
        /// <summary>Sin PDF, para saber qué dice.</summary>
        Draft,

        /// <summary>La corriente.</summary>
        Whole,

        /// <summary>Con el preámbulo ya leído y las imágenes ya preparadas.</summary>
        Quick,
    }

    /// <param name="Changed">Las notas que LaTeX se deja a sí mismo no son las que leyó: hace falta otra.</param>
    private sealed record Pass(PassKind Kind, string Log, byte[]? Pdf, ImmutableArray<TexIssue> Issues, bool Changed)
    {
        public bool HasErrors => Issues.Any(i => i.IsError);
    }

    private async Task<TexResult> RunAsync(TexJob job, TexDistribution tex, string program, bool whole, Action<byte[]>? early, CancellationToken token)
    {
        await _turn.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Write(job);
            var (run, before) = (new Run(job, tex, program), Notes());
            try
            {
                var added = ImmutableArray.CreateBuilder<string>();
                var quick = whole && await QuickAsync(run, token).ConfigureAwait(false) is not null;
                var settled = quick && await SettleAsync(run, token).ConfigureAwait(false);
                var (pass, failure) = await CompleteAsync(run, whole ? PassKind.Whole : PassKind.Draft, added, token).ConfigureAwait(false);
                Judge();
                if (whole && pass.Pdf is not null)
                {
                    var due = Rerun().IsMatch(pass.Log);
                    for (var i = 0; i < 4 && (await BibliographyAsync(job, tex, token).ConfigureAwait(false) || pass.Changed || due); i++)
                    {
                        if (pass.Pdf is { } first)
                        {
                            early?.Invoke(first);
                        }

                        (early, due) = (null, false);
                        quick = !pass.HasErrors && await QuickAsync(run, token, build: true).ConfigureAwait(false) is not null;
                        settled = quick && await SettleAsync(run, token).ConfigureAwait(false);
                        pass = await PassAsync(run, PassKind.Whole, token).ConfigureAwait(false);
                        Judge();
                    }
                }

                var issues = pass.Issues;
                if (failure is not null)
                {
                    var files = TexPackages.Missing(pass.Log).Select(f => Path.GetFileNameWithoutExtension(f)).ToHashSet(StringComparer.Ordinal);
                    issues = [.. issues.Select(i => files.Contains(i.Near) ? i with { Reason = failure } : i)];
                }

                if (pass.HasErrors)
                {
                    Restore(before); // Lo que quedó a medias estropearía la próxima vez.
                }
                else if (whole)
                {
                    await QuickAsync(run, token, build: true).ConfigureAwait(false);
                    GetReady(run);
                }

                return new(pass.Pdf, issues, added.ToImmutable());

                // Las rápidas fallaron y la corriente no, o acaban en otras notas: con este preámbulo no valen.
                void Judge()
                {
                    if (quick && !pass.HasErrors && (!settled || pass.Changed))
                    {
                        Distrust();
                    }
                }
            }
            catch (Exception exception) when (exception is OperationCanceledException or TimeoutException)
            {
                Restore(before);
                throw;
            }
        }
        finally
        {
            _turn.Release();
        }
    }

    /// <summary>Una pasada con todos los paquetes que pida: los que falten se agregan y se repite.</summary>
    /// <returns>Cómo acabó y, si alguno no se pudo agregar, por qué.</returns>
    private async Task<(Pass Pass, string? Failure)> CompleteAsync(Run run, PassKind kind, ImmutableArray<string>.Builder added, CancellationToken token)
    {
        var tex = run.Tex;
        var pass = await PassAsync(run, kind, token).ConfigureAwait(false);
        var asked = new HashSet<string>(StringComparer.Ordinal);
        while (added.Count < MostPackages && TexPackages.Missing(pass.Log).Where(asked.Add).ToList() is { Count: > 0 } missing)
        {
            IReadOnlyList<string> names;
            try
            {
                names = await TexPackages.AddAsync(tex, missing, n => Adding?.Invoke(n), token).ConfigureAwait(false);
            }
            catch (IOException exception)
            {
                // Lo demás que diga LaTeX sigue valiendo.
                Adding?.Invoke([]);
                return (pass, SystemErrors.Tell(exception, "No se pudieron agregar los paquetes que faltan"));
            }

            if (names.Count == 0)
            {
                return (pass, tex.CanManage && !TexEngine.MayChange(tex)
                    ? $"Si es tuyo, tiene que estar en la carpeta del documento. Si es de un paquete, {tex.Name} no lo tiene: en Configuración, LaTeX, puedes permitir que TeXSync se lo agregue."
                    : null);
            }

            Adding?.Invoke([]);
            added.AddRange(names);
            pass = await PassAsync(run, kind, token).ConfigureAwait(false);
        }

        return (pass, null);
    }

    private async Task<Pass> PassAsync(Run run, PassKind kind, CancellationToken token)
    {
        var (before, limit) = (Notes(), TimeSpan.FromMinutes(kind == PassKind.Draft ? 1 : 5));
        var pdf = Path.Combine(_folder, Name + ".pdf");
        TexFiles.Delete(pdf);
        if (kind == PassKind.Quick)
        {
            await RunQuickAsync(run, limit, token).ConfigureAwait(false);
        }
        else
        {
            StopOwnReady(); // Tiene abierto el registro.
            TexFonts.Prepare(run.Tex);
            string[] arguments = [.. Safe, .. (IEnumerable<string>)(run.Program == "lualatex" ? ["--nosocket"] : []), .. OptionsFor(run.Tex, run.Program), .. (IEnumerable<string>)(kind == PassKind.Whole ? [] : run.Program == "xelatex" ? ["-no-pdf"] : ["-draftmode"]), Name + ".tex"];
            await TexProcess.RunAsync(run.Tex.Find(run.Program)!, arguments, _folder, limit, Paths(run.Job, run.Tex), token).ConfigureAwait(false);
        }

        var file = Path.Combine(_folder, Name + ".log");
        var log = File.Exists(file) ? TexFiles.ReadText(file) : string.Empty;
        var pass = new Pass(kind, log, kind != PassKind.Draft && File.Exists(pdf) ? TexFiles.Read(pdf) : null, TexLog.Read(log, Name), Differ(before, Notes()));
        if (kind == PassKind.Quick)
        {
            GetReady(run); // Ya leído todo: al abrirse, el que espera vacía el registro y se lo queda.
        }

        return pass;
    }

    /// <summary>LaTeX no puede preguntar ni ejecutar otros programas.</summary>
    private static readonly string[] Safe = ["-interaction=nonstopmode", "-file-line-error", "-no-shell-escape"];

    // ---- Las notas de LaTeX ----

    /// <summary>
    /// Lo que LaTeX escribe para la pasada siguiente: referencias, índices, marcadores. Con las mismas notas y el mismo código sale
    /// el mismo PDF; es la señal de que ya no hace falta otra.
    /// </summary>
    private Dictionary<string, byte[]> Notes() => Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories)
        .Where(f => Path.GetExtension(f) is var kind && (kind == ".aux" || (Path.GetFileName(f).StartsWith(Name + ".", StringComparison.Ordinal) && kind is not (".tex" or ".pdf" or ".log" or ".fmt" or ".fls" or ".bcf" or ".blg" or ".xml"))))
        .ToDictionary(f => f, TexFiles.Read);

    /// <summary>Unas notas nuevas que no dicen nada no cuentan: un documento sin referencias sale en una pasada.</summary>
    private static bool Differ(Dictionary<string, byte[]> before, Dictionary<string, byte[]> after) =>
        after.Any(n => before.TryGetValue(n.Key, out var old) ? !old.AsSpan().SequenceEqual(n.Value) : !Nothing().IsMatch(Encoding.UTF8.GetString(n.Value)))
        || before.Keys.Any(k => !after.ContainsKey(k));

    private void Restore(Dictionary<string, byte[]> notes)
    {
        foreach (var file in Notes().Keys.Where(f => !notes.ContainsKey(f)))
        {
            TexFiles.Delete(file);
        }

        foreach (var (file, bytes) in notes)
        {
            TexFiles.Write(file, bytes);
        }
    }

    // ---- La bibliografía ----

    /// <summary>De qué citas y qué archivos salió la última.</summary>
    private string? _cited;

    /// <summary>Lo que decide cómo queda la bibliografía: qué se cita y las fechas de los archivos de donde sale; <c>null</c> si no la hay.</summary>
    private (string Program, string Key)? Cited(TexJob job)
    {
        var control = Path.Combine(_folder, Name + ".bcf");
        var (program, asked) = File.Exists(control) ? ("biber", TexFiles.ReadText(control))
            : ("bibtex", string.Join('\n', Notes().Where(n => n.Key.EndsWith(".aux", StringComparison.Ordinal)).OrderBy(n => n.Key, StringComparer.Ordinal).SelectMany(n => Asked().Matches(Encoding.UTF8.GetString(n.Value)).Select(m => m.Value))));
        if (program == "bibtex" && !asked.Contains(@"\bibdata", StringComparison.Ordinal))
        {
            return null;
        }

        var names = Sources().Matches(asked).SelectMany(m => m.Groups["name"].Value.Split(',')).SelectMany(n => new[] { n.Trim(), n.Trim() + ".bib", n.Trim() + ".bst" });
        var files = names.SelectMany(n => new[] { _folder, job.Directory }.OfType<string>().Select(f => Path.Combine(f, n))).Where(File.Exists).Select(f => $"{f} {File.GetLastWriteTimeUtc(f).Ticks}");
        return (program, string.Join('\n', files.Prepend(asked)));
    }

    private bool IsBibliographyDue(TexJob job) => Cited(job) is { } cited && (cited.Key != _cited || !File.Exists(Path.Combine(_folder, Name + ".bbl")));

    /// <summary>La bibliografía con BibTeX o Biber, si el documento la pide y no es la misma de la última vez.</summary>
    /// <returns>Si cambió: entonces hay que volver a pasar el documento.</returns>
    private async Task<bool> BibliographyAsync(TexJob job, TexDistribution tex, CancellationToken token)
    {
        if (Cited(job) is not var (program, key) || !IsBibliographyDue(job))
        {
            return false;
        }

        if (tex.Find(program) is null)
        {
            Adding?.Invoke([program]);
            try
            {
                await TexPackages.AddByNameAsync(tex, [program], token).ConfigureAwait(false);
            }
            catch (IOException)
            {
                // Sin Internet, el PDF sale igual, con las citas sin resolver.
            }
            finally
            {
                Adding?.Invoke([]);
            }
        }

        if (tex.Find(program) is not { } path)
        {
            return false;
        }

        var list = Path.Combine(_folder, Name + ".bbl");
        var before = File.Exists(list) ? TexFiles.Read(list) : null;
        var (_, output) = await TexProcess.RunAsync(path, [Name], _folder, TimeSpan.FromMinutes(2), Paths(job, tex), token).ConfigureAwait(false);
        IReadOnlyList<string> added = [];
        try
        {
            added = await TexPackages.AddAsync(tex, TexPackages.Missing(output), n => Adding?.Invoke(n), token).ConfigureAwait(false);
        }
        catch (IOException)
        {
            Adding?.Invoke([]); // Igual que arriba.
        }

        if (added.Count > 0)
        {
            Adding?.Invoke([]);
            await TexProcess.RunAsync(path, [Name], _folder, TimeSpan.FromMinutes(2), Paths(job, tex), token).ConfigureAwait(false);
        }

        _cited = key;
        var after = File.Exists(list) ? TexFiles.Read(list) : null;
        return after is not null && (before is null || !before.AsSpan().SequenceEqual(after));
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
                if (_written.TryGetValue(target, out var last) && last.Equals(bytes))
                {
                    continue; // El mismo de la vez anterior.
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                TexFiles.Write(target, bytes.Span);
                _written[target] = bytes;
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

        TexFiles.Write(Path.Combine(_folder, Name + ".tex"), job.Code);
    }

    /// <summary>Dónde busca LaTeX: su carpeta temporal, la del documento y, con el separador del final, sus paquetes.</summary>
    /// <param name="first">Una carpeta donde mirar antes que en ninguna.</param>
    private static Dictionary<string, string> Paths(TexJob job, TexDistribution tex, string? first = null)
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

        if (first is not null)
        {
            environment["TEXINPUTS"] = first + Path.PathSeparator + (environment.GetValueOrDefault("TEXINPUTS") ?? $".{Path.PathSeparator}");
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

    /// <summary>Unas notas sin nada que leer.</summary>
    [GeneratedRegex(@"\A(?:\s*(?:\\relax\b|\\providecommand[^\n]*|\\gdef\s*\\@abspage@last\{\d+\}|\\@nameuse[^\n]*))*\s*\z")]
    private static partial Regex Nothing();

    [GeneratedRegex(@"\\(?:citation|bibdata|bibstyle)\{[^}]*\}")]
    private static partial Regex Asked();

    [GeneratedRegex(@"\\bib(?:data|style)\{(?<name>[^}]*)\}|<bcf:datasource[^>]*>(?<name>[^<]*)<")]
    private static partial Regex Sources();

    [GeneratedRegex(@"\\include\s*\{(?<file>[^}]*)\}")]
    private static partial Regex Included();
}
