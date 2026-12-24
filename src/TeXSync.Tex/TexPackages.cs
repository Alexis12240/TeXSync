using System.Text.RegularExpressions;

namespace TeXSync.Tex;

/// <summary>
/// Los paquetes que le faltan al LaTeX de TeXSync: se sabe cuáles por lo que dice LaTeX al compilar, y se bajan del repositorio
/// de TeX Live. A un LaTeX que ya estaba en el equipo no se le agrega nada.
/// </summary>
public static partial class TexPackages
{
    /// <summary>Una copia oficial de CTAN. Es fija: un documento no puede pedir paquetes de otro sitio.</summary>
    private const string Repository = "https://tlnet.yihui.org";

    private const string NoConnection = "Este paquete no está instalado y no se pudo descargar. Revisa la conexión y vuelve a compilar en un minuto.";

    private static readonly SemaphoreSlim Adding = new(1);

    /// <summary>Cuándo falló la conexión por última vez.</summary>
    private static long? _failed;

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

    /// <summary>Agrega los paquetes que traen esos archivos y dice cuáles fueron; vacío si no hay ninguno que los traiga.</summary>
    /// <param name="adding">Se llama con el nombre de los que se van a bajar.</param>
    /// <exception cref="IOException">No se pudieron descargar.</exception>
    public static async Task<IReadOnlyList<string>> AddAsync(IReadOnlyCollection<string> files, Action<IReadOnlyList<string>>? adding = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (TexEngine.Source != TexSource.Own)
        {
            return [];
        }

        await Adding.WaitAsync(token).ConfigureAwait(false);
        try
        {
            // El gestor insiste medio minuto antes de rendirse: sin red no se le pregunta cada vez que se deja de escribir.
            if (_failed is { } failed && Environment.TickCount64 - failed < 60_000)
            {
                throw new IOException(NoConnection);
            }

            _failed = null;
            var packages = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var file in files.Where(f => PackageFile().IsMatch(f)))
            {
                var (exit, found) = await ManagerAsync(["search", "--global", "--file", "/" + Regex.Escape(file) + "$"], TimeSpan.FromMinutes(2), token).ConfigureAwait(false);
                if (exit != 0 || found.Contains("could not get texlive.tlpdb", StringComparison.Ordinal))
                {
                    _failed = Environment.TickCount64;
                    throw new IOException(NoConnection);
                }

                if (PackageOf(found, file) is { } package)
                {
                    packages.Add(package);
                }
            }

            if (packages.Count == 0)
            {
                return [];
            }

            string[] names = [.. packages];
            adding?.Invoke(names);
            await InstallAsync(names).ConfigureAwait(false);
            return names;
        }
        finally
        {
            Adding.Release();
        }
    }

    /// <summary>
    /// Agrega paquetes por su nombre en TeX Live, como <c>pgfplots</c>, con los que ellos necesiten. Los que ya estén se quedan
    /// como están.
    /// </summary>
    public static async Task AddByNameAsync(IReadOnlyCollection<string> names, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(names);
        if (TexEngine.Source != TexSource.Own || names.Count == 0)
        {
            return;
        }

        if (names.FirstOrDefault(n => !PackageName().IsMatch(n)) is { } wrong)
        {
            throw new ArgumentException($"«{wrong}» no es el nombre de un paquete.", nameof(names));
        }

        await Adding.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await InstallAsync(names).ConfigureAwait(false);
        }
        finally
        {
            Adding.Release();
        }
    }

    /// <summary>Los que hay en el LaTeX de TeXSync, sin contar los programas.</summary>
    public static IReadOnlyList<string> Installed()
    {
        var database = Path.Combine(TexEngine.Folder, "tlpkg", "texlive.tlpdb");
        return !File.Exists(database) ? []
            : [.. File.ReadLines(database).Where(l => l.StartsWith("name ", StringComparison.Ordinal)).Select(l => l[5..]).Where(n => !n.Contains('.', StringComparison.Ordinal) && !n.StartsWith("00", StringComparison.Ordinal)).Order(StringComparer.Ordinal)];
    }

    /// <summary>No se puede cancelar: a la mitad dejaría LaTeX estropeado, y quien escribe cancela a cada momento.</summary>
    private static async Task InstallAsync(IReadOnlyCollection<string> names)
    {
        string[] order = ["install", .. names];
        var (exit, output) = await ManagerAsync(order, TimeSpan.FromMinutes(10), CancellationToken.None).ConfigureAwait(false);
        if (output.Contains("tlmgr itself needs to be updated", StringComparison.Ordinal))
        {
            await UpdateManagerAsync().ConfigureAwait(false);
            (exit, output) = await ManagerAsync(order, TimeSpan.FromMinutes(10), CancellationToken.None).ConfigureAwait(false);
        }

        if (exit == 0)
        {
            return;
        }

        throw new IOException(output.Contains("is older than remote repository", StringComparison.Ordinal)
            ? "Este LaTeX es de un año anterior y ya no recibe paquetes. Quítalo en Configuración, LaTeX, y vuelve a descargarlo."
            : $"No se pudo agregar {string.Join(", ", names)}. Revisa la conexión y vuelve a compilar.");
    }

    /// <summary>
    /// Pone al día el gestor, que si no se niega a agregar nada. En Windows no puede cambiarse mientras está abierto: lo acaba
    /// de hacer su <c>tlmgr.bat</c> al cerrarse.
    /// </summary>
    private static Task<(int Exit, string Output)> UpdateManagerAsync() => OperatingSystem.IsWindows()
        ? TexProcess.RunAsync(Path.Combine(TexEngine.Programs(TexEngine.Folder)!, "tlmgr.bat"), ["--repository", Repository, "update", "--self"], TexEngine.Folder, TimeSpan.FromMinutes(10), null, CancellationToken.None)
        : ManagerAsync(["update", "--self"], TimeSpan.FromMinutes(10), CancellationToken.None);

    /// <summary>De lo que contesta el gestor, el paquete que trae ese archivo: bajo cada nombre van sus archivos.</summary>
    internal static string? PackageOf(string answer, string file)
    {
        string? package = null;
        foreach (var line in answer.Split('\n').Select(l => l.TrimEnd('\r')))
        {
            if (line.StartsWith('\t') || line.StartsWith(' '))
            {
                // Las versiones de prueba de LaTeX traen copias de los mismos archivos.
                if (package is not null && line.TrimEnd().EndsWith("/" + file, StringComparison.Ordinal) && !package.EndsWith("-dev", StringComparison.Ordinal))
                {
                    return package;
                }
            }
            else if (line.EndsWith(':') && PackageName().IsMatch(line[..^1]))
            {
                package = line[..^1];
            }
        }

        return null;
    }

    /// <summary>El gestor de TeX Live, <c>tlmgr</c>, con el Perl que trae.</summary>
    private static Task<(int Exit, string Output)> ManagerAsync(string[] arguments, TimeSpan limit, CancellationToken token)
    {
        var root = TexEngine.Folder;
        var programs = TexEngine.Programs(root)!;
        string[] all = ["--repository", Repository, "--verify-repo=main", .. arguments];
        if (!OperatingSystem.IsWindows())
        {
            return TexProcess.RunAsync(Path.Combine(programs, "tlmgr"), all, root, limit, null, token);
        }

        var perl = Path.Combine(root, "tlpkg", "tlperl");
        return TexProcess.RunAsync(Path.Combine(perl, "bin", "perl.exe"), [Path.Combine(root, "texmf-dist", "scripts", "texlive", "tlmgr.pl"), .. all], root, limit, new Dictionary<string, string>
        {
            ["PATH"] = string.Join(Path.PathSeparator, programs, Path.Combine(perl, "bin"), Environment.GetEnvironmentVariable("PATH")),
            ["PERL5LIB"] = Path.Combine(perl, "lib"),
        }, token);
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
}
