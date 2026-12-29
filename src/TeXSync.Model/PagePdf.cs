namespace TeXSync.Model;

/// <summary>
/// La página de un PDF que viaja dentro de su copia en PNG, que es lo que entienden Word y PowerPoint. La conservan sin saberlo, y
/// al volver a LaTeX se escribe la página y no la copia.
/// </summary>
public static class PagePdf
{
    /// <summary>Un bloque auxiliar y privado que se puede copiar: los programas que no lo conocen lo dejan igual.</summary>
    private static ReadOnlySpan<byte> Chunk => "tsPd"u8;

    /// <summary>Una página más pesada (un escaneo) no va dos veces en el documento.</summary>
    private const int Largest = 4 * 1024 * 1024;

    /// <summary>El PNG con la página dentro.</summary>
    public static byte[] Embed(byte[] png, byte[] pdf)
    {
        ArgumentNullException.ThrowIfNull(png);
        ArgumentNullException.ThrowIfNull(pdf);
        return pdf.Length > Largest ? png : Png.With(png, Chunk, pdf);
    }

    /// <summary>La página de la que esta imagen es una copia: la que tiene al lado o la que lleva dentro; <c>null</c> si no es una copia.</summary>
    public static Resource? Of(Resource resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        return resource.Vector is { ContentType: "application/pdf" } vector ? vector
            : resource.ContentType == "image/png" && Png.Find(resource.Bytes.Span, Chunk, "%PDF-"u8) is { Length: > 0 } pdf ? new Resource("application/pdf", pdf.ToArray()) : null;
    }
}
