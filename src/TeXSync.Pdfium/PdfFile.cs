using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace TeXSync.Pdfium;

/// <summary>
/// Un PDF abierto con PDFium, el motor de PDF de Chrome (ADR-0028). PDFium no admite dos hilos a la vez: quien abre un
/// archivo tiene la biblioteca para él hasta soltarlo, en el mismo hilo. La biblioteca nativa se carga con el primer PDF.
/// </summary>
public sealed unsafe class PdfFile : IDisposable
{
    private const uint WrongPassword = 4;

    internal static readonly Lock Gate = new();
    private static bool _started;

    private MemoryHandle _bytes; // PDFium lee del búfer mientras el archivo está abierto.
    private nint _document;

    private PdfFile(MemoryHandle bytes, nint document) => (_bytes, _document) = (bytes, document);

    /// <summary>¿Es un PDF? Su marca puede ir tras otros datos, pero un PNG que lleva dentro una página sigue siendo una imagen.</summary>
    public static bool IsPdf(ReadOnlySpan<byte> bytes) =>
        !bytes.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G']) && bytes[..Math.Min(bytes.Length, 1024)].IndexOf("%PDF-"u8) >= 0;

    /// <summary>Abre un PDF; <c>null</c> si está dañado o pide contraseña (<paramref name="locked"/>).</summary>
    public static PdfFile? Open(ReadOnlyMemory<byte> bytes, out bool locked)
    {
        locked = false;
        Gate.Enter();
        var pinned = bytes.Pin();
        nint document = 0;
        try
        {
            Start();
            document = Native.FPDF_LoadMemDocument64((byte*)pinned.Pointer, (nuint)bytes.Length, 0);
            if (document != 0)
            {
                return new PdfFile(pinned, document);
            }

            locked = Native.FPDF_GetLastError().Value == WrongPassword;
            return null;
        }
        finally
        {
            if (document == 0)
            {
                pinned.Dispose();
                Gate.Exit();
            }
        }
    }

    /// <summary>Prepara la biblioteca la primera vez; siempre con el cerrojo.</summary>
    internal static void Start()
    {
        if (!_started)
        {
            Native.FPDF_InitLibrary();
            _started = true;
        }
    }

    public int PageCount => Native.FPDF_GetPageCount(_document);

    /// <summary>Un dato del archivo (<c>Creator</c>, <c>Producer</c>, <c>Title</c>); vacío si no lo tiene.</summary>
    public string Info(string key) => Native.Text((buffer, length) => Native.FPDF_GetMetaText(_document, key, buffer, length), Encoding.Unicode);

    /// <summary>Los marcadores del archivo, en orden: su nivel, desde 1, su título y su página, desde 1.</summary>
    public List<(int Level, string Title, int Page)> Outline() => Outline(_document);

    internal static List<(int Level, string Title, int Page)> Outline(nint document)
    {
        const int most = 5000; // Un archivo dañado puede dar vueltas.
        var found = new List<(int, string, int)>();
        Add(0, 1);
        return found;

        void Add(nint parent, int level)
        {
            for (var item = Native.FPDFBookmark_GetFirstChild(document, parent); item != 0 && found.Count < most && level <= 9; item = Native.FPDFBookmark_GetNextSibling(document, item))
            {
                var place = Native.FPDFBookmark_GetDest(document, item);
                if (place == 0 && Native.FPDFBookmark_GetAction(item) is not 0 and var action)
                {
                    place = Native.FPDFAction_GetDest(document, action);
                }

                var mark = item;
                var title = Native.Text((buffer, length) => Native.FPDFBookmark_GetTitle(mark, buffer, length), Encoding.Unicode).Trim();
                var page = place == 0 ? -1 : Native.FPDFDest_GetDestPageIndex(document, place);
                if (title.Length > 0 && page >= 0)
                {
                    found.Add((level, title, page + 1));
                }

                Add(item, level + 1);
            }
        }
    }

    /// <summary>La página <paramref name="number"/>, desde 1; <c>null</c> si no existe o está dañada.</summary>
    public PdfPage? Page(int number)
    {
        var page = Native.FPDF_LoadPage(_document, number - 1);
        return page == 0 ? null : new PdfPage(_document, page);
    }

    /// <summary>Un PDF de una sola página con la <paramref name="number"/>, entera o recortada a <paramref name="area"/>; <c>null</c> si no se puede.</summary>
    public byte[]? Extract(int number, PdfBox? area = null)
    {
        (float Left, float Bottom, float Right, float Top)? crop = null;
        if (area is { } box)
        {
            using var original = Page(number);
            if (original is null)
            {
                return null;
            }

            crop = original.ToUser(box);
        }

        var copy = Native.FPDF_CreateNewDocument();
        if (copy == 0)
        {
            return null;
        }

        try
        {
            var index = number - 1;
            if (Native.FPDF_ImportPagesByIndex(copy, _document, &index, new CULong(1), 0) == 0)
            {
                return null;
            }

            if (crop is { } cut)
            {
                var page = Native.FPDF_LoadPage(copy, 0);
                if (page == 0)
                {
                    return null;
                }

                Native.FPDFPage_SetMediaBox(page, cut.Left, cut.Bottom, cut.Right, cut.Top);
                Native.FPDFPage_SetCropBox(page, cut.Left, cut.Bottom, cut.Right, cut.Top);
                Native.FPDF_ClosePage(page);
            }

            return Save(copy);
        }
        finally
        {
            Native.FPDF_CloseDocument(copy);
        }
    }

    /// <summary>Los bytes de un documento abierto; <c>null</c> si no se puede.</summary>
    internal static byte[]? Save(nint document)
    {
        using var output = new MemoryStream();
        var handle = GCHandle.Alloc(output);
        try
        {
            var writer = new Native.FileWrite { Version = 1, WriteBlock = &WriteBlock, Output = GCHandle.ToIntPtr(handle) };
            return Native.FPDF_SaveAsCopy(document, &writer, 0) != 0 ? output.ToArray() : null;
        }
        finally
        {
            handle.Free();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int WriteBlock(Native.FileWrite* self, byte* data, CULong size)
    {
        ((MemoryStream)GCHandle.FromIntPtr(self->Output).Target!).Write(new ReadOnlySpan<byte>(data, checked((int)size.Value)));
        return 1;
    }

    public void Dispose()
    {
        if (_document != 0)
        {
            Native.FPDF_CloseDocument(_document);
            _document = 0;
            _bytes.Dispose();
            Gate.Exit();
        }
    }
}
