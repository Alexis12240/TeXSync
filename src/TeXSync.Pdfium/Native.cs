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

    [StructLayout(LayoutKind.Sequential)]
    public struct Size
    {
        public float Width;
        public float Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Point
    {
        public float X, Y;
    }

    /// <summary>Las cuatro esquinas de un resaltado: arriba izquierda, arriba derecha, abajo izquierda y abajo derecha.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Quad
    {
        public Point TopLeft, TopRight, BottomLeft, BottomRight;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SystemTime
    {
        public ushort Year, Month, DayOfWeek, Day, Hour, Minute, Second, Milliseconds;
    }

    /// <summary>Lo que un formulario le pide a quien lo enseña. Casi nada hace falta: TeXSync vuelve a dibujar la página tras cada cambio.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct FormInfo
    {
        public int Version;
        public nint Release;
        public delegate* unmanaged[Cdecl]<FormInfo*, nint, double, double, double, double, void> Invalidate;
        public delegate* unmanaged[Cdecl]<FormInfo*, nint, double, double, double, double, void> OutputSelectedRect;
        public delegate* unmanaged[Cdecl]<FormInfo*, int, void> SetCursor;
        public delegate* unmanaged[Cdecl]<FormInfo*, int, nint, int> SetTimer;
        public delegate* unmanaged[Cdecl]<FormInfo*, int, void> KillTimer;
        public delegate* unmanaged[Cdecl]<FormInfo*, SystemTime> GetLocalTime;
        public delegate* unmanaged[Cdecl]<FormInfo*, void> OnChange;
        public delegate* unmanaged[Cdecl]<FormInfo*, nint, int, nint> GetPage;
        public delegate* unmanaged[Cdecl]<FormInfo*, nint, nint> GetCurrentPage;
        public delegate* unmanaged[Cdecl]<FormInfo*, nint, int> GetRotation;
        public delegate* unmanaged[Cdecl]<FormInfo*, byte*, void> ExecuteNamedAction;
        public delegate* unmanaged[Cdecl]<FormInfo*, char*, uint, int, void> SetTextFieldFocus;
        public delegate* unmanaged[Cdecl]<FormInfo*, byte*, void> DoUriAction;
        public delegate* unmanaged[Cdecl]<FormInfo*, int, int, float*, int, void> DoGoToAction;
        private fixed long _rest[32]; // La plataforma de JavaScript y las funciones de XFA, que esta biblioteca no trae.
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
    public static partial nint FPDFBookmark_GetFirstChild(nint document, nint bookmark);

    [LibraryImport(Library)]
    public static partial nint FPDFBookmark_GetNextSibling(nint document, nint bookmark);

    [LibraryImport(Library)]
    public static partial CULong FPDFBookmark_GetTitle(nint bookmark, byte* buffer, CULong length);

    [LibraryImport(Library)]
    public static partial nint FPDFBookmark_GetDest(nint document, nint bookmark);

    [LibraryImport(Library)]
    public static partial nint FPDFBookmark_GetAction(nint bookmark);

    [LibraryImport(Library)]
    public static partial nint FPDFAction_GetDest(nint document, nint action);

    [LibraryImport(Library)]
    public static partial int FPDFDest_GetDestPageIndex(nint document, nint destination);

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
    public static partial int FPDF_GetPageSizeByIndexF(nint document, int index, Size* size);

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
    public static partial int FPDFBitmap_FillRect(nint bitmap, int left, int top, int width, int height, CULong color);

    [LibraryImport(Library)]
    public static partial int FPDFPage_HasTransparency(nint page);

    [LibraryImport(Library)]
    public static partial int FPDFPageObj_HasTransparency(nint item);

    /// <summary>Solo está en la biblioteca de Windows.</summary>
    [LibraryImport(Library)]
    public static partial int FPDF_RenderPage(nint deviceContext, nint page, int x, int y, int width, int height, int rotate, int flags);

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
    public static partial nint FPDFPageObj_GetClipPath(nint item);

    [LibraryImport(Library)]
    public static partial int FPDFClipPath_CountPaths(nint clip);

    [LibraryImport(Library)]
    public static partial int FPDFClipPath_CountPathSegments(nint clip, int path);

    [LibraryImport(Library)]
    public static partial nint FPDFClipPath_GetPathSegment(nint clip, int path, int index);

    [LibraryImport(Library)]
    public static partial int FPDFPath_CountSegments(nint path);

    [LibraryImport(Library)]
    public static partial nint FPDFPath_GetPathSegment(nint path, int index);

    [LibraryImport(Library)]
    public static partial int FPDFPathSegment_GetType(nint segment);

    [LibraryImport(Library)]
    public static partial int FPDFPathSegment_GetPoint(nint segment, float* x, float* y);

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
    public static partial CULong FPDFImageObj_GetImageDataDecoded(nint image, byte* buffer, CULong length);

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

    /// <summary>Lo que pinta una letra: los lados van en el orden izquierda, derecha, abajo y arriba.</summary>
    [LibraryImport(Library)]
    public static partial int FPDFText_GetCharBox(nint text, int index, double* left, double* right, double* bottom, double* top);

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

    [LibraryImport(Library)]
    public static partial int FPDF_MovePages(nint document, int* pages, CULong count, int target);

    [LibraryImport(Library)]
    public static partial nint FPDFPage_New(nint document, int index, double width, double height);

    [LibraryImport(Library)]
    public static partial void FPDFPage_Delete(nint document, int index);

    [LibraryImport(Library)]
    public static partial void FPDFPage_SetRotation(nint page, int rotation);

    [LibraryImport(Library)]
    public static partial int FPDFPage_InsertObject(nint page, nint item);

    [LibraryImport(Library)]
    public static partial int FPDFPage_RemoveObject(nint page, nint item);

    [LibraryImport(Library)]
    public static partial void FPDFPageObj_Destroy(nint item);

    [LibraryImport(Library)]
    public static partial int FPDFPage_GenerateContent(nint page);

    [LibraryImport(Library)]
    public static partial int FPDFPageObj_SetMatrix(nint item, Matrix* matrix);

    [LibraryImport(Library)]
    public static partial int FPDFPageObj_SetFillColor(nint item, uint red, uint green, uint blue, uint alpha);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int FPDFText_SetText(nint item, string text);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint FPDFText_LoadStandardFont(nint document, string name);

    [LibraryImport(Library)]
    public static partial void FPDFFont_Close(nint font);

    [LibraryImport(Library)]
    public static partial nint FPDFPageObj_CreateTextObj(nint document, nint font, float size);

    [LibraryImport(Library)]
    public static partial nint FPDFPageObj_NewImageObj(nint document);

    [LibraryImport(Library)]
    public static partial int FPDFImageObj_SetBitmap(nint* pages, int count, nint image, nint bitmap);

    [LibraryImport(Library)]
    public static partial int FPDFTextObj_GetFontSize(nint item, float* size);

    [LibraryImport(Library)]
    public static partial nint FPDFTextObj_GetFont(nint item);

    [LibraryImport(Library)]
    public static partial nint FPDFText_GetTextObject(nint text, int index);

    [LibraryImport(Library)]
    public static partial nint FPDFPage_CreateAnnot(nint page, int subtype);

    [LibraryImport(Library)]
    public static partial int FPDFPage_GetAnnotCount(nint page);

    [LibraryImport(Library)]
    public static partial nint FPDFPage_GetAnnot(nint page, int index);

    [LibraryImport(Library)]
    public static partial void FPDFPage_CloseAnnot(nint annotation);

    [LibraryImport(Library)]
    public static partial int FPDFPage_RemoveAnnot(nint page, int index);

    [LibraryImport(Library)]
    public static partial int FPDFAnnot_GetSubtype(nint annotation);

    [LibraryImport(Library)]
    public static partial int FPDFAnnot_GetFlags(nint annotation);

    [LibraryImport(Library)]
    public static partial int FPDFAnnot_SetFlags(nint annotation, int flags);

    [LibraryImport(Library)]
    public static partial int FPDFAnnot_SetColor(nint annotation, int type, uint red, uint green, uint blue, uint alpha);

    [LibraryImport(Library)]
    public static partial int FPDFAnnot_AppendAttachmentPoints(nint annotation, Quad* points);

    [LibraryImport(Library)]
    public static partial int FPDFAnnot_SetRect(nint annotation, Rect* rect);

    [LibraryImport(Library)]
    public static partial int FPDFAnnot_GetRect(nint annotation, Rect* rect);

    [LibraryImport(Library)]
    public static partial int FPDFAnnot_SetBorder(nint annotation, float horizontal, float vertical, float width);

    [LibraryImport(Library)]
    public static partial int FPDFAnnot_AddInkStroke(nint annotation, Point* points, nuint count);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int FPDFAnnot_SetStringValue(nint annotation, byte* key, string value);

    [LibraryImport(Library)]
    public static partial CULong FPDFAnnot_GetStringValue(nint annotation, byte* key, byte* buffer, CULong length);

    [LibraryImport(Library)]
    public static partial int FPDFAnnot_GetFormFieldType(nint form, nint annotation);

    [LibraryImport(Library)]
    public static partial int FPDFAnnot_GetFormFieldFlags(nint form, nint annotation);

    [LibraryImport(Library)]
    public static partial CULong FPDFAnnot_GetFormFieldName(nint form, nint annotation, byte* buffer, CULong length);

    [LibraryImport(Library)]
    public static partial CULong FPDFAnnot_GetFormFieldValue(nint form, nint annotation, byte* buffer, CULong length);

    [LibraryImport(Library)]
    public static partial int FPDFAnnot_GetOptionCount(nint form, nint annotation);

    [LibraryImport(Library)]
    public static partial CULong FPDFAnnot_GetOptionLabel(nint form, nint annotation, int index, byte* buffer, CULong length);

    [LibraryImport(Library)]
    public static partial int FPDFAnnot_IsChecked(nint form, nint annotation);

    [LibraryImport(Library)]
    public static partial nint FPDFDOC_InitFormFillEnvironment(nint document, FormInfo* info);

    [LibraryImport(Library)]
    public static partial void FPDFDOC_ExitFormFillEnvironment(nint form);

    [LibraryImport(Library)]
    public static partial void FORM_OnAfterLoadPage(nint page, nint form);

    [LibraryImport(Library)]
    public static partial void FORM_OnBeforeClosePage(nint page, nint form);

    [LibraryImport(Library)]
    public static partial int FORM_OnLButtonDown(nint form, nint page, int modifier, double x, double y);

    [LibraryImport(Library)]
    public static partial int FORM_OnLButtonUp(nint form, nint page, int modifier, double x, double y);

    [LibraryImport(Library)]
    public static partial int FORM_SelectAllText(nint form, nint page);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf16)]
    public static partial void FORM_ReplaceSelection(nint form, nint page, string text);

    [LibraryImport(Library)]
    public static partial int FORM_ForceToKillFocus(nint form);

    [LibraryImport(Library)]
    public static partial int FORM_SetFocusedAnnot(nint form, nint annotation);

    [LibraryImport(Library)]
    public static partial int FORM_SetIndexSelected(nint form, nint page, int index, int selected);

    [LibraryImport(Library)]
    public static partial void FPDF_FFLDraw(nint form, nint bitmap, nint page, int x, int y, int width, int height, int rotate, int flags);

    [LibraryImport(Library)]
    public static partial int FPDF_GetFormType(nint document);

    [LibraryImport(Library)]
    public static partial void FPDF_SetFormFieldHighlightAlpha(nint form, byte alpha);

    [LibraryImport(Library)]
    public static partial int FPDF_GetSignatureCount(nint document);

    [LibraryImport(Library)]
    public static partial int FPDFDoc_GetAttachmentCount(nint document);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint FPDFDoc_AddAttachment(nint document, string name);

    [LibraryImport(Library)]
    public static partial nint FPDFDoc_GetAttachment(nint document, int index);

    [LibraryImport(Library)]
    public static partial int FPDFDoc_DeleteAttachment(nint document, int index);

    [LibraryImport(Library)]
    public static partial CULong FPDFAttachment_GetName(nint attachment, byte* buffer, CULong length);

    [LibraryImport(Library)]
    public static partial int FPDFAttachment_SetFile(nint attachment, nint document, byte* contents, CULong length);

    [LibraryImport(Library)]
    public static partial int FPDFAttachment_GetFile(nint attachment, byte* buffer, CULong length, CULong* needed);

    [LibraryImport(Library)]
    public static partial int FPDFPageObj_GetMarkedContentID(nint item);

    [LibraryImport(Library)]
    public static partial nint FPDF_StructTree_GetForPage(nint page);

    [LibraryImport(Library)]
    public static partial void FPDF_StructTree_Close(nint tree);

    [LibraryImport(Library)]
    public static partial int FPDF_StructTree_CountChildren(nint tree);

    [LibraryImport(Library)]
    public static partial nint FPDF_StructTree_GetChildAtIndex(nint tree, int index);

    [LibraryImport(Library)]
    public static partial CULong FPDF_StructElement_GetType(nint element, byte* buffer, CULong length);

    [LibraryImport(Library)]
    public static partial CULong FPDF_StructElement_GetRawType(nint element, byte* buffer, CULong length);

    [LibraryImport(Library)]
    public static partial CULong FPDF_StructElement_GetActualText(nint element, byte* buffer, CULong length);

    [LibraryImport(Library)]
    public static partial CULong FPDF_StructElement_GetAltText(nint element, byte* buffer, CULong length);

    [LibraryImport(Library)]
    public static partial int FPDF_StructElement_CountChildren(nint element);

    [LibraryImport(Library)]
    public static partial nint FPDF_StructElement_GetChildAtIndex(nint element, int index);

    /// <summary>El número del trozo marcado que es ese hijo; -1 si es otra etiqueta.</summary>
    [LibraryImport(Library)]
    public static partial int FPDF_StructElement_GetChildMarkedContentID(nint element, int index);

    [LibraryImport(Library)]
    public static partial int FPDF_StructElement_GetAttributeCount(nint element);

    [LibraryImport(Library)]
    public static partial nint FPDF_StructElement_GetAttributeAtIndex(nint element, int index);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint FPDF_StructElement_Attr_GetValue(nint attribute, string name);

    [LibraryImport(Library)]
    public static partial int FPDF_StructElement_Attr_GetNumberValue(nint value, float* number);

    [LibraryImport(Library)]
    public static partial int FPDF_StructElement_Attr_GetStringValue(nint value, byte* buffer, CULong length, CULong* needed);
}
