using System.Runtime.InteropServices;
using System.Text;

namespace TeXSync.Pdfium;

/// <summary>Las funciones de PDFium que se usan. <c>unsigned long</c> cambia de tamaño entre Windows y los demás: es <see cref="CULong"/>.</summary>
internal static unsafe partial class Native
{
    private const string Library = "pdfium";

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public float Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Matrix
    {
        public float A, B, C, D, E, F;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ImageMetadata
    {
        public uint Width, Height;
        public float HorizontalDpi, VerticalDpi;
        public uint BitsPerPixel;
        public int Colorspace, MarkedContentId;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FileWrite
    {
        public int Version;
        public delegate* unmanaged[Cdecl]<FileWrite*, byte*, CULong, int> WriteBlock;
        public nint Output; // Nuestro: PDFium solo mira los dos primeros.
    }

    /// <summary>Lee un texto terminado en cero de una función que primero dice cuántos bytes ocupa.</summary>
    public static string Text(Reader read, Encoding encoding)
    {
        var size = (int)read(null, new CULong(0)).Value;
        if (size <= 0)
        {
            return string.Empty;
        }

        var bytes = new byte[size];
        fixed (byte* first = bytes)
        {
            _ = read(first, new CULong((uint)size));
        }

        return encoding.GetString(bytes).TrimEnd('\0');
    }

    public delegate CULong Reader(byte* buffer, CULong length);

    [LibraryImport(Library)]
    public static partial void FPDF_InitLibrary();

    [LibraryImport(Library)]
    public static partial nint FPDF_LoadMemDocument64(byte* data, nuint size, nint password);

    [LibraryImport(Library)]
    public static partial CULong FPDF_GetLastError();

    [LibraryImport(Library)]
    public static partial void FPDF_CloseDocument(nint document);

    [LibraryImport(Library)]
    public static partial int FPDF_GetPageCount(nint document);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial CULong FPDF_GetMetaText(nint document, string tag, byte* buffer, CULong length);

    [LibraryImport(Library)]
    public static partial nint FPDF_CreateNewDocument();

    [LibraryImport(Library)]
    public static partial int FPDF_ImportPagesByIndex(nint target, nint source, int* pages, CULong count, int index);

    [LibraryImport(Library)]
    public static partial int FPDF_SaveAsCopy(nint document, FileWrite* writer, uint flags);

    [LibraryImport(Library)]
    public static partial nint FPDF_LoadPage(nint document, int index);

    [LibraryImport(Library)]
    public static partial void FPDF_ClosePage(nint page);

    [LibraryImport(Library)]
    public static partial float FPDF_GetPageWidthF(nint page);

    [LibraryImport(Library)]
    public static partial float FPDF_GetPageHeightF(nint page);

    [LibraryImport(Library)]
    public static partial int FPDF_GetPageBoundingBox(nint page, Rect* rect);

    [LibraryImport(Library)]
    public static partial int FPDFPage_GetRotation(nint page);

    [LibraryImport(Library)]
    public static partial void FPDFPage_SetMediaBox(nint page, float left, float bottom, float right, float top);

    [LibraryImport(Library)]
    public static partial void FPDFPage_SetCropBox(nint page, float left, float bottom, float right, float top);

    [LibraryImport(Library)]
    public static partial nint FPDFBitmap_CreateEx(int width, int height, int format, byte* first, int stride);

    [LibraryImport(Library)]
    public static partial void FPDFBitmap_Destroy(nint bitmap);

    [LibraryImport(Library)]
    public static partial void FPDF_RenderPageBitmap(nint bitmap, nint page, int x, int y, int width, int height, int rotate, int flags);

    [LibraryImport(Library)]
    public static partial int FPDFPage_CountObjects(nint page);

    [LibraryImport(Library)]
    public static partial nint FPDFPage_GetObject(nint page, int index);

    [LibraryImport(Library)]
    public static partial int FPDFPageObj_GetType(nint item);

    [LibraryImport(Library)]
    public static partial int FPDFPageObj_GetBounds(nint item, float* left, float* bottom, float* right, float* top);

    [LibraryImport(Library)]
    public static partial int FPDFPageObj_GetMatrix(nint item, Matrix* matrix);

    [LibraryImport(Library)]
    public static partial int FPDFPath_CountSegments(nint path);

    [LibraryImport(Library)]
    public static partial int FPDFPath_GetDrawMode(nint path, int* fill, int* stroke);

    [LibraryImport(Library)]
    public static partial int FPDFPageObj_GetFillColor(nint item, uint* red, uint* green, uint* blue, uint* alpha);

    [LibraryImport(Library)]
    public static partial int FPDFPageObj_GetStrokeColor(nint item, uint* red, uint* green, uint* blue, uint* alpha);

    [LibraryImport(Library)]
    public static partial int FPDFPageObj_GetStrokeWidth(nint item, float* width);

    [LibraryImport(Library)]
    public static partial int FPDFFormObj_CountObjects(nint form);

    [LibraryImport(Library)]
    public static partial nint FPDFFormObj_GetObject(nint form, CULong index);

    [LibraryImport(Library)]
    public static partial int FPDFImageObj_GetImageFilterCount(nint image);

    [LibraryImport(Library)]
    public static partial int FPDFImageObj_GetImagePixelSize(nint image, uint* width, uint* height);

    [LibraryImport(Library)]
    public static partial nint FPDFImageObj_GetRenderedBitmap(nint document, nint page, nint image);

    [LibraryImport(Library)]
    public static partial byte* FPDFBitmap_GetBuffer(nint bitmap);

    [LibraryImport(Library)]
    public static partial int FPDFBitmap_GetWidth(nint bitmap);

    [LibraryImport(Library)]
    public static partial int FPDFBitmap_GetHeight(nint bitmap);

    [LibraryImport(Library)]
    public static partial int FPDFBitmap_GetStride(nint bitmap);

    [LibraryImport(Library)]
    public static partial int FPDFBitmap_GetFormat(nint bitmap);

    [LibraryImport(Library)]
    public static partial CULong FPDFImageObj_GetImageFilter(nint image, int index, byte* buffer, CULong length);

    [LibraryImport(Library)]
    public static partial int FPDFImageObj_GetImageMetadata(nint image, nint page, ImageMetadata* metadata);

    [LibraryImport(Library)]
    public static partial CULong FPDFImageObj_GetImageDataRaw(nint image, byte* buffer, CULong length);

    [LibraryImport(Library)]
    public static partial nint FPDFText_LoadPage(nint page);

    [LibraryImport(Library)]
    public static partial void FPDFText_ClosePage(nint text);

    [LibraryImport(Library)]
    public static partial int FPDFText_CountChars(nint text);

    [LibraryImport(Library)]
    public static partial uint FPDFText_GetUnicode(nint text, int index);

    [LibraryImport(Library)]
    public static partial int FPDFText_IsGenerated(nint text, int index);

    [LibraryImport(Library)]
    public static partial double FPDFText_GetFontSize(nint text, int index);

    [LibraryImport(Library)]
    public static partial int FPDFText_GetFontWeight(nint text, int index);

    [LibraryImport(Library)]
    public static partial CULong FPDFText_GetFontInfo(nint text, int index, byte* buffer, CULong length, int* flags);

    [LibraryImport(Library)]
    public static partial int FPDFText_GetFillColor(nint text, int index, uint* red, uint* green, uint* blue, uint* alpha);

    [LibraryImport(Library)]
    public static partial int FPDFText_GetLooseCharBox(nint text, int index, Rect* rect);

    [LibraryImport(Library)]
    public static partial int FPDFText_GetCharOrigin(nint text, int index, double* x, double* y);

    [LibraryImport(Library)]
    public static partial int FPDFText_GetMatrix(nint text, int index, Matrix* matrix);

    [LibraryImport(Library)]
    public static partial int FPDFLink_Enumerate(nint page, int* position, nint* link);

    [LibraryImport(Library)]
    public static partial int FPDFLink_GetAnnotRect(nint link, Rect* rect);

    [LibraryImport(Library)]
    public static partial nint FPDFLink_GetAction(nint link);

    [LibraryImport(Library)]
    public static partial CULong FPDFAction_GetType(nint action);

    [LibraryImport(Library)]
    public static partial CULong FPDFAction_GetURIPath(nint document, nint action, byte* buffer, CULong length);
}
