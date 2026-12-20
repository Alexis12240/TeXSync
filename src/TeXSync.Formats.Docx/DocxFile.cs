using TeXSync.Model;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Entrada y salida de Word (.docx). Todo lo que no se edita se conserva byte a byte; un documento de otro formato se
/// guarda como uno nuevo.
/// </summary>
public static class DocxFile
{
    public static Document Load(string path) => DocxReader.Import(File.ReadAllBytes(path));

    /// <summary>
    /// Documento nuevo en blanco con la página y el idioma dados y los estilos integrados de Word. Se guarda como
    /// cualquier documento abierto.
    /// </summary>
    /// <param name="language">Idioma del texto (etiqueta BCP 47, por ejemplo <c>es-MX</c>).</param>
    public static Document New(PageSetup page, string language) => DocxReader.Import(BlankPackage.Create(page, language));

    public static Document Load(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return DocxReader.Import(buffer.ToArray());
    }

    public static void Save(Document document, Stream output) => DocxWriter.Export(document, output);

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
            DocxWriter.Export(document, stream);
        }

        File.Move(temp, path, overwrite: true);
    }
}
