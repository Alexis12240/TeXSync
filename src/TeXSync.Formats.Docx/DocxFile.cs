using TeXSync.Model;

namespace TeXSync.Formats.Docx;

/// <summary>Entrada y salida de Word (.docx). Todo lo que no se edita se conserva byte a byte.</summary>
public static class DocxFile
{
    public static Document Load(string path) => DocxReader.Import(File.ReadAllBytes(path));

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
