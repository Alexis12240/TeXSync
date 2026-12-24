using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>Recurso binario (imagen) con su tipo MIME. Los bytes se leen la primera vez que se piden.</summary>
public sealed class Resource
{
    private readonly Lazy<byte[]> _bytes;

    public Resource(string contentType, Func<byte[]> load)
    {
        ContentType = contentType;
        _bytes = new Lazy<byte[]>(load, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    private Resource(Resource original, Resource? vector) => (ContentType, _bytes, Vector, Page, Drawing) = (original.ContentType, original._bytes, vector, original.Page, original.Drawing);

    public Resource(string contentType, byte[] bytes) : this(contentType, () => bytes)
    {
    }

    /// <summary>Tipo MIME, por ejemplo <c>image/png</c>.</summary>
    public string ContentType { get; }

    public ReadOnlyMemory<byte> Bytes => _bytes.Value;

    /// <summary>Página que se muestra de un PDF de varias (<c>\includegraphics[page=3]</c>), empezando en 1.</summary>
    public int Page { get; init; } = 1;

    /// <summary>El código de LaTeX que dibuja esta imagen; <c>null</c> si no viene de ninguno.</summary>
    public LatexDrawing? Drawing { get; init; }

    /// <summary>
    /// El dibujo vectorial (SVG) del que esta imagen es una copia en píxeles, como los guarda Word: quien entiende el
    /// dibujo lo usa y los demás ven la copia.
    /// </summary>
    public Resource? Vector { get; }

    /// <summary>La misma imagen como copia en píxeles de <paramref name="vector"/>.</summary>
    public Resource WithVector(Resource? vector) => new(this, vector);
}

/// <summary>Recursos de un documento por identificador. El identificador es opaco: solo lo interpreta el formato.</summary>
public sealed class ResourceSet
{
    private readonly ImmutableDictionary<string, Resource> _resources;

    public ResourceSet(ImmutableDictionary<string, Resource> resources) => _resources = resources;

    public static ResourceSet Empty { get; } = new(ImmutableDictionary<string, Resource>.Empty);

    public IEnumerable<string> Ids => _resources.Keys;

    public int Count => _resources.Count;

    public Resource? Find(string id) => _resources.GetValueOrDefault(id);

    /// <summary>
    /// Añade un recurso nuevo (una imagen insertada) con un identificador libre y devuelve el conjunto nuevo.
    /// El identificador es <c>new/N.ext</c>: el formato lo reconoce como recurso sin parte de origen.
    /// </summary>
    public (ResourceSet Resources, string Id) Add(Resource resource, string extension)
    {
        var n = _resources.Count + 1;
        string id;
        while (_resources.ContainsKey(id = $"new/{n}.{extension.TrimStart('.')}"))
        {
            n++;
        }

        return (new ResourceSet(_resources.Add(id, resource)), id);
    }
}
