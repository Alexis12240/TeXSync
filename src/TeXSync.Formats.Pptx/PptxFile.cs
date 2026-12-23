using TeXSync.Model;

namespace TeXSync.Formats.Pptx;

/// <summary>Entrada y salida de PowerPoint (.pptx). Todo lo que no se edita se conserva byte a byte.</summary>
public static class PptxFile
{
    public static Document Load(string path) => PptxReader.Import(File.ReadAllBytes(path));

    public static Document Load(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return PptxReader.Import(buffer.ToArray());
    }

    /// <summary>Presentación nueva con una diapositiva de título. Se guarda como cualquier presentación abierta.</summary>
    /// <param name="language">Idioma del texto (etiqueta BCP 47, por ejemplo <c>es-MX</c>).</param>
    public static Document New(string language) => New(Slides.WideWidth, Slides.WideHeight, language);

    /// <summary>Presentación nueva con diapositivas de este tamaño.</summary>
    public static Document New(Length width, Length height, string language) => PptxReader.Import(BlankPresentation.Create(width, height, language));

    public static void Save(Document document, Stream output)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Source is not PptxSource source)
        {
            throw new NotSupportedException("El documento no es una presentación de PowerPoint.");
        }

        PptxWriter.Export(document, source, output);
    }

    /// <summary>Guarda en un archivo temporal y lo mueve al final, para no dejar un archivo a medias.</summary>
    public static void Save(Document document, string path)
    {
        var temp = path + ".tmp";
        using (var stream = File.Create(temp))
        {
            Save(document, stream);
        }

        File.Move(temp, path, overwrite: true);
    }
}
