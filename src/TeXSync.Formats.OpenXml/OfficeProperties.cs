using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.OpenXml;

/// <summary>Las propiedades de un archivo de Office: el título, el autor, el asunto y las palabras clave de <c>docProps/core.xml</c>.</summary>
internal static class OfficeProperties
{
    private const string PartType = "application/vnd.openxmlformats-package.core-properties+xml";
    private const string Relationship = "http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties";
    private const string RootRelationships = "_rels/.rels";
    private const string ContentTypes = "[Content_Types].xml";
    private static readonly XNamespace Core = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";
    private static readonly XNamespace Dublin = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Relationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace Types = "http://schemas.openxmlformats.org/package/2006/content-types";

    public static DocumentInfo Read(byte[] package)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(package, writable: false), ZipArchiveMode.Read);
            return PartOf(zip) is { } part ? InfoOf(Load(part)) : DocumentInfo.Empty;
        }
        catch (XmlException)
        {
            return DocumentInfo.Empty; // Unas propiedades ilegibles no impiden abrir el documento.
        }
    }

    /// <summary>El paquete con esas propiedades; el mismo si ya las tenía.</summary>
    public static byte[] Write(byte[] package, DocumentInfo info)
    {
        if (Read(package) == info)
        {
            return package;
        }

        var output = new MemoryStream();
        output.Write(package);
        using (var zip = new ZipArchive(output, ZipArchiveMode.Update, leaveOpen: true))
        {
            var name = PartOf(zip)?.FullName;
            XElement core;
            try
            {
                core = name is null ? NewPart() : Load(zip.GetEntry(name)!);
            }
            catch (XmlException)
            {
                core = NewPart();
            }

            if (name is null)
            {
                name = "docProps/core.xml";
                var relationships = Load(zip.GetEntry(RootRelationships)!);
                var ids = relationships.Elements().Select(r => (string?)r.Attribute("Id")).ToHashSet();
                var id = Enumerable.Range(1, ids.Count + 1).Select(i => "rId" + i).First(i => !ids.Contains(i));
                relationships.Add(new XElement(Relationships + "Relationship", new XAttribute("Id", id), new XAttribute("Type", Relationship), new XAttribute("Target", name)));
                Replace(zip, RootRelationships, relationships);

                var types = Load(zip.GetEntry(ContentTypes)!);
                types.Add(new XElement(Types + "Override", new XAttribute("PartName", "/" + name), new XAttribute("ContentType", PartType)));
                Replace(zip, ContentTypes, types);
            }

            Set(core, Dublin + "title", info.Title);
            Set(core, Dublin + "subject", info.Subject);
            Set(core, Dublin + "creator", info.Author);
            Set(core, Core + "keywords", info.Keywords);
            Replace(zip, name, core);
        }

        return output.ToArray();
    }

    private static DocumentInfo InfoOf(XElement core)
    {
        string Text(XName name) => core.Element(name)?.Value.Trim() ?? string.Empty;
        return new DocumentInfo(Text(Dublin + "title"), Text(Dublin + "creator"), Text(Dublin + "subject"), Text(Core + "keywords"));
    }

    private static XElement NewPart() => new(Core + "coreProperties", new XAttribute(XNamespace.Xmlns + "cp", Core), new XAttribute(XNamespace.Xmlns + "dc", Dublin));

    private static void Set(XElement core, XName name, string value)
    {
        if (value.Length == 0)
        {
            core.Element(name)?.Remove();
        }
        else
        {
            core.SetElementValue(name, value);
        }
    }

    private static ZipArchiveEntry? PartOf(ZipArchive zip) =>
        zip.GetEntry(RootRelationships) is { } entry
        && Load(entry).Elements(Relationships + "Relationship").FirstOrDefault(r => (string?)r.Attribute("Type") == Relationship) is { } relation
        && (string?)relation.Attribute("Target") is { } target ? zip.GetEntry(target.TrimStart('/')) : null;

    private static XElement Load(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        return XElement.Load(stream);
    }

    private static void Replace(ZipArchive zip, string name, XElement content)
    {
        zip.GetEntry(name)?.Delete();
        using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        content.Save(stream, SaveOptions.DisableFormatting);
    }
}
