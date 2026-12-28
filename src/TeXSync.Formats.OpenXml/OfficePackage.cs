using System.IO.Compression;
using System.Xml.Linq;

namespace TeXSync.Formats.OpenXml;

/// <summary>
/// Lo que distingue a un documento de Office de una plantilla o de uno con macros: el tipo de su parte principal y las partes
/// del proyecto de Visual Basic. Sirve para guardar una plantilla como documento y para decir por qué un archivo no se abre.
/// </summary>
internal static class OfficePackage
{
    private const string ContentTypes = "[Content_Types].xml";
    private const string Main = ".main+xml";
    private static readonly XNamespace Types = "http://schemas.openxmlformats.org/package/2006/content-types";

    private static ReadOnlySpan<byte> CompoundFile => [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    /// <summary>El tipo de la parte principal de cada familia, sin macros y con ellas.</summary>
    private static readonly (string Family, string Plain, string Macros)[] Mains =
    [
        ("word", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml", "application/vnd.ms-word.document.macroEnabled.main+xml"),
        ("presentation", "application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml", "application/vnd.ms-powerpoint.presentation.macroEnabled.main+xml"),
        ("sheet", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml", "application/vnd.ms-excel.sheet.macroEnabled.main+xml"),
    ];

    /// <summary>
    /// Comprueba que el archivo es de Word (o de PowerPoint) y se puede abrir.
    /// </summary>
    /// <exception cref="InvalidDataException">No lo es: el mensaje dice por qué a quien lo abre.</exception>
    public static void Check(byte[] content, bool presentation)
    {
        var (app, other, extension) = presentation ? ("PowerPoint", "Word", ".pptx") : ("Word", "PowerPoint", ".docx");
        if (content.Length == 0)
        {
            throw new InvalidDataException("El archivo está vacío.");
        }

        if (content.AsSpan().StartsWith(CompoundFile))
        {
            // Los nombres de sus partes dicen de qué programa es, sea cual sea la extensión.
            bool Has(string stream) => content.AsSpan().IndexOf(System.Text.Encoding.Unicode.GetBytes(stream)) >= 0;
            throw new InvalidDataException(Has("EncryptedPackage") ? $"El archivo está protegido con contraseña. Quítasela en {app} y vuelve a abrirlo."
                : Has("PowerPoint Document") ? "El archivo es del formato antiguo de PowerPoint (97-2003). Ábrelo en PowerPoint y guárdalo como .pptx."
                : Has("WordDocument") ? "El archivo es del formato antiguo de Word (97-2003). Ábrelo en Word y guárdalo como .docx."
                : $"El archivo es de un formato antiguo de Office que TeXSync no abre. Ábrelo en {app} y guárdalo como {extension}.");
        }

        if (!content.AsSpan().StartsWith("PK"u8))
        {
            throw new InvalidDataException($"El archivo no es de {app}: está dañado o es de otro tipo.");
        }

        string? family;
        bool complete;
        try
        {
            using var zip = new ZipArchive(new MemoryStream(content, writable: false), ZipArchiveMode.Read);
            family = zip.GetEntry(ContentTypes) is { } entry ? FamilyOf(entry) : null;
            complete = zip.GetEntry("_rels/.rels") is not null;
        }
        catch (Exception exception) when (exception is InvalidDataException or System.Xml.XmlException)
        {
            throw new InvalidDataException("El archivo está dañado o no se descargó entero.", exception);
        }

        if (!complete)
        {
            throw new InvalidDataException($"El archivo no es de {app}: es otro tipo de archivo comprimido o le faltan partes.");
        }

        if (family == "sheet")
        {
            throw new InvalidDataException("El archivo es un libro de Excel, que TeXSync no abre.");
        }

        if (family is not null && family != (presentation ? "presentation" : "word"))
        {
            throw new InvalidDataException($"El archivo es de {other}, pero su extensión no es la suya. Cámbiasela por {(presentation ? ".docx" : ".pptx")} para abrirlo.");
        }
    }

    private static string? FamilyOf(ZipArchiveEntry types)
    {
        using var stream = types.Open();
        var root = XElement.Load(stream);
        return root.Elements(Types + "Override").Select(o => MainOf((string?)o.Attribute("ContentType")).Family).FirstOrDefault(f => f is not null);
    }

    /// <summary>La familia de un tipo de parte principal, sea de documento, plantilla o presentación con diapositivas.</summary>
    private static (string? Family, string Plain, string Macros) MainOf(string? type) =>
        type is null || !type.EndsWith(Main, StringComparison.OrdinalIgnoreCase) ? default
        : type.Contains("wordprocessingml", StringComparison.OrdinalIgnoreCase) || type.Contains("ms-word", StringComparison.OrdinalIgnoreCase) ? Mains[0]
        : type.Contains("presentationml", StringComparison.OrdinalIgnoreCase) || type.Contains("ms-powerpoint", StringComparison.OrdinalIgnoreCase) ? Mains[1]
        : type.Contains("spreadsheetml", StringComparison.OrdinalIgnoreCase) || type.Contains("ms-excel", StringComparison.OrdinalIgnoreCase) ? Mains[2]
        : default;

    /// <summary>¿Lleva un proyecto de Visual Basic?</summary>
    public static bool HasMacros(byte[] package)
    {
        using var zip = new ZipArchive(new MemoryStream(package, writable: false), ZipArchiveMode.Read);
        return zip.Entries.Any(e => IsProject(e.FullName));
    }

    private static bool IsProject(string part) => Path.GetFileName(part).StartsWith("vbaProject", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(part).Equals("vbaData.xml", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// El paquete como documento normal, con macros o sin ellas: una plantilla deja de serlo, y sin macros no queda nada de su
    /// proyecto. Si ya lo es, sale igual.
    /// </summary>
    public static byte[] AsDocument(byte[] package, bool macros)
    {
        using var input = new ZipArchive(new MemoryStream(package, writable: false), ZipArchiveMode.Read);
        if (input.GetEntry(ContentTypes) is not { } entry)
        {
            return package;
        }

        var types = Read(entry);
        var projects = input.Entries.Where(e => IsProject(e.FullName)).Select(e => e.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var changed = false;
        foreach (var part in types.Elements(Types + "Override"))
        {
            if (MainOf((string?)part.Attribute("ContentType")) is { Family: not null } main && (macros ? main.Macros : main.Plain) is var type && (string?)part.Attribute("ContentType") != type)
            {
                part.SetAttributeValue("ContentType", type);
                changed = true;
            }
        }

        if (macros || projects.Count == 0)
        {
            projects.Clear();
            if (!changed)
            {
                return package;
            }
        }

        types.Elements(Types + "Override").Where(o => projects.Contains(((string?)o.Attribute("PartName") ?? string.Empty).TrimStart('/'))).Remove();
        if (projects.Count > 0)
        {
            types.Elements(Types + "Default").Where(d => ((string?)d.Attribute("ContentType"))?.EndsWith("vbaProject", StringComparison.Ordinal) == true).Remove();
        }

        var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var part in input.Entries)
            {
                if (projects.Contains(part.FullName) || (part.FullName.EndsWith(".rels", StringComparison.Ordinal) && projects.Contains(part.FullName.Replace("_rels/", string.Empty, StringComparison.Ordinal)[..^5])))
                {
                    continue;
                }

                using var target = zip.CreateEntry(part.FullName).Open();
                if (part.FullName == ContentTypes)
                {
                    types.Save(target, SaveOptions.DisableFormatting);
                }
                else if (projects.Count > 0 && part.FullName.EndsWith(".rels", StringComparison.Ordinal) && Read(part) is var relations
                    && relations.Elements().Where(r => IsProject((string?)r.Attribute("Target") ?? string.Empty)).ToList() is { Count: > 0 } gone)
                {
                    gone.Remove();
                    relations.Save(target, SaveOptions.DisableFormatting);
                }
                else
                {
                    using var source = part.Open();
                    source.CopyTo(target);
                }
            }
        }

        return output.ToArray();
    }

    /// <summary>
    /// El paquete con cada marca cambiada por su texto en todas sus partes de texto. Una marca partida entre dos trozos con
    /// distinto formato se queda como está.
    /// </summary>
    public static byte[] Fill(byte[] package, IReadOnlyDictionary<string, string> marks)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(marks);
        var output = new MemoryStream();
        output.Write(package);
        using (var zip = new ZipArchive(output, ZipArchiveMode.Update, leaveOpen: true))
        {
            foreach (var name in zip.Entries.Select(e => e.FullName).Where(n => n.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && n != ContentTypes).ToList())
            {
                string text;
                using (var reader = new StreamReader(zip.GetEntry(name)!.Open()))
                {
                    text = reader.ReadToEnd();
                }

                var filled = marks.Aggregate(text, (xml, mark) => xml.Replace(System.Security.SecurityElement.Escape(mark.Key), System.Security.SecurityElement.Escape(mark.Value), StringComparison.Ordinal));
                if (filled != text)
                {
                    zip.GetEntry(name)!.Delete();
                    using var writer = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open());
                    writer.Write(filled);
                }
            }
        }

        return output.ToArray();
    }

    private static XElement Read(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        return XElement.Load(stream);
    }
}
