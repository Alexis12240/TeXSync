using System.Collections.Immutable;
using System.IO.Compression;
using System.Text;
using System.Xml;
using TeXSync.Model;

namespace TeXSync.Formats.OpenXml;

/// <summary>
/// Índice ligero del paquete: parte principal, sus relaciones y los tipos de contenido.
/// Se lee con <see cref="XmlReader"/>; no abre el documento con el DOM del SDK.
/// </summary>
internal sealed class PackageIndex
{
    private static readonly XmlReaderSettings Settings = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };

    private readonly Dictionary<string, (string Type, string Target)> _relationships = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _links = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _defaults = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _overrides = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Recursos del documento que se está leyendo.</summary>
    private ImmutableDictionary<string, Resource>.Builder? _resources;

    /// <summary>El paquete entero, para leer al pedirlas las partes que no se leen al abrirlo (los gráficos).</summary>
    private byte[]? _package;

    private readonly Dictionary<string, TeXSync.Model.Chart?> _charts = new(StringComparer.Ordinal);

    internal PackageIndex(string mainPart) => MainPart = mainPart;

    public string MainPart { get; }

    /// <summary>Colores del tema del documento, para las formas.</summary>
    public ImmutableDictionary<string, string> Theme { get; set; } = ImmutableDictionary<string, string>.Empty;

    /// <summary>Estilos de formato de ese tema: los rellenos, líneas y efectos a los que apunta el estilo de una forma.</summary>
    public DrawingStyles Styles { get; set; } = new(null);

    /// <summary>Letra de los títulos y la del cuerpo según el tema del documento.</summary>
    public (string? Major, string? Minor) ThemeFonts { get; set; }

    public static PackageIndex Read(ZipArchive zip)
    {
        var index = new PackageIndex(FindMainPart(zip));
        index.ReadRelationships(zip);
        index.ReadContentTypes(zip);
        return index;
    }

    /// <summary>Índice de otra parte del paquete (un encabezado o un pie), con sus propias relaciones.</summary>
    public static PackageIndex ForPart(ZipArchive zip, string part)
    {
        var index = new PackageIndex(part);
        index.ReadRelationships(zip);
        index.ReadContentTypes(zip);
        return index;
    }

    /// <summary>Parte a la que apunta una relación interna de esta parte.</summary>
    public string? Target(string relationshipId) =>
        _relationships.TryGetValue(relationshipId, out var relationship) ? relationship.Target : null;

    /// <summary>Dirección a la que apunta una relación externa (un vínculo).</summary>
    public string? Link(string relationshipId) => _links.GetValueOrDefault(relationshipId);

    /// <summary>Tipo de una relación interna.</summary>
    public string? TypeOf(string relationshipId) => _relationships.TryGetValue(relationshipId, out var relationship) ? relationship.Type : null;

    /// <summary>Todas las relaciones internas: su identificador, su tipo y la parte a la que llevan.</summary>
    public IEnumerable<(string Id, string Type, string Target)> Relationships => _relationships.Select(r => (r.Key, r.Value.Type, r.Value.Target));

    /// <summary>Tipo de contenido declarado de una parte del paquete.</summary>
    public string ContentTypeOf(string part) => ContentType(part);

    /// <summary>
    /// Imagen a la que apunta <c>a:blip</c>. Si lleva al lado su dibujo en SVG (<c>asvg:svgBlip</c>), el recurso lo recuerda.
    /// </summary>
    public string? Picture(string relationshipId, string? vectorId)
    {
        var target = Target(relationshipId);
        if (target is not null && vectorId is not null && Target(vectorId) is { } vector
            && _resources?.GetValueOrDefault(target) is { Vector: null } picture && _resources.GetValueOrDefault(vector) is { } drawing && picture != drawing)
        {
            _resources[target] = picture.WithVector(drawing);
        }

        return target;
    }

    /// <summary>Primera parte relacionada cuyo tipo de relación termina en <paramref name="typeSuffix"/> (p. ej. <c>/styles</c>).</summary>
    public string? PartOfType(string typeSuffix) =>
        _relationships.Values.FirstOrDefault(r => r.Type.EndsWith(typeSuffix, StringComparison.Ordinal)).Target;

    /// <summary>Todas las partes relacionadas cuyo tipo de relación termina en <paramref name="typeSuffix"/>.</summary>
    public IEnumerable<string> PartsOfType(string typeSuffix) =>
        _relationships.Values.Where(r => r.Type.EndsWith(typeSuffix, StringComparison.Ordinal)).Select(r => r.Target);

    /// <summary>Añade las imágenes de esta parte como recursos del modelo, con los bytes leídos al pedirlos.</summary>
    public void AddImages(byte[] package, ZipArchive zip, ImmutableDictionary<string, Resource>.Builder resources)
    {
        _resources = resources;
        _package = package;
        foreach (var (type, target) in _relationships.Values)
        {
            if (!type.EndsWith("/image", StringComparison.Ordinal) || resources.ContainsKey(target) || Entry(zip, target) is null)
            {
                continue;
            }

            resources[target] = new Resource(ContentType(target), () => ReadBytes(package, target));
        }
    }

    /// <summary>Datos del gráfico al que apunta una relación (<c>c:chart/@r:id</c>); <c>null</c> si no es un gráfico legible.</summary>
    public TeXSync.Model.Chart? Chart(string relationshipId)
    {
        if (!_charts.TryGetValue(relationshipId, out var chart))
        {
            _charts[relationshipId] = chart = _package is { } package && _relationships.TryGetValue(relationshipId, out var relationship)
                && (relationship.Type.EndsWith("/chart", StringComparison.Ordinal) || relationship.Type == ExtendedCharts.Relationship) && ReadBytes(package, relationship.Target) is { Length: > 0 } bytes
                ? Read(bytes, relationship.Target.StartsWith("ppt/", StringComparison.Ordinal))
                : null;
        }

        return chart;

        // Los de 2016 a veces cuelgan de la misma relación que los de siempre: los distingue su contenido.
        TeXSync.Model.Chart? Read(byte[] part, bool slide) => Charts.Read(part, Theme, Styles, slide) ?? ExtendedCharts.Read(part, Theme, Styles, slide);
    }

    /// <summary>
    /// Los datos y el dibujo de un SmartArt a partir de la relación de sus datos (<c>dgm:relIds/@r:dm</c>): los datos
    /// dicen en <c>dsp:dataModelExt/@relId</c> qué relación de esta parte lleva al dibujo. <c>null</c> si no lo hay.
    /// </summary>
    public (byte[] Data, byte[] Drawing)? DiagramParts(string dataRelationshipId)
    {
        if (_package is not { } package || !_relationships.TryGetValue(dataRelationshipId, out var data)
            || ReadBytes(package, data.Target) is not { Length: > 0 } bytes)
        {
            return null;
        }

        var model = Encoding.UTF8.GetString(bytes);
        var at = model.IndexOf("dataModelExt", StringComparison.Ordinal);
        var match = at < 0 ? null : System.Text.RegularExpressions.Regex.Match(model[at..], "relId=\"([^\"]+)\"");
        return match is { Success: true } && _relationships.TryGetValue(match.Groups[1].Value, out var drawing) && ReadBytes(package, drawing.Target) is { Length: > 0 } part
            ? (bytes, part)
            : null;
    }

    public static ZipArchiveEntry? Entry(ZipArchive zip, string part) =>
        zip.GetEntry(part) ?? zip.Entries.FirstOrDefault(e => e.FullName.Equals(part, StringComparison.OrdinalIgnoreCase));

    public static byte[] ReadBytes(ZipArchive zip, ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static byte[] ReadBytes(byte[] package, string part)
    {
        using var zip = new ZipArchive(new MemoryStream(package, writable: false), ZipArchiveMode.Read);
        return Entry(zip, part) is { } entry ? ReadBytes(zip, entry) : [];
    }

    public static string ReadText(ZipArchive zip, ZipArchiveEntry entry)
    {
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private string ContentType(string part)
    {
        if (_overrides.TryGetValue("/" + part, out var type))
        {
            return type;
        }

        var extension = Path.GetExtension(part).TrimStart('.');
        return _defaults.TryGetValue(extension, out type) ? type : "application/octet-stream";
    }

    private void ReadRelationships(ZipArchive zip)
    {
        var folder = Path.GetDirectoryName(MainPart)?.Replace('\\', '/') ?? string.Empty;
        var relsPart = (folder.Length == 0 ? string.Empty : folder + "/") + "_rels/" + Path.GetFileName(MainPart) + ".rels";
        if (Entry(zip, relsPart) is not { } entry)
        {
            return;
        }

        using var reader = XmlReader.Create(entry.Open(), Settings);
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "Relationship")
            {
                continue;
            }

            if (reader.GetAttribute("TargetMode") is "External")
            {
                if (reader.GetAttribute("Id") is { } external && reader.GetAttribute("Target") is { } address)
                {
                    _links[external] = address;
                }

                continue;
            }

            if (reader.GetAttribute("Id") is { } id && reader.GetAttribute("Type") is { } type && reader.GetAttribute("Target") is { } target)
            {
                _relationships[id] = (type, Resolve(MainPart, target));
            }
        }
    }

    private void ReadContentTypes(ZipArchive zip)
    {
        if (Entry(zip, "[Content_Types].xml") is not { } entry)
        {
            return;
        }

        using var reader = XmlReader.Create(entry.Open(), Settings);
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element)
            {
                continue;
            }

            if (reader.LocalName == "Default" && reader.GetAttribute("Extension") is { } extension && reader.GetAttribute("ContentType") is { } type)
            {
                _defaults[extension] = type;
            }
            else if (reader.LocalName == "Override" && reader.GetAttribute("PartName") is { } part && reader.GetAttribute("ContentType") is { } partType)
            {
                _overrides[Uri.UnescapeDataString(part)] = partType;
            }
        }
    }

    /// <summary>Resuelve el destino de una relación respecto a la parte de origen (admite <c>../</c> y rutas absolutas).</summary>
    private static string Resolve(string sourcePart, string target)
    {
        var baseUri = new Uri("http://package/" + sourcePart);
        var resolved = new Uri(baseUri, target.Replace('\\', '/'));
        return Uri.UnescapeDataString(resolved.AbsolutePath.TrimStart('/'));
    }

    private static string FindMainPart(ZipArchive zip)
    {
        var rels = zip.GetEntry("_rels/.rels") ?? throw new InvalidDataException("No es un paquete Office: falta _rels/.rels.");
        using var stream = rels.Open();
        using var reader = XmlReader.Create(stream, Settings);
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Relationship")
            {
                var type = reader.GetAttribute("Type");
                if (type is OfficeNames.OfficeDocumentRelationship or OfficeNames.StrictOfficeDocumentRelationship)
                {
                    var target = reader.GetAttribute("Target") ?? throw new InvalidDataException("Relación sin destino.");
                    return Uri.UnescapeDataString(target.TrimStart('/'));
                }
            }
        }

        throw new InvalidDataException("El paquete no tiene documento principal.");
    }
}
