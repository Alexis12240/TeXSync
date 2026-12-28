using TeXSync.Model;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Entrada y salida de Word (.docx). Todo lo que no se edita se conserva byte a byte; un documento de otro formato se
/// guarda como uno nuevo.
/// </summary>
public static class DocxFile
{
    /// <exception cref="InvalidDataException">No es un documento de Word que se pueda abrir: el mensaje dice por qué.</exception>
    public static Document Load(string path) => Open(File.ReadAllBytes(path));

    private static Document Open(byte[] package)
    {
        OfficePackage.Check(package, presentation: false);
        return DocxReader.Import(package) with { Info = OfficeProperties.Read(package) };
    }

    /// <summary>Un documento nuevo a partir de una plantilla: cada marca, como <c>[Título]</c>, sale como su texto, también en encabezados y propiedades.</summary>
    public static Document LoadTemplate(byte[] package, IReadOnlyDictionary<string, string> marks) => Open(OfficePackage.Fill(package, marks));

    /// <summary>¿Viene de un archivo con macros? No se ejecutan nunca; se conservan si se guarda con ellas.</summary>
    public static bool HasMacros(Document document) => document?.Source is DocxSource source && OfficePackage.HasMacros(source.Package);

    /// <summary>
    /// Documento nuevo en blanco con la página y el idioma dados y los estilos integrados de Word. Se guarda como
    /// cualquier documento abierto.
    /// </summary>
    /// <param name="language">Idioma del texto (etiqueta BCP 47, por ejemplo <c>es-MX</c>).</param>
    public static Document New(PageSetup page, string language) => DocxReader.Import(BlankPackage.Create(page, language));

    /// <summary>Las clases de SmartArt que se pueden insertar, con su nombre para la interfaz.</summary>
    public static IReadOnlyList<(string Name, SmartArtKind Kind)> SmartArtKinds => SmartArtTemplates.Kinds;

    /// <summary>
    /// Un SmartArt nuevo de la clase dada, como los de Word, para insertarlo (<see cref="Editing.InsertShape"/>): al
    /// guardarlo en Word lleva las partes de su clase; sus elementos se cambian con <see cref="Shape.WithDiagramLines"/>.
    /// </summary>
    public static Shape NewSmartArt(SmartArtKind kind) => SmartArtTemplates.New(kind);

    public static Document Load(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return Open(buffer.ToArray());
    }

    public static void Save(Document document, Stream output)
    {
        ArgumentNullException.ThrowIfNull(output);
        output.Write(Package(document));
    }

    private static byte[] Package(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        using var buffer = new MemoryStream();
        DocxWriter.Export(document, buffer);
        return OfficeProperties.Write(buffer.ToArray(), document.Info);
    }

    /// <summary>
    /// Guarda un documento normal (<c>.docx</c>) o con macros (<c>.docm</c>), aunque viniera de una plantilla o de la otra
    /// clase. Sin <paramref name="macros"/>, las que hubiera no se guardan.
    /// </summary>
    public static void Save(Document document, Stream output, bool macros)
    {
        ArgumentNullException.ThrowIfNull(output);
        output.Write(OfficePackage.AsDocument(Package(document), macros));
    }

    /// <summary>
    /// Parte del paquete tal como queda al guardar un documento editado: igual, salvo los elementos que
    /// incumplían el esquema, que se reparan. Sirve para comprobar que guardar no cambió nada más.
    /// </summary>
    public static byte[] RepairedPart(string partName, byte[] content) => DocxRepair.Part(partName, content);

    /// <summary>Guarda en un archivo temporal y lo mueve al final, para no dejar un archivo a medias.</summary>
    public static void Save(Document document, string path)
    {
        var temp = path + ".tmp";
        using (var stream = File.Create(temp))
        {
            Save(document, stream, Path.GetExtension(path).Equals(".docm", StringComparison.OrdinalIgnoreCase));
        }

        File.Move(temp, path, overwrite: true);
    }
}
