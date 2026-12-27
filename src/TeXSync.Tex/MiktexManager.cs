using System.Collections.Immutable;
using System.Globalization;

namespace TeXSync.Tex;

/// <summary>
/// El gestor de MiKTeX, <c>miktex packages</c>. Guarda en el equipo la lista de todos sus paquetes con sus archivos, así que para
/// verla o buscar en ella no hace falta red. No dice cuáles dependen de cuáles.
/// </summary>
internal sealed class MiktexManager(TexDistribution tex) : TexManager(tex)
{
    /// <summary>Un paquete por línea, con sus datos separados por tabuladores.</summary>
    private const string Columns = "{id}\t{isInstalled}\t{isRemovable}\t{size}\t{title}";

    /// <summary>
    /// Sin ellos no se compila nada, o no volverían solos: el núcleo de LaTeX, sus programas, sus letras y lo que MiKTeX necesita
    /// para funcionar (<c>miktex-...</c>).
    /// </summary>
    private static readonly HashSet<string> Base = new(StringComparer.Ordinal)
    {
        "amsfonts", "babel", "bibtex", "cm", "dehyph", "ec", "epstopdf-pkg", "etex", "etex-pkg", "firstaid", "fontconfig", "fontspec", "graphics", "graphics-cfg", "graphics-def", "hyph-utf8", "hyphen-base",
        "iftex", "knuth-lib", "l3backend", "l3kernel", "l3packages", "latex", "latex-bin", "latex-firstaid", "latex-fonts", "latex-tools", "latexconfig", "lm", "ltxbase", "lualibs", "luaotfload", "metafont", "modes",
        "pdftex", "plain", "tetex", "tex-ini-files", "unicode-data", "xetex",
    };

    public override async Task<IReadOnlyList<TexPackage>> InstalledAsync(CancellationToken token) =>
        [.. (await ListAsync(Columns, token).ConfigureAwait(false)).Select(Package).Where(p => p.Installed).Select(p => p.Package)];

    public override async Task<TexLibrary> ReadAsync(CancellationToken token)
    {
        var all = Read(await ListAsync(Columns, token).ConfigureAwait(false));
        TexPackage[] installed = [.. all.Where(p => p.Installed).Select(p => p.Package)];
        return new(installed, Removed(installed), [.. all.Select(p => p.Package)], installed.Sum(p => p.Size),
            all.Count == 0 ? "MiKTeX todavía no descargó la lista de sus paquetes. Pulsa «Actualizar todos» para traerla." : null);
    }

    public override async Task<IReadOnlyList<string>> WithAsync(IEnumerable<string> files, CancellationToken token) =>
        With(await ListAsync("{id}\t{runFiles}", token).ConfigureAwait(false), files);

    public override async Task InstallAsync(IReadOnlyCollection<string> names)
    {
        var (exit, output) = await RunAsync(["install", .. names], TimeSpan.FromMinutes(10), CancellationToken.None).ConfigureAwait(false);
        if (exit != 0)
        {
            throw new IOException($"MiKTeX no pudo agregar {string.Join(", ", names)}. {Reason(output)}");
        }
    }

    public override async Task RemoveAsync(IReadOnlyCollection<string> names)
    {
        var (exit, output) = await RunAsync(["remove", .. names], TimeSpan.FromMinutes(5), CancellationToken.None).ConfigureAwait(false);
        if (exit != 0)
        {
            throw new IOException($"MiKTeX no pudo quitar {string.Join(", ", names)}. {Reason(output)}");
        }
    }

    public override async Task UpdateAsync()
    {
        foreach (var order in new[] { "update-package-database", "update" })
        {
            var (exit, output) = await RunAsync([order], TimeSpan.FromHours(1), CancellationToken.None).ConfigureAwait(false);
            if (exit != 0)
            {
                throw new IOException($"MiKTeX no pudo actualizar sus paquetes. {Reason(output)}");
            }
        }
    }

    internal static IReadOnlyList<(TexPackage Package, bool Installed)> Read(IEnumerable<string[]> lines) =>
        [.. lines.Select(Package).OrderBy(p => p.Package.Name, StringComparer.OrdinalIgnoreCase)];

    /// <summary>De la lista con los archivos de cada paquete, los que traen esos. En Windows, sus rutas llevan los signos de Windows.</summary>
    internal static IReadOnlyList<string> With(IEnumerable<string[]> lines, IEnumerable<string> files)
    {
        var wanted = files.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Where(l => l.Length > 1 && !l[0].EndsWith("-dev", StringComparison.Ordinal)))
        {
            foreach (var path in line[1].Split([':', ';'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (path[(path.LastIndexOfAny(['/', '\\']) + 1)..] is var file && wanted.Contains(file))
                {
                    found.TryAdd(file, line[0]);
                }
            }
        }

        return [.. found.Values.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    /// <summary>Lo que dice al fallar: «Sorry, but: ...», en inglés.</summary>
    internal static string Reason(string output) =>
        output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("Sorry, but:", StringComparison.Ordinal)) is { } said
            ? $"Dice: {said["Sorry, but:".Length..].Trim()}"
            : "Revisa la conexión y vuelve a intentarlo.";

    private static (TexPackage Package, bool Installed) Package(string[] line)
    {
        var installed = line[1] == "true";
        var size = long.TryParse(line[3], CultureInfo.InvariantCulture, out var bytes) ? bytes : 0;
        return (new(line[0], size, line[4], ImmutableArray<string>.Empty, line[0].StartsWith("miktex-", StringComparison.Ordinal) || Base.Contains(line[0]) || (installed && line[2] != "true")), installed);
    }

    /// <summary>La lista de paquetes. Entre sus líneas puede haber avisos, que no llevan tabuladores.</summary>
    private async Task<IReadOnlyList<string[]>> ListAsync(string template, CancellationToken token)
    {
        var (_, output) = await RunAsync(["list", "--template", template], TimeSpan.FromMinutes(2), token).ConfigureAwait(false);
        return Lines(output, template.Count(c => c == '\t') + 1);
    }

    internal static IReadOnlyList<string[]> Lines(string output, int columns) =>
        [.. output.Split('\n').Select(l => l.TrimEnd('\r').Split('\t')).Where(l => l.Length == columns && TexPackages.IsName(l[0]))];

    private Task<(int Exit, string Output)> RunAsync(string[] arguments, TimeSpan limit, CancellationToken token) =>
        TexProcess.RunAsync(Tex.Find("miktex") ?? throw new IOException("MiKTeX ya no está en su carpeta."), ["packages", .. arguments], Path.GetTempPath(), limit, null, token);
}
