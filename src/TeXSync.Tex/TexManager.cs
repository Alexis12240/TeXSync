using System.Security.Cryptography;
using System.Text;

namespace TeXSync.Tex;

/// <summary>Lo que hay en un LaTeX.</summary>
/// <param name="Removed">Los que se quitaron desde TeXSync y siguen sin estar, el último primero.</param>
/// <param name="Available">Todos los que existen para él, con para qué sirven.</param>
/// <param name="Whole">Lo que ocupa, en bytes.</param>
/// <param name="Problem">Por qué no está la lista de todos, si no se pudo leer.</param>
public sealed record TexLibrary(IReadOnlyList<TexPackage> Installed, IReadOnlyList<string> Removed, IReadOnlyList<TexPackage> Available, long Whole, string? Problem = null)
{
    /// <summary>La lista de todos dice lo que ocupan; la que trae TinyTeX, no.</summary>
    public bool HasSizes { get; } = Available.Any(p => p.Size > 0);
}

/// <summary>El programa que lleva los paquetes de un LaTeX.</summary>
internal abstract class TexManager(TexDistribution tex)
{
    protected const string NoConnection = "Este paquete no está instalado y no se pudo descargar. Revisa la conexión y vuelve a compilar en un minuto.";

    protected TexDistribution Tex { get; } = tex;

    /// <summary>Los que se quitaron a mano. Los del LaTeX de TeXSync van con él y se borran con él; en los demás no se escribe nada propio.</summary>
    protected virtual string RemovedFile => Path.Combine(Notes, "quitados.txt");

    /// <summary>La carpeta de TeXSync con lo que recuerda de este LaTeX.</summary>
    protected string Notes => Path.Combine(Path.GetDirectoryName(TexEngine.Folder)!, "otros", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Tex.Id.ToUpperInvariant())))[..12]);

    public static TexManager For(TexDistribution tex) => tex.Kind == TexKind.MiKTeX ? new MiktexManager(tex) : new LiveManager(tex);

    /// <summary>Los paquetes instalados.</summary>
    public abstract Task<IReadOnlyList<TexPackage>> InstalledAsync(CancellationToken token);

    public abstract Task<TexLibrary> ReadAsync(CancellationToken token);

    /// <summary>Los paquetes que traen esos archivos.</summary>
    /// <exception cref="IOException">No se pudo saber.</exception>
    public abstract Task<IReadOnlyList<string>> WithAsync(IEnumerable<string> files, CancellationToken token);

    /// <summary>No se puede cancelar: a la mitad dejaría LaTeX estropeado, y quien escribe cancela a cada momento.</summary>
    public abstract Task InstallAsync(IReadOnlyCollection<string> names);

    public abstract Task RemoveAsync(IReadOnlyCollection<string> names);

    /// <summary>Pone al día todos los paquetes y el propio gestor.</summary>
    public abstract Task UpdateAsync();

    /// <summary>Después de los cambios que se piden a mano.</summary>
    public virtual void Tidy()
    {
    }

    public IReadOnlyList<string> Removed(IEnumerable<TexPackage> installed)
    {
        if (!File.Exists(RemovedFile))
        {
            return [];
        }

        var have = installed.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        return [.. File.ReadAllLines(RemovedFile).Where(n => TexPackages.IsName(n) && !have.Contains(n)).Reverse()];
    }

    public async Task RememberRemovedAsync(IEnumerable<TexPackage> installed, IReadOnlyCollection<string> names)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RemovedFile)!);
            await File.WriteAllLinesAsync(RemovedFile, Removed(installed).Reverse().Except(names).Concat(names), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Ya están quitados: solo no saldrán entre los que se pueden recuperar.
        }
    }

    /// <summary>Borra lo que sobra al terminar un trabajo. Si no se puede, o no estaba, el trabajo salió bien igual.</summary>
    internal static void Discard(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Solo ocupa espacio: se borrará la próxima vez.
        }
    }
}
