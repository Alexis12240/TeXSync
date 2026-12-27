using TeXSync.Distribution;
using TeXSync.Tex;

namespace TeXSync.App;

/// <summary>
/// Qué LaTeX usa cada documento y cuáles puede cambiar TeXSync, en los ajustes de este equipo. No va dentro del documento: en
/// otro equipo puede no haber el mismo.
/// </summary>
internal static class TexSettings
{
    /// <summary>Separa los elementos de una lista, y la ruta de su valor: Windows no los deja en el nombre de un archivo.</summary>
    private const char Next = '|', Is = '>';

    /// <summary>Con más, se olvidan los más viejos.</summary>
    private const int MostDocuments = 200;

    /// <summary>Lleva lo guardado a donde se usa, ahora y con cada cambio.</summary>
    public static void Start()
    {
        Connection.Choice = Settings.Addresses;
        TexEngine.Choices = Read();
        Settings.Changed += key =>
        {
            if (key is nameof(Settings.Latex) or nameof(Settings.LatexOfDocuments) or nameof(Settings.LatexAllowed))
            {
                TexEngine.Choices = Read();
            }
            else if (key == nameof(Settings.Addresses))
            {
                Connection.Choice = Settings.Addresses;
            }
        };
    }

    /// <summary>El elegido para un documento; vacío si usa el general.</summary>
    public static string Of(string path) => Documents().GetValueOrDefault(path, string.Empty);

    /// <summary>Elige el de un documento; vacío, vuelve al general.</summary>
    public static void Choose(string path, string id)
    {
        var others = Documents().Where(d => !d.Key.Equals(path, StringComparison.OrdinalIgnoreCase)).Select(d => (d.Key, d.Value));
        Settings.LatexOfDocuments = string.Join(Next, (id.Length > 0 ? others.Append((path, id)) : others).TakeLast(MostDocuments).Select(d => $"{d.Item1}{Is}{d.Item2}"));
    }

    /// <summary>El documento se guardó con otro nombre: sigue con su LaTeX.</summary>
    public static void Follow(string from, string to)
    {
        if (Of(from) is { Length: > 0 } id)
        {
            Choose(to, id);
        }
    }

    /// <summary>Deja, o no, que TeXSync le agregue y le quite paquetes.</summary>
    public static void Allow(TexDistribution tex, bool allowed)
    {
        var others = Allowed().Where(i => i != tex.Id);
        Settings.LatexAllowed = string.Join(Next, allowed ? others.Append(tex.Id) : others);
    }

    internal static TexChoices Read() => new(Settings.Latex, Documents(), Allowed().ToHashSet(StringComparer.Ordinal));

    private static string[] Allowed() => Settings.LatexAllowed.Split(Next, StringSplitOptions.RemoveEmptyEntries);

    private static Dictionary<string, string> Documents()
    {
        var documents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parts in Settings.LatexOfDocuments.Split(Next, StringSplitOptions.RemoveEmptyEntries).Select(d => d.Split(Is)).Where(d => d.Length == 2))
        {
            documents[parts[0]] = parts[1];
        }

        return documents;
    }
}
