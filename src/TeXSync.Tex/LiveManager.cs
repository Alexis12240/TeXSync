using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using TeXSync.Distribution;

namespace TeXSync.Tex;

/// <summary>El gestor de TeX Live y de TinyTeX, que es una parte suya: <c>tlmgr</c>, con el Perl que trae.</summary>
internal sealed class LiveManager(TexDistribution tex) : TexManager(tex)
{
    /// <summary>
    /// De dónde baja los suyos el LaTeX de TeXSync: una copia oficial de CTAN. Es fija: un documento no puede pedir paquetes de
    /// otro sitio. Los demás LaTeX siguen usando el sitio que tengan puesto.
    /// </summary>
    private const string Repository = "https://tlnet.yihui.org";

    /// <summary>
    /// Lo que hace falta para compilar con cada programa, para la bibliografía y para agregar paquetes. Sin las letras de
    /// amsfonts, o sin metafont, que dibuja las que solo vienen así, LaTeX no dice qué paquete le falta: no volverían solos.
    /// </summary>
    private static readonly string[] Roots = ["scheme-infraonly", "texlive.infra", "texlive-scripts", "latex-bin", "pdftex", "xetex", "luahbtex", "bibtex", "amsfonts", "metafont"];

    /// <summary>TeX Live cuenta el tamaño en bloques.</summary>
    private const long Block = 4096;

    /// <summary>Cuándo falló la conexión por última vez.</summary>
    private static long? _failed;

    private bool IsOwn => Tex.Kind == TexKind.Own;

    private string Root => Tex.Root ?? throw new IOException("Los paquetes de este LaTeX los administra el sistema, no TeXSync.");

    private string Database => Path.Combine(Root, "tlpkg", "texlive.tlpdb");

    /// <summary>La lista de todos los paquetes, si este LaTeX no trae la suya y hubo que pedirla.</summary>
    private string SavedList => Path.Combine(Notes, "paquetes.tlpdb");

    protected override string RemovedFile => IsOwn ? Path.Combine(Root, "quitados.txt") : base.RemovedFile;

    public override Task<IReadOnlyList<TexPackage>> InstalledAsync(CancellationToken token) => Task.FromResult(Installed());

    public override async Task<TexLibrary> ReadAsync(CancellationToken token)
    {
        var installed = Installed();

        // TinyTeX trae la lista de todos los paquetes; a TeX Live se le pide una vez y se guarda.
        var (list, copy) = (Path.Combine(Root, "tlpkg", "texlive-catalogue-only.tlpdb"), SavedList);
        string? problem = null;
        if (!File.Exists(list))
        {
            list = copy;
            if (!File.Exists(copy))
            {
                var (exit, output) = await RunAsync(["dump-tlpdb", "--remote"], TimeSpan.FromMinutes(3), token).ConfigureAwait(false);
                if (exit == 0 && output.Contains("\nname ", StringComparison.Ordinal))
                {
                    Directory.CreateDirectory(Notes);
                    await File.WriteAllTextAsync(copy, output, token).ConfigureAwait(false);
                }
                else
                {
                    problem = "No se pudo descargar la lista de los paquetes que se pueden agregar. Revisa la conexión y vuelve a entrar.";
                }
            }
        }

        var available = File.Exists(list)
            ? Read(File.ReadLines(list)).Where(p => !p.Name.StartsWith("collection-", StringComparison.Ordinal) && !p.Name.StartsWith("scheme-", StringComparison.Ordinal)).ToList()
            : [];

        // Lo que ya está no dice siempre para qué sirve; la lista de todos, sí.
        var about = available.ToDictionary(p => p.Name, p => p.Description, StringComparer.Ordinal);
        installed = [.. installed.Select(p => p.Description.Length > 0 ? p : p with { Description = about.GetValueOrDefault(p.Name, string.Empty) })];

        // Uno pequeño se mide entero; en uno completo hay cientos de miles de archivos y basta con lo que dice su lista.
        var whole = Tex.Kind == TexKind.TeXLive ? installed.Sum(p => p.Size)
            : new DirectoryInfo(Root).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Sum(f => f.Length);
        return new(installed, Removed(installed), available, whole, problem);
    }

    public override async Task<IReadOnlyList<string>> WithAsync(IEnumerable<string> files, CancellationToken token)
    {
        // El gestor insiste medio minuto antes de rendirse: sin red no se le pregunta cada vez que se deja de escribir.
        if (_failed is { } failed && Environment.TickCount64 - failed < 60_000)
        {
            throw new IOException(NoConnection);
        }

        _failed = null;
        var packages = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var (exit, found) = await RunAsync(["search", "--global", "--file", "/" + Regex.Escape(file) + "$"], TimeSpan.FromMinutes(2), token).ConfigureAwait(false);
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

        return [.. packages];
    }

    public override async Task InstallAsync(IReadOnlyCollection<string> names)
    {
        CheckFolder();
        string[] order = ["install", .. names];
        var (exit, output) = await RunAsync(order, TimeSpan.FromMinutes(10), CancellationToken.None).ConfigureAwait(false);
        if (output.Contains("tlmgr itself needs to be updated", StringComparison.Ordinal))
        {
            await RunToUpdateAsync(["update", "--self"]).ConfigureAwait(false);
            (exit, output) = await RunAsync(order, TimeSpan.FromMinutes(10), CancellationToken.None).ConfigureAwait(false);
        }

        if (exit != 0)
        {
            throw new IOException(IsOld(output) ? Old
                : output.Contains("not present in repository", StringComparison.Ordinal) ? $"TeX Live no tiene {string.Join(", ", names)}."
                : $"No se pudo agregar {string.Join(", ", names)}. Revisa la conexión y vuelve a intentarlo.");
        }
    }

    public override async Task RemoveAsync(IReadOnlyCollection<string> names)
    {
        CheckFolder();
        var (exit, _) = await RunAsync(["remove", "--force", .. names], TimeSpan.FromMinutes(5), CancellationToken.None).ConfigureAwait(false);
        if (exit != 0)
        {
            throw new IOException($"No se pudo quitar {names.First()}. Espera a que termine de compilar y vuelve a intentarlo.");
        }
    }

    public override async Task UpdateAsync()
    {
        CheckFolder();
        var (exit, output) = await RunToUpdateAsync(["update", "--self", "--all"]).ConfigureAwait(false);
        if (exit != 0)
        {
            throw new IOException(IsOld(output) ? Old : "No se pudieron actualizar todos los paquetes. Revisa la conexión y vuelve a intentarlo.");
        }

        Discard(SavedList); // También puede haber paquetes nuevos.
    }

    public override void Tidy()
    {
        if (IsOwn)
        {
            ForgetCatalogue();
        }
    }

    private static bool IsOld(string output) => output.Contains("is older than remote repository", StringComparison.Ordinal);

    private string Old => IsOwn
        ? "Este LaTeX es de un año anterior y ya no recibe paquetes. Quítalo en Configuración, LaTeX, y vuelve a descargarlo."
        : $"{Tex.Name} es de un año anterior y ya no recibe paquetes. Instala el de este año, o usa el pequeño de TeXSync.";

    /// <summary>Uno instalado para todo el equipo puede estar en una carpeta protegida. Se mira antes, porque el gestor lo dice a medias.</summary>
    private void CheckFolder()
    {
        var test = Path.Combine(Root, "tlpkg", $"texsync-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(test, []);
            File.Delete(test);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"{Tex.Name} está en una carpeta protegida, {Root}. Para cambiarlo, abre TeXSync como administrador; o usa el pequeño de TeXSync.", exception);
        }
    }

    private IReadOnlyList<TexPackage> Installed() => File.Exists(Database) ? Read(File.ReadLines(Database)) : [];

    /// <summary>
    /// Los paquetes de una base de datos de TeX Live. Los programas (<c>xetex.windows</c>) se cuentan con su paquete; los
    /// ajustes, las colecciones y los esquemas no ocupan nada y no salen.
    /// </summary>
    internal static IReadOnlyList<TexPackage> Read(IEnumerable<string> lines)
    {
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        Entry? entry = null;
        foreach (var line in lines)
        {
            if (line.Length == 0 || line[0] == ' ')
            {
                continue;
            }

            var cut = line.IndexOf(' ', StringComparison.Ordinal);
            var (key, value) = cut < 0 ? (line, string.Empty) : (line[..cut], line[(cut + 1)..]);
            if (key == "name")
            {
                entries[value] = entry = new Entry();
            }
            else if (entry is null)
            {
                continue;
            }
            else if (key == "category")
            {
                entry.Category = value;
            }
            else if (key == "shortdesc")
            {
                entry.Description = value;
            }
            else if (key == "depend")
            {
                entry.Needs.Add(value);
            }
            else if (key is "runfiles" or "binfiles" or "docfiles" or "srcfiles" && value.IndexOf("size=", StringComparison.Ordinal) is >= 0 and var at
                && long.TryParse(value.AsSpan(at + 5), CultureInfo.InvariantCulture, out var blocks))
            {
                entry.Size += blocks * Block;
            }
        }

        // Los programas de un paquete: «xetex.windows» es parte de «xetex».
        foreach (var (name, part) in entries)
        {
            if (name.LastIndexOf('.') is > 0 and var dot && entries.TryGetValue(name[..dot], out var owner))
            {
                owner.Size += part.Size;
            }
        }

        var needed = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(Roots);
        while (pending.TryPop(out var name))
        {
            if (entries.TryGetValue(name, out var root) && needed.Add(name))
            {
                root.Needs.ForEach(pending.Push);
            }
        }

        return
        [
            .. entries.Where(e => TexPackages.IsName(e.Key) && e.Value.Category is not ("Scheme" or "Collection"))
                .Select(e => new TexPackage(e.Key, e.Value.Size, e.Value.Description, [.. e.Value.Needs.Where(n => TexPackages.IsName(n))], needed.Contains(e.Key) || e.Value.Category == "TLCore"))
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
        ];
    }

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
            else if (line.EndsWith(':') && TexPackages.IsName(line[..^1]))
            {
                package = line[..^1];
            }
        }

        return null;
    }

    /// <summary>
    /// Borra la copia de la lista del repositorio que guarda el gestor: son 18 MB, más que casi cualquier paquete, y la vuelve a
    /// bajar cuando hace falta. Al compilar se deja, porque puede pedir varios paquetes seguidos.
    /// </summary>
    private void ForgetCatalogue()
    {
        var folder = new DirectoryInfo(Path.Combine(Root, "tlpkg"));
        foreach (var copy in folder.Exists ? folder.GetFiles().Where(f => f.Name.StartsWith("texlive.tlpdb.main.", StringComparison.Ordinal)) : [])
        {
            Discard(copy.FullName);
        }
    }

    /// <summary>
    /// Lo que cambia el propio gestor. En Windows no puede cambiarse mientras está abierto: lo acaba de hacer su
    /// <c>tlmgr.bat</c> al cerrarse.
    /// </summary>
    private Task<(int Exit, string Output)> RunToUpdateAsync(string[] arguments) => OperatingSystem.IsWindows()
        ? TexProcess.RunAsync(Path.Combine(Tex.Programs, "tlmgr.bat"), [.. IsOwn ? ["--repository", Repository] : Array.Empty<string>(), .. arguments], Root, TimeSpan.FromHours(1), Network(), CancellationToken.None)
        : RunAsync(arguments, TimeSpan.FromHours(1), CancellationToken.None);

    private Task<(int Exit, string Output)> RunAsync(string[] arguments, TimeSpan limit, CancellationToken token)
    {
        TexCompiler.StopReady(); // Windows no deja cambiar un programa que está abierto.
        string[] all = [.. IsOwn ? ["--repository", Repository, "--verify-repo=main"] : Array.Empty<string>(), .. arguments];
        if (!OperatingSystem.IsWindows())
        {
            return TexProcess.RunAsync(Path.Combine(Tex.Programs, "tlmgr"), all, Root, limit, Network(), token);
        }

        var perl = Path.Combine(Root, "tlpkg", "tlperl");
        return TexProcess.RunAsync(Path.Combine(perl, "bin", "perl.exe"), [Path.Combine(Root, "texmf-dist", "scripts", "texlive", "tlmgr.pl"), .. all], Root, limit, new Dictionary<string, string>(Network())
        {
            ["PATH"] = string.Join(Path.PathSeparator, Tex.Programs, Path.Combine(perl, "bin"), Environment.GetEnvironmentVariable("PATH")),
            ["PERL5LIB"] = Path.Combine(perl, "lib"),
        }, token);
    }

    /// <summary>
    /// El gestor descarga con curl, que ya elige solo entre IPv6 e IPv4 al conectar. Si TeXSync tiene una fija, se le dice en unos
    /// ajustes aparte.
    /// </summary>
    private static Dictionary<string, string> Network()
    {
        if (Connection.Fixed is not { } family)
        {
            return [];
        }

        var folder = Path.Combine(Path.GetDirectoryName(TexEngine.Folder)!, "conexion-" + family.ToString().ToLowerInvariant());
        try
        {
            Directory.CreateDirectory(folder);
            foreach (var name in new[] { ".curlrc", "_curlrc" })
            {
                if (Path.Combine(folder, name) is var file && !File.Exists(file))
                {
                    File.WriteAllText(file, family.ToString().ToLowerInvariant() + "\n");
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        return new() { ["CURL_HOME"] = folder };
    }

    private sealed class Entry
    {
        public string Category { get; set; } = string.Empty;

        public string Description { get; set; } = string.Empty;

        public long Size { get; set; }

        public List<string> Needs { get; } = [];
    }
}
