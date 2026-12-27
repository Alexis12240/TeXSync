using System.Text.RegularExpressions;

namespace TeXSync.Tex;

/// <summary>
/// Los paquetes que le faltan a LaTeX: se sabe cuáles por lo que dice al compilar, y los baja su gestor (<see cref="TexManager"/>).
/// A un LaTeX que no es de TeXSync no se le agrega nada sin permiso (<see cref="TexEngine.MayChange"/>).
/// </summary>
public static partial class TexPackages
{
    private static readonly SemaphoreSlim Adding = new(1);

    /// <summary>Los archivos que LaTeX no encontró, según su registro. Los que son del documento, como sus imágenes, no cuentan.</summary>
    public static IReadOnlyList<string> Missing(string log)
    {
        ArgumentNullException.ThrowIfNull(log);

        // El registro parte las líneas a los 79 caracteres.
        var whole = WrappedLine().Replace(log.ReplaceLineEndings("\n"), "$1");
        var files = NotFound().Matches(whole).Select(m => m.Groups["file"].Value)
            .Concat(NoFont().Matches(whole).Select(m => m.Groups["font"].Value + ".tfm"))
            .Concat(NoLanguage().Matches(whole).Select(m => m.Groups["language"].Value.ToLowerInvariant() + ".ldf"));
        return [.. files.Where(f => PackageFile().IsMatch(f)).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>Los archivos que piden <c>\usepackage</c> y <c>\documentclass</c>, sin compilar.</summary>
    public static IReadOnlyList<string> AskedBy(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return [.. Asked().Matches(code).SelectMany(m => m.Groups["names"].Value.Split(',').Select(n => n.Trim() + (m.Groups["kind"].Value.EndsWith("class", StringComparison.OrdinalIgnoreCase) ? ".cls" : ".sty")))
            .Where(f => PackageFile().IsMatch(f)).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>De esos archivos, los que ni ese LaTeX ni la carpeta del documento tienen.</summary>
    public static async Task<IReadOnlyList<string>> NotInAsync(TexDistribution tex, IReadOnlyCollection<string> files, string? directory, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(tex);
        ArgumentNullException.ThrowIfNull(files);
        if (files.Count == 0 || tex.Find("kpsewhich") is not { } program)
        {
            return [];
        }

        var (_, output) = await TexProcess.RunAsync(program, [.. files], Path.GetTempPath(), TimeSpan.FromMinutes(1), null, token).ConfigureAwait(false);
        var found = output.Split('\n').Select(l => l.Trim()).Select(l => l[(l.LastIndexOfAny(['/', '\\']) + 1)..]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. files.Where(f => !found.Contains(f) && (directory is null || !File.Exists(Path.Combine(directory, f))))];
    }

    /// <summary>Agrega los paquetes que traen esos archivos y dice cuáles fueron; vacío si no hay ninguno que los traiga, o no hay permiso.</summary>
    /// <param name="adding">Se llama con el nombre de los que se van a bajar.</param>
    /// <exception cref="IOException">No se pudieron descargar.</exception>
    public static async Task<IReadOnlyList<string>> AddAsync(TexDistribution tex, IReadOnlyCollection<string> files, Action<IReadOnlyList<string>>? adding = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (files.Count == 0 || !TexEngine.MayChange(tex))
        {
            return [];
        }

        await Adding.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var manager = TexManager.For(tex);
            var names = await manager.WithAsync(files.Where(f => PackageFile().IsMatch(f)), token).ConfigureAwait(false);
            if (names.Count == 0)
            {
                return [];
            }

            adding?.Invoke(names);
            await manager.InstallAsync(names).ConfigureAwait(false);
            Changed?.Invoke();
            return names;
        }
        finally
        {
            Adding.Release();
        }
    }

    /// <summary>Agrega paquetes por su nombre, como <c>pgfplots</c>, con los que ellos necesiten. Los que ya estén se quedan como están.</summary>
    public static async Task AddByNameAsync(TexDistribution tex, IReadOnlyCollection<string> names, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(names);
        if (names.Count == 0 || !TexEngine.MayChange(tex))
        {
            return;
        }

        if (names.FirstOrDefault(n => !IsName(n)) is { } wrong)
        {
            throw new ArgumentException($"«{wrong}» no es el nombre de un paquete.", nameof(names));
        }

        await ChangeAsync(tex, manager => manager.InstallAsync(names), token).ConfigureAwait(false);
    }

    internal static bool IsName(string text) => PackageName().IsMatch(text);

    /// <summary>De uno en uno: dos cambios a la vez estropearían la lista del gestor.</summary>
    private static async Task ChangeAsync(TexDistribution tex, Func<TexManager, Task> change, CancellationToken token)
    {
        await Adding.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var manager = TexManager.For(tex);
            await change(manager).ConfigureAwait(false);
            manager.Tidy();
        }
        finally
        {
            Adding.Release();
        }

        Changed?.Invoke();
    }

    [GeneratedRegex(@"^([^\n]{79})\n", RegexOptions.Multiline)]
    private static partial Regex WrappedLine();

    [GeneratedRegex(@"(?:File [`'‘]|I can't find file [`'‘]|couldn't open (?:style|database) file |Couldn't find )(?<file>[^`'’\s]+)", RegexOptions.IgnoreCase)]
    private static partial Regex NotFound();

    [GeneratedRegex(@"Font \S+?=(?<font>[A-Za-z0-9-]+)\b[^\n]* not loadable: Metric")]
    private static partial Regex NoFont();

    [GeneratedRegex(@"Package babel Error: Unknown option [`'‘](?<language>[A-Za-z]+)")]
    private static partial Regex NoLanguage();

    /// <summary>Un nombre sin carpetas ni signos, de los que trae un paquete.</summary>
    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._+-]*\.(?:sty|cls|ldf|def|clo|cfg|fd|tfm|bst|bbx|cbx|lbx|dbx|tikz|code\.tex|enc|map|pfb|lua|ltx)\z")]
    private static partial Regex PackageFile();

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9_-]*\z")]
    private static partial Regex PackageName();

    [GeneratedRegex(@"(?<=^[^%\n]*)\\(?<kind>documentclass|LoadClass|usepackage|RequirePackage)\s*(?:\[[^\]]*\])?\s*\{(?<names>[^}]*)\}", RegexOptions.Multiline)]
    private static partial Regex Asked();
}
