using System.IO.Compression;
using System.Text;
using TeXSync.Formats.Docx;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>Utilidades para guardar e inspeccionar paquetes .docx en las pruebas.</summary>
internal static class Packages
{
    public static byte[] Save(Document document)
    {
        using var output = new MemoryStream();
        DocxFile.Save(document, output);
        return output.ToArray();
    }

    public static Document Load(byte[] package) => DocxFile.Load(new MemoryStream(package));

    public static string DocumentXml(byte[] package)
    {
        using var zip = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
        using var reader = new StreamReader(zip.GetEntry("word/document.xml")!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>Copia del paquete con otro <c>word/document.xml</c>.</summary>
    public static byte[] WithDocumentXml(byte[] package, string xml)
    {
        using var output = new MemoryStream();
        output.Write(package);
        using (var zip = new ZipArchive(output, ZipArchiveMode.Update, leaveOpen: true))
        {
            zip.GetEntry("word/document.xml")!.Delete();
            using var writer = new StreamWriter(zip.CreateEntry("word/document.xml").Open(), new UTF8Encoding(false));
            writer.Write(xml);
        }

        return output.ToArray();
    }

    /// <summary>Errores de esquema de la parte principal según el validador del SDK oficial de OpenXML.</summary>
    public static int SchemaErrors(byte[] package) => SchemaErrorList(package).Count;

    /// <summary>Descripción de cada error de esquema de la parte principal, para el mensaje de una prueba.</summary>
    public static List<string> SchemaErrorList(byte[] package)
    {
        using var doc = DocumentFormat.OpenXml.Packaging.WordprocessingDocument.Open(new MemoryStream(package), false);
        return [.. new DocumentFormat.OpenXml.Validation.OpenXmlValidator().Validate(doc.MainDocumentPart!).Select(e => $"{e.Path?.XPath}: {e.Description}")];
    }

    /// <summary>
    /// Recorta el prefijo y el sufijo comunes de dos textos y devuelve el único tramo central en que difieren.
    /// Sirve para comprobar que una edición no tocó nada fuera de su fragmento.
    /// </summary>
    public static (string Before, string After) Difference(string before, string after)
    {
        var start = 0;
        while (start < before.Length && start < after.Length && before[start] == after[start])
        {
            start++;
        }

        var end = 0;
        while (end < before.Length - start && end < after.Length - start && before[^(end + 1)] == after[^(end + 1)])
        {
            end++;
        }

        return (before[start..^end], after[start..^end]);
    }
}
