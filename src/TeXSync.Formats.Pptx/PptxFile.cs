using TeXSync.Model;

namespace TeXSync.Formats.Pptx;

/// <summary>Entrada y salida de PowerPoint (.pptx). Todo lo que no se edita se conserva byte a byte.</summary>
public static class PptxFile
{
    /// <exception cref="InvalidDataException">No es una presentación que se pueda abrir: el mensaje dice por qué.</exception>
    public static Document Load(string path) => Open(File.ReadAllBytes(path));

    public static Document Load(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return Open(buffer.ToArray());
    }

    /// <summary>Presentación nueva con una diapositiva de título. Se guarda como cualquier presentación abierta.</summary>
    /// <param name="language">Idioma del texto (etiqueta BCP 47, por ejemplo <c>es-MX</c>).</param>
    public static Document New(string language) => New(Slides.WideWidth, Slides.WideHeight, language);

    /// <summary>Presentación nueva con diapositivas de este tamaño.</summary>
    public static Document New(Length width, Length height, string language) => PptxReader.Import(BlankPresentation.Create(width, height, language));

    private static Document Open(byte[] package)
    {
        OfficePackage.Check(package, presentation: true);
        return PptxReader.Import(package) with { Info = OfficeProperties.Read(package) };
    }

    /// <summary>Una presentación nueva a partir de una plantilla: cada marca, como <c>[Título]</c>, sale como su texto, también en las propiedades.</summary>
    public static Document LoadTemplate(byte[] package, IReadOnlyDictionary<string, string> marks) => Open(OfficePackage.Fill(package, marks));

    /// <summary>¿Se abrió de un archivo de PowerPoint, o es una presentación nueva?</summary>
    public static bool IsSourceOf(Document document) => document?.Source is PptxSource;

    /// <summary>¿Viene de un archivo con macros? No se ejecutan nunca; se conservan si se guarda con ellas.</summary>
    public static bool HasMacros(Document document) => document?.Source is PptxSource source && OfficePackage.HasMacros(source.Package);

    public static void Save(Document document, Stream output)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(output);
        if (document.Source is not PptxSource source)
        {
            throw new NotSupportedException("El documento no es una presentación de PowerPoint.");
        }

        using var buffer = new MemoryStream();
        PptxWriter.Export(document, source, buffer);
        output.Write(OfficeProperties.Write(buffer.ToArray(), document.Info));
    }

    /// <summary>
    /// Guarda una presentación normal (<c>.pptx</c>) o con macros (<c>.pptm</c>), aunque viniera de una plantilla o de la otra
    /// clase. Sin <paramref name="macros"/>, las que hubiera no se guardan.
    /// </summary>
    public static void Save(Document document, Stream output, bool macros)
    {
        ArgumentNullException.ThrowIfNull(output);
        using var buffer = new MemoryStream();
        Save(document, buffer);
        output.Write(OfficePackage.AsDocument(buffer.ToArray(), macros));
    }

    /// <summary>Guarda en un archivo temporal y lo mueve al final, para no dejar un archivo a medias.</summary>
    public static void Save(Document document, string path)
    {
        var temp = path + ".tmp";
        using (var stream = File.Create(temp))
        {
            Save(document, stream, Path.GetExtension(path).Equals(".pptm", StringComparison.OrdinalIgnoreCase));
        }

        File.Move(temp, path, overwrite: true);
    }
}
