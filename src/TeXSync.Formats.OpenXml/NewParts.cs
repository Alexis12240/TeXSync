using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using TeXSync.Model;

namespace TeXSync.Formats.OpenXml;

/// <summary>
/// Partes nuevas que cuelgan de la parte principal: imágenes que el documento usa sin tener relación
/// (insertadas o copiadas) y partes que no existían (<c>numbering.xml</c> al crear la primera lista). Asigna
/// sus relaciones y nombres, y al final completa las relaciones y los tipos de contenido añadiendo solo las
/// entradas que faltan.
/// </summary>
internal sealed class NewParts
{
    private const string ImageRelationship = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image";
    private const string LinkRelationship = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink";
    private const string RelationshipsNamespace = "http://schemas.openxmlformats.org/package/2006/relationships";

    private static readonly XmlReaderSettings Settings = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };

    private readonly Dictionary<string, string> _byTarget = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _ids = new(StringComparer.Ordinal);
    private readonly HashSet<string> _entries;
    private readonly string _folder;
    private readonly List<(string Id, string Part, Resource Resource)> _added = [];
    private readonly List<(string Id, string Type, string Part, string ContentType, byte[] Content)> _parts = [];

    /// <summary>Partes que cuelgan de una parte nueva (la hoja de datos de un gráfico), con la parte de la que cuelgan.</summary>
    private readonly List<(string Owner, string Type, string Part, string ContentType, byte[] Content)> _children = [];

    private NewParts(string mainPart, HashSet<string> entries)
    {
        _entries = entries;
        _folder = Path.GetDirectoryName(mainPart)?.Replace('\\', '/') ?? string.Empty;
        RelationshipsPart = (_folder.Length == 0 ? string.Empty : _folder + "/") + "_rels/" + Path.GetFileName(mainPart) + ".rels";
    }

    /// <summary>Parte de relaciones de la parte principal (<c>word/_rels/document.xml.rels</c>).</summary>
    public string RelationshipsPart { get; }

    /// <summary>Relaciones de la parte de la que se copió esta.</summary>
    private string? _copied;

    public bool IsEmpty => _copied is null && _added.Count == 0 && _parts.Count == 0 && _links.Count == 0 && _shared.Count == 0;

    /// <summary>Vínculos nuevos: su dirección y su relación.</summary>
    private readonly Dictionary<string, string> _links = new(StringComparer.Ordinal);

    /// <summary>Relación externa hacia una dirección.</summary>
    public string LinkFor(string address)
    {
        if (!_links.TryGetValue(address, out var id))
        {
            _links[address] = id = NewId();
        }

        return id;
    }

    /// <summary>Relaciones nuevas hacia partes que ya existen: su tipo y su identificador.</summary>
    private readonly Dictionary<(string Type, string Part), string> _shared = [];

    /// <summary>Partes que ya existían a las que lleva una relación nueva.</summary>
    public IEnumerable<string> Related => _shared.Keys.Select(k => k.Part);

    /// <summary>Relación con una parte que ya está en el paquete o que añade otro.</summary>
    public string Relate(string relationshipType, string part)
    {
        if (!_shared.TryGetValue((relationshipType, part), out var id))
        {
            _shared[(relationshipType, part)] = id = NewId();
        }

        return id;
    }

    private string NewId()
    {
        string id;
        var n = 1;
        while (!_ids.Add(id = $"rIdTs{n}"))
        {
            n++;
        }

        return id;
    }

    /// <summary>
    /// Añade una parte nueva junto a la principal (por ejemplo <c>numbering.xml</c>), con su relación y su tipo
    /// de contenido. Si el nombre ya existe, se numera.
    /// </summary>
    /// <returns>Identificador de la relación y nombre de la parte; su contenido puede fijarse después con <see cref="SetContent"/>.</returns>
    public (string Id, string Part) AddPart(string relationshipType, string fileName, string contentType, byte[] content)
    {
        var folder = _folder.Length == 0 ? string.Empty : _folder + "/";
        var (stem, extension) = (Path.GetFileNameWithoutExtension(fileName), Path.GetExtension(fileName));
        var part = folder + fileName;
        for (var n = 1; _entries.Contains(part); n++)
        {
            part = $"{folder}{stem}{n}{extension}";
        }

        var id = NewId();
        _entries.Add(part);
        _parts.Add((id, relationshipType, part, contentType, content));
        return (id, part);
    }

    /// <summary>
    /// Añade una parte nueva en una carpeta junto a la principal (<c>charts/chart.xml</c>) con las suyas propias (su
    /// hoja de datos): las relaciones de la nueva hacia ellas son <c>rId1</c>, <c>rId2</c>..., en su orden. Los nombres
    /// que ya existen se numeran.
    /// </summary>
    public (string Id, string Part) AddPart(string relationshipType, string path, string contentType, byte[] content,
        IReadOnlyList<(string Type, string Path, string ContentType, byte[] Content)> children)
    {
        ArgumentNullException.ThrowIfNull(children);
        var part = Unique(path);
        var id = NewId();
        _parts.Add((id, relationshipType, part, contentType, content));
        foreach (var (type, childPath, childType, bytes) in children)
        {
            _children.Add((part, type, Unique(childPath), childType, bytes));
        }

        return (id, part);
    }

    /// <summary>Nombre libre para una parte en <paramref name="path"/>, relativo a la carpeta de la principal: con un número si hace falta.</summary>
    private string Unique(string path)
    {
        var folder = _folder.Length == 0 ? string.Empty : _folder + "/";
        var directory = Path.GetDirectoryName(path)?.Replace('\\', '/') is { Length: > 0 } inner ? inner + "/" : string.Empty;
        var (stem, extension) = (Path.GetFileNameWithoutExtension(path), Path.GetExtension(path));
        var part = folder + directory + stem + extension;
        for (var n = 1; _entries.Contains(part); n++)
        {
            part = $"{folder}{directory}{stem}{n}{extension}";
        }

        _entries.Add(part);
        return part;
    }

    /// <summary>Contenido de una parte añadida con <see cref="AddPart"/>.</summary>
    public void SetContent(string part, byte[] content)
    {
        var index = _parts.FindIndex(p => p.Part == part);
        _parts[index] = _parts[index] with { Content = content };
    }

    /// <summary>
    /// Partes nuevas de <paramref name="mainPart"/>. Las de varias partes del mismo paquete (el documento y sus
    /// encabezados) comparten <paramref name="entries"/> para no repetir nombres.
    /// </summary>
    public static NewParts Read(ZipArchive zip, string mainPart, HashSet<string>? entries = null)
    {
        var media = new NewParts(mainPart, entries ?? [.. zip.Entries.Select(e => e.FullName)]);
        if (PackageIndex.Entry(zip, media.RelationshipsPart) is { } entry)
        {
            using var reader = XmlReader.Create(entry.Open(), Settings);
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Relationship" && reader.GetAttribute("Id") is { } id)
                {
                    media._ids.Add(id);
                    if (reader.GetAttribute("TargetMode") is not "External" && reader.GetAttribute("Type") == ImageRelationship
                        && reader.GetAttribute("Target") is { } target)
                    {
                        media._byTarget.TryAdd(media.Resolve(target), id);
                    }
                }
            }
        }

        return media;
    }

    /// <summary>
    /// Partes de una parte nueva que copia a otra de su misma carpeta (el encabezado de una sección que se desvincula):
    /// empieza con las mismas relaciones.
    /// </summary>
    public static NewParts Copy(ZipArchive zip, string original, string part, HashSet<string> entries)
    {
        var from = Read(zip, original, entries);
        var copy = new NewParts(part, entries);
        copy._ids.UnionWith(from._ids);
        foreach (var (target, id) in from._byTarget)
        {
            copy._byTarget[target] = id;
        }

        copy._copied = PackageIndex.Entry(zip, from.RelationshipsPart) is { } entry ? PackageIndex.ReadText(zip, entry) : null;
        return copy;
    }

    /// <summary>Relación de imagen hacia un recurso: la existente si ya es una parte del paquete o una nueva.</summary>
    public string RelationshipFor(string resourceId, Resource resource)
    {
        if (_byTarget.TryGetValue(resourceId, out var id))
        {
            return id;
        }

        var extension = Extension(resourceId, resource.ContentType);
        var n = 1;
        string part;
        while (_entries.Contains(part = $"{(_folder.Length == 0 ? string.Empty : _folder + "/")}media/texsync{n}.{extension}"))
        {
            n++;
        }

        id = NewId();
        _entries.Add(part);
        _byTarget[resourceId] = id;
        _added.Add((id, part, resource));
        return id;
    }

    /// <summary>Escribe las partes de las imágenes nuevas.</summary>
    public void WriteParts(ZipArchive zip)
    {
        foreach (var (_, part, resource) in _added)
        {
            using var stream = zip.CreateEntry(part, CompressionLevel.NoCompression).Open();
            stream.Write(resource.Bytes.Span);
        }

        foreach (var (_, _, part, _, content) in _parts)
        {
            using var stream = zip.CreateEntry(part, CompressionLevel.Optimal).Open();
            stream.Write(content);
        }

        foreach (var (_, _, part, _, content) in _children)
        {
            using var stream = zip.CreateEntry(part, CompressionLevel.NoCompression).Open();
            stream.Write(content);
        }

        // Las relaciones de cada parte nueva con las suyas: rId1, rId2..., en su orden.
        foreach (var owner in _children.Select(c => c.Owner).Distinct(StringComparer.Ordinal))
        {
            var relationships = new StringBuilder($"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n<Relationships xmlns=\"{RelationshipsNamespace}\">");
            var n = 0;
            foreach (var (_, type, part, _, _) in _children.Where(c => c.Owner == owner))
            {
                relationships.Append(CultureInfo.InvariantCulture, $"<Relationship Id=\"rId{++n}\" Type=\"{type}\" Target=\"/{Escape.Attribute(part)}\"/>");
            }

            var folder = Path.GetDirectoryName(owner)?.Replace('\\', '/') is { Length: > 0 } inner ? inner + "/" : string.Empty;
            using var stream = zip.CreateEntry($"{folder}_rels/{Path.GetFileName(owner)}.rels", CompressionLevel.Optimal).Open();
            stream.Write(Encoding.UTF8.GetBytes(relationships.Append("</Relationships>").ToString()));
        }
    }

    /// <summary>Relaciones con las nuevas añadidas antes del cierre (o un archivo de relaciones nuevo).</summary>
    public string Relationships(string? original)
    {
        original ??= _copied;
        var added = new StringBuilder();
        foreach (var (id, part, _) in _added)
        {
            var target = Target(part);
            added.Append(CultureInfo.InvariantCulture, $"<Relationship Id=\"{id}\" Type=\"{ImageRelationship}\" Target=\"{Escape.Attribute(target)}\"/>");
        }

        foreach (var (id, type, part, _, _) in _parts)
        {
            added.Append(CultureInfo.InvariantCulture, $"<Relationship Id=\"{id}\" Type=\"{type}\" Target=\"{Escape.Attribute(Target(part))}\"/>");
        }

        foreach (var ((type, part), id) in _shared)
        {
            added.Append(CultureInfo.InvariantCulture, $"<Relationship Id=\"{id}\" Type=\"{type}\" Target=\"{Escape.Attribute(Target(part))}\"/>");
        }

        foreach (var (address, id) in _links)
        {
            added.Append(CultureInfo.InvariantCulture, $"<Relationship Id=\"{id}\" Type=\"{LinkRelationship}\" Target=\"{Escape.Attribute(Address(address))}\" TargetMode=\"External\"/>");
        }

        if (original is null)
        {
            return $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n<Relationships xmlns=\"{RelationshipsNamespace}\">{added}</Relationships>";
        }

        var close = original.LastIndexOf("</", StringComparison.Ordinal);
        return close < 0 ? original : original.Insert(close, added.ToString());
    }

    /// <summary>La dirección como URI válida: Word no abre un paquete con una que no lo sea.</summary>
    private static string Address(string address) =>
        Uri.TryCreate(address, UriKind.RelativeOrAbsolute, out var uri) && Uri.IsWellFormedUriString(address, UriKind.RelativeOrAbsolute) ? uri.OriginalString
            : Uri.EscapeDataString(address).Replace("%3A", ":", StringComparison.Ordinal).Replace("%2F", "/", StringComparison.Ordinal).Replace("%25", "%", StringComparison.Ordinal)
                .Replace("%3F", "?", StringComparison.Ordinal).Replace("%3D", "=", StringComparison.Ordinal).Replace("%26", "&", StringComparison.Ordinal).Replace("%40", "@", StringComparison.Ordinal);

    /// <summary>Tipos de contenido con un <c>Default</c> para cada extensión nueva que no lo tuviera.</summary>
    public string ContentTypes(string original)
    {
        var added = new StringBuilder();
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var reader = XmlReader.Create(new StringReader(original), Settings))
        {
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Default" && reader.GetAttribute("Extension") is { } extension)
                {
                    known.Add(extension);
                }
            }
        }

        foreach (var (_, part, resource) in _added)
        {
            var extension = Path.GetExtension(part).TrimStart('.');
            if (known.Add(extension))
            {
                added.Append(CultureInfo.InvariantCulture, $"<Default Extension=\"{extension}\" ContentType=\"{Escape.Attribute(resource.ContentType)}\"/>");
            }
        }

        foreach (var (_, _, part, contentType, _) in _parts.Select(p => (p.Id, p.Type, p.Part, p.ContentType, p.Content)).Concat(_children))
        {
            added.Append(CultureInfo.InvariantCulture, $"<Override PartName=\"/{Escape.Attribute(part)}\" ContentType=\"{Escape.Attribute(contentType)}\"/>");
        }

        var close = original.LastIndexOf("</", StringComparison.Ordinal);
        return close < 0 || added.Length == 0 ? original : original.Insert(close, added.ToString());
    }

    /// <summary>Destino de una relación desde la parte principal: relativo a su carpeta o absoluto.</summary>
    private string Target(string part) => _folder.Length > 0 && part.StartsWith(_folder + "/", StringComparison.Ordinal) ? part[(_folder.Length + 1)..] : "/" + part;

    private static string Extension(string resourceId, string contentType)
    {
        var extension = Path.GetExtension(resourceId).TrimStart('.').ToLowerInvariant();
        if ((extension is "png" or "jpg" or "jpeg" or "gif" or "bmp" or "tif" or "tiff" or "emf" or "wmf" or "svg")
            && (extension == "svg") == (contentType == "image/svg+xml"))
        {
            return extension;
        }

        return contentType switch
        {
            "image/jpeg" => "jpeg",
            "image/gif" => "gif",
            "image/bmp" => "bmp",
            "image/tiff" => "tiff",
            "image/svg+xml" => "svg",
            "image/x-emf" or "image/emf" => "emf",
            "image/x-wmf" or "image/wmf" => "wmf",
            _ => "png",
        };
    }

    private string Resolve(string target)
    {
        var resolved = new Uri(new Uri("http://package/" + (_folder.Length == 0 ? string.Empty : _folder + "/")), target.Replace('\\', '/'));
        return Uri.UnescapeDataString(resolved.AbsolutePath.TrimStart('/'));
    }
}
