namespace TeXSync.Model;

/// <summary>
/// Una letra que va dentro del documento, entre sus recursos: el que lo guarda la incrusta en el archivo si su formato lo admite.
/// </summary>
/// <param name="Family">El nombre de la familia.</param>
public readonly record struct EmbeddedFont(string Family, bool Bold, bool Italic)
{
    public const string ContentType = "font/ttf";

    private const string Prefix = "font:";

    /// <summary>El identificador de su recurso.</summary>
    public static string IdOf(string family, bool bold, bool italic) => $"{Prefix}{(bold ? "b" : string.Empty)}{(italic ? "i" : string.Empty)}:{family}";

    /// <summary>La letra de un identificador; <c>null</c> si el recurso es otra cosa.</summary>
    public static EmbeddedFont? Of(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return id.StartsWith(Prefix, StringComparison.Ordinal) && id.IndexOf(':', Prefix.Length) is > 0 and var end
            ? new EmbeddedFont(id[(end + 1)..], id[Prefix.Length..end].Contains('b', StringComparison.Ordinal), id[Prefix.Length..end].Contains('i', StringComparison.Ordinal)) : null;
    }
}
