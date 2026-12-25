using System.Collections.Immutable;
using System.Globalization;

namespace TeXSync.Tex;

/// <param name="Size">Lo que ocupa en el disco, en bytes.</param>
/// <param name="Description">Para qué sirve, en el inglés de TeX Live; vacío si no lo dice.</param>
/// <param name="Needs">Los paquetes que necesita.</param>
/// <param name="IsBase">Sin él no se compila nada: no se puede quitar.</param>
public sealed record TexPackage(string Name, long Size, string Description, ImmutableArray<string> Needs, bool IsBase);

/// <summary>Lo que hay en el LaTeX de TeXSync: ver qué ocupa cada paquete, quitarlo y recuperarlo.</summary>
public static partial class TexPackages
{
    /// <summary>
    /// Lo que hace falta para compilar con cada programa, para la bibliografía y para agregar paquetes. Sin las letras de
    /// amsfonts, o sin metafont, que dibuja las que solo vienen así, LaTeX no dice qué paquete le falta: no volverían solos.
    /// </summary>
    private static readonly string[] Roots = ["scheme-infraonly", "texlive.infra", "texlive-scripts", "latex-bin", "pdftex", "xetex", "luahbtex", "bibtex", "amsfonts", "metafont"];

    /// <summary>TeX Live cuenta el tamaño en bloques.</summary>
    private const long Block = 4096;

    /// <summary>Se produce al agregarse o quitarse paquetes, en cualquier hilo.</summary>
    public static event Action? Changed;

    private static string Database => Path.Combine(TexEngine.Folder, "tlpkg", "texlive.tlpdb");

    /// <summary>Los que se quitaron a mano: va con el LaTeX, y se borra con él.</summary>
    private static string RemovedFile => Path.Combine(TexEngine.Folder, "quitados.txt");

    /// <summary>Los que hay, por nombre; vacío si el LaTeX no es de TeXSync.</summary>
    public static IReadOnlyList<TexPackage> Installed() => File.Exists(Database) ? Read(File.ReadLines(Database)) : [];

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
            .. entries.Where(e => PackageName().IsMatch(e.Key) && e.Value.Category is not ("Scheme" or "Collection"))
                .Select(e => new TexPackage(e.Key, e.Value.Size, e.Value.Description, [.. e.Value.Needs.Where(n => PackageName().IsMatch(n))], needed.Contains(e.Key) || e.Value.Category == "TLCore"))
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
        ];
    }

    /// <summary>Los que dejarían de funcionar sin ese paquete: los que lo necesitan, y los que necesitan a esos.</summary>
    public static IReadOnlyList<TexPackage> NeededBy(IReadOnlyList<TexPackage> installed, string name)
    {
        ArgumentNullException.ThrowIfNull(installed);
        var lost = new HashSet<string>(StringComparer.Ordinal) { name };
        while (installed.Where(p => !lost.Contains(p.Name) && p.Needs.Any(lost.Contains)).ToList() is { Count: > 0 } more)
        {
            lost.UnionWith(more.Select(p => p.Name));
        }

        return [.. installed.Where(p => p.Name != name && lost.Contains(p.Name))];
    }

    /// <summary>
    /// Quita un paquete y los que lo necesitan. Si un documento los vuelve a pedir, se agregan solos, como cualquier otro.
    /// </summary>
    /// <exception cref="IOException">No se pudieron quitar, o LaTeX no compila sin ellos.</exception>
    public static async Task RemoveAsync(string name, CancellationToken token = default)
    {
        if (TexEngine.Source != TexSource.Own)
        {
            return;
        }

        await Adding.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var installed = Installed();
            if (installed.FirstOrDefault(p => p.Name == name) is not { } package)
            {
                return;
            }

            TexPackage[] all = [package, .. NeededBy(installed, name)];
            if (all.FirstOrDefault(p => p.IsBase) is { } needed)
            {
                throw new IOException($"LaTeX no compila sin {needed.Name}.");
            }

            // Tampoco se puede cancelar: vale lo mismo que al agregar.
            var (exit, _) = await ManagerAsync(["remove", "--force", .. all.Select(p => p.Name)], TimeSpan.FromMinutes(5), CancellationToken.None).ConfigureAwait(false);
            if (exit != 0 || Installed().Any(p => p.Name == name))
            {
                throw new IOException($"No se pudo quitar {name}. Espera a que termine de compilar y vuelve a intentarlo.");
            }

            ForgetCatalogue();
            await File.WriteAllLinesAsync(RemovedFile, Removed().Reverse().Except(all.Select(p => p.Name)).Concat(all.Select(p => p.Name)), CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            Adding.Release();
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Borra la copia de la lista del repositorio que guarda el gestor: son 18 MB, más que casi cualquier paquete, y la vuelve a
    /// bajar cuando hace falta. Al compilar se deja, porque puede pedir varios paquetes seguidos.
    /// </summary>
    private static void ForgetCatalogue()
    {
        foreach (var copy in Directory.EnumerateFiles(Path.GetDirectoryName(Database)!).Where(f => Path.GetFileName(f).StartsWith("texlive.tlpdb.main.", StringComparison.Ordinal)))
        {
            try
            {
                File.Delete(copy);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Solo ocupa espacio: se borrará la próxima vez.
            }
        }
    }

    /// <summary>Los que se quitaron a mano y siguen sin estar, el último primero.</summary>
    public static IReadOnlyList<string> Removed()
    {
        if (!File.Exists(RemovedFile))
        {
            return [];
        }

        var installed = Installed().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        return [.. File.ReadAllLines(RemovedFile).Where(n => PackageName().IsMatch(n) && !installed.Contains(n)).Reverse()];
    }

    /// <summary>Todos los que tiene TeX Live, con para qué sirven, según la lista que trae LaTeX: se lee sin red y no dice lo que ocupan.</summary>
    public static IReadOnlyList<TexPackage> Available()
    {
        var catalogue = Path.Combine(TexEngine.Folder, "tlpkg", "texlive-catalogue-only.tlpdb");
        return File.Exists(catalogue)
            ? [.. Read(File.ReadLines(catalogue)).Where(p => !p.Name.StartsWith("collection-", StringComparison.Ordinal) && !p.Name.StartsWith("scheme-", StringComparison.Ordinal))]
            : [];
    }

    /// <summary>Los que tienen ese texto en el nombre o en la descripción: primero el que se llama así y los que empiezan así.</summary>
    public static IEnumerable<TexPackage> Search(IEnumerable<TexPackage> packages, string text) =>
        packages.Select(p => (Package: p, Rank: Rank(p, text.Trim()))).Where(p => p.Rank < 4).OrderBy(p => p.Rank).Select(p => p.Package);

    private static int Rank(TexPackage package, string text) =>
        package.Name.Equals(text, StringComparison.OrdinalIgnoreCase) ? 0
        : package.Name.StartsWith(text, StringComparison.OrdinalIgnoreCase) ? 1
        : package.Name.Contains(text, StringComparison.OrdinalIgnoreCase) ? 2
        : package.Description.Contains(text, StringComparison.OrdinalIgnoreCase) ? 3 : 4;

    private sealed class Entry
    {
        public string Category { get; set; } = string.Empty;

        public string Description { get; set; } = string.Empty;

        public long Size { get; set; }

        public List<string> Needs { get; } = [];
    }
}
