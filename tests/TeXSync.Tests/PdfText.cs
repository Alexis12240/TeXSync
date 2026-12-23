using System.Runtime.InteropServices;
using TeXSync.Pdfium;

namespace TeXSync.Tests;

/// <summary>Texto y tamaño de cada página de un PDF, con el PDFium de la app: para comparar el PDF de LaTeX con Word.</summary>
internal static partial class PdfText
{
    public static unsafe List<(double Width, double Height, string Text)> Pages(byte[] pdf)
    {
        using (PdfFile.Open(pdf, out _)) // Inicia PDFium y lo reserva para este hilo.
        {
            fixed (byte* data = pdf)
            {
                var document = FPDF_LoadMemDocument64(data, (nuint)pdf.Length, 0);
                var pages = new List<(double, double, string)>();
                for (var i = 0; i < FPDF_GetPageCount(document); i++)
                {
                    var page = FPDF_LoadPage(document, i);
                    var text = FPDFText_LoadPage(page);
                    var buffer = new char[FPDFText_CountChars(text) + 1];
                    fixed (char* first = buffer)
                    {
                        _ = FPDFText_GetText(text, 0, buffer.Length - 1, first);
                    }

                    pages.Add((FPDF_GetPageWidthF(page), FPDF_GetPageHeightF(page), new string(buffer).TrimEnd('\0')));
                    FPDFText_ClosePage(text);
                    FPDF_ClosePage(page);
                }

                FPDF_CloseDocument(document);
                return pages;
            }
        }
    }

    [LibraryImport("pdfium")]
    private static unsafe partial nint FPDF_LoadMemDocument64(byte* data, nuint size, nint password);

    [LibraryImport("pdfium")]
    private static partial int FPDF_GetPageCount(nint document);

    [LibraryImport("pdfium")]
    private static partial void FPDF_CloseDocument(nint document);

    [LibraryImport("pdfium")]
    private static partial nint FPDF_LoadPage(nint document, int index);

    [LibraryImport("pdfium")]
    private static partial void FPDF_ClosePage(nint page);

    [LibraryImport("pdfium")]
    private static partial float FPDF_GetPageWidthF(nint page);

    [LibraryImport("pdfium")]
    private static partial float FPDF_GetPageHeightF(nint page);

    [LibraryImport("pdfium")]
    private static partial nint FPDFText_LoadPage(nint page);

    [LibraryImport("pdfium")]
    private static partial void FPDFText_ClosePage(nint text);

    [LibraryImport("pdfium")]
    private static partial int FPDFText_CountChars(nint text);

    [LibraryImport("pdfium")]
    private static unsafe partial int FPDFText_GetText(nint text, int start, int count, char* result);
}
