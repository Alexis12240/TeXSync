using Avalonia;
using Avalonia.Media.Imaging;
using TeXSync.Pdfium;

namespace TeXSync.Rendering;

/// <summary>Las páginas de un PDF para elegir cuáles se ponen en un documento: cómo se ven y cada una suelta.</summary>
public sealed class PdfSheets : IDisposable
{
    private readonly Lock _gate = new();
    private PdfFile? _file;

    private PdfSheets(PdfFile file) => (_file, Count) = (file, file.PageCount);

    /// <summary>Abre un PDF; <c>null</c> si está dañado o pide contraseña (<paramref name="locked"/>).</summary>
    public static PdfSheets? Open(byte[] bytes, out bool locked) => PdfFile.Open(bytes, out locked) is { PageCount: > 0 } file ? new PdfSheets(file) : null;

    public int Count { get; }

    /// <summary>La página (desde 1) sobre blanco, con su lado mayor de tantos píxeles.</summary>
    public Bitmap? Draw(int page, double side) => Read(file => PdfPicture.Draw(file, page, side, onPaper: true));

    /// <summary>Ancho y alto de la página, en puntos.</summary>
    public Size SizeOf(int page) => Read(file =>
    {
        using var read = file.Page(page);
        return read is { Width: > 0, Height: > 0 } ? new Size(read.Width, read.Height) : (Size?)null;
    }) ?? new Size(612, 792);

    /// <summary>La página en un PDF suyo, con sus letras y sus líneas tal cual.</summary>
    public byte[]? Extract(int page) => Read(file => file.Extract(page));

    /// <summary>Las miniaturas se dibujan en otros hilos: una que llega con el PDF ya cerrado no se hace.</summary>
    private T? Read<T>(Func<PdfFile, T?> read)
    {
        lock (_gate)
        {
            return _file is { } file ? read(file) : default;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _file?.Dispose();
            _file = null;
        }
    }
}
