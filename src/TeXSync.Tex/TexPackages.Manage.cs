using System.Collections.Immutable;

namespace TeXSync.Tex;

/// <param name="Size">Lo que ocupa en el disco, en bytes.</param>
/// <param name="Description">Para qué sirve, en inglés; vacío si no lo dice.</param>
/// <param name="Needs">Los paquetes que necesita.</param>
/// <param name="IsBase">Sin él no se compila nada: no se puede quitar.</param>
public sealed record TexPackage(string Name, long Size, string Description, ImmutableArray<string> Needs, bool IsBase);

/// <summary>Lo que hay en un LaTeX: ver qué ocupa cada paquete, quitarlo, recuperarlo y actualizarlos.</summary>
public static partial class TexPackages
{
    /// <summary>Se produce al agregarse o quitarse paquetes, en cualquier hilo.</summary>
    public static event Action? Changed;

    /// <summary>Los paquetes de un LaTeX. Se puede leer sin permiso: no le cambia nada.</summary>
    /// <exception cref="IOException">Su gestor no contesta, o no lo tiene.</exception>
    public static Task<TexLibrary> ReadAsync(TexDistribution tex, CancellationToken token = default) => TexManager.For(tex).ReadAsync(token);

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
    public static async Task RemoveAsync(TexDistribution tex, string name, CancellationToken token = default)
    {
        if (!TexEngine.MayChange(tex))
        {
            return;
        }

        await ChangeAsync(tex, async manager =>
        {
            var installed = await manager.InstalledAsync(token).ConfigureAwait(false);
            if (installed.FirstOrDefault(p => p.Name == name) is not { } package)
            {
                return;
            }

            TexPackage[] all = [package, .. NeededBy(installed, name)];
            if (all.FirstOrDefault(p => p.IsBase) is { } needed)
            {
                throw new IOException($"LaTeX no compila sin {needed.Name}.");
            }

            string[] names = [.. all.Select(p => p.Name)];
            await manager.RemoveAsync(names).ConfigureAwait(false);
            var left = await manager.InstalledAsync(CancellationToken.None).ConfigureAwait(false);
            if (left.Any(p => p.Name == name))
            {
                throw new IOException($"No se pudo quitar {name}. Espera a que termine de compilar y vuelve a intentarlo.");
            }

            await manager.RememberRemovedAsync(left, names).ConfigureAwait(false);
        }, token).ConfigureAwait(false);
    }

    /// <summary>Pone al día todos los paquetes. Puede tardar varios minutos.</summary>
    /// <exception cref="IOException">No se pudo.</exception>
    public static Task UpdateAsync(TexDistribution tex, CancellationToken token = default) =>
        TexEngine.MayChange(tex) ? ChangeAsync(tex, manager => manager.UpdateAsync(), token) : Task.CompletedTask;

    /// <summary>Los que tienen ese texto en el nombre o en la descripción: primero el que se llama así y los que empiezan así.</summary>
    public static IEnumerable<TexPackage> Search(IEnumerable<TexPackage> packages, string text) =>
        packages.Select(p => (Package: p, Rank: Rank(p, text.Trim()))).Where(p => p.Rank < 4).OrderBy(p => p.Rank).Select(p => p.Package);

    private static int Rank(TexPackage package, string text) =>
        package.Name.Equals(text, StringComparison.OrdinalIgnoreCase) ? 0
        : package.Name.StartsWith(text, StringComparison.OrdinalIgnoreCase) ? 1
        : package.Name.Contains(text, StringComparison.OrdinalIgnoreCase) ? 2
        : package.Description.Contains(text, StringComparison.OrdinalIgnoreCase) ? 3 : 4;
}
