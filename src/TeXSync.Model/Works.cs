using System.Collections.Immutable;
using System.Globalization;

namespace TeXSync.Model;

/// <summary>Clase de obra citada, la que decide qué datos lleva su entrada en la bibliografía.</summary>
public enum WorkType
{
    Article,
    Book,

    /// <summary>Capítulo o parte de un libro con editores.</summary>
    Chapter,

    /// <summary>Artículo en las actas de un congreso.</summary>
    Conference,
    Thesis,
    Report,
    Web,
    Other,
}

/// <summary>Nombre de una persona: apellidos y nombre de pila; una institución va entera en <see cref="Family"/>.</summary>
public readonly record struct PersonName(string Family, string Given = "")
{
    /// <summary>Iniciales del nombre de pila: «Ana María» da «A. M.».</summary>
    public string Initials(string separator = " ", bool dots = true) => string.Join(separator, Given
        .Split([' ', '.', '\u00A0'], StringSplitOptions.RemoveEmptyEntries)
        .Select(part => string.Join("-", part.Split('-', StringSplitOptions.RemoveEmptyEntries).Select(p => char.ToUpper(p[0], CultureInfo.InvariantCulture) + (dots ? "." : string.Empty)))));

    /// <summary>Lee «Apellido, Nombre» o «Nombre Apellido»; con llaves, una institución (<c>{Banco Mundial}</c>).</summary>
    public static PersonName Parse(string name)
    {
        name = name.Trim();
        if (name.StartsWith('{') && name.EndsWith('}'))
        {
            return new PersonName(name[1..^1].Trim());
        }

        var comma = name.IndexOf(',', StringComparison.Ordinal);
        if (comma >= 0)
        {
            return new PersonName(name[..comma].Trim(), name[(comma + 1)..].Trim().TrimStart(',').Trim());
        }

        var space = name.LastIndexOf(' ');
        return space < 0 ? new PersonName(name) : new PersonName(name[(space + 1)..], name[..space].Trim());
    }
}

/// <summary>
/// Una obra que se cita: libro, artículo, página web... Es la fuente de las citas y de la bibliografía, sea cual sea el
/// estilo. Los campos que el modelo no usa se conservan en <see cref="Extra"/>, con el nombre que les dio su formato.
/// </summary>
/// <param name="Key">Clave con que se cita (<c>perez2010</c>).</param>
public sealed record Work(string Key, WorkType Type)
{
    public ImmutableArray<PersonName> Authors { get; init; } = [];

    public ImmutableArray<PersonName> Editors { get; init; } = [];

    public string? Title { get; init; }

    /// <summary>Donde se publicó: la revista, el libro de un capítulo, las actas o el sitio web.</summary>
    public string? Container { get; init; }

    /// <summary>Año, o «s. f.» si no se sabe; puede llevar letra (<c>2010a</c>).</summary>
    public string? Year { get; init; }

    public string? Volume { get; init; }

    public string? Issue { get; init; }

    /// <summary>Páginas: <c>12-34</c>.</summary>
    public string? Pages { get; init; }

    /// <summary>Editorial, universidad o institución.</summary>
    public string? Publisher { get; init; }

    public string? Place { get; init; }

    public string? Edition { get; init; }

    public string? Doi { get; init; }

    public string? Url { get; init; }

    /// <summary>Fecha en que se consultó una página web, ISO 8601.</summary>
    public string? Accessed { get; init; }

    public ImmutableDictionary<string, string> Extra { get; init; } = ImmutableDictionary<string, string>.Empty;

    /// <summary>Quien firma: los autores o, sin ellos, los editores.</summary>
    public ImmutableArray<PersonName> Creators => Authors.IsEmpty ? Editors : Authors;

    public bool Equals(Work? other) =>
        other is not null && Key == other.Key && Type == other.Type && Authors.SequenceEqual(other.Authors) && Editors.SequenceEqual(other.Editors)
        && (Title, Container, Year, Volume, Issue, Pages, Publisher, Place, Edition, Doi, Url, Accessed)
        == (other.Title, other.Container, other.Year, other.Volume, other.Issue, other.Pages, other.Publisher, other.Place, other.Edition, other.Doi, other.Url, other.Accessed)
        && Extra.Count == other.Extra.Count && Extra.All(e => other.Extra.TryGetValue(e.Key, out var value) && value == e.Value);

    public override int GetHashCode() => HashCode.Combine(Key, Type, Title, Year);
}
