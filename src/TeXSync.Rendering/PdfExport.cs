using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Skia.Helpers;
using SkiaSharp;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>
/// Exportar a PDF, como «Guardar como PDF» de Word: las mismas páginas que se ven, dibujadas por el mismo código
/// sobre el lienzo PDF de Skia. El texto sale como texto (se puede buscar y copiar), con las fuentes incrustadas y
/// reducidas a los caracteres usados, y los dibujos como vectores.
/// </summary>
public static class PdfExport
{
    /// <summary>Puntos PDF (1/72 in) por unidad de página (1/96 in).</summary>
    private const float PointsPerUnit = 72f / 96f;

    /// <summary>Escribe el documento como PDF.</summary>
    /// <param name="title">Título de las propiedades del PDF.</param>
    /// <param name="pages">Páginas que exportar, por su índice desde 0 (<c>0..3</c> = las tres primeras); <c>null</c> = todas.</param>
    /// <returns>Número de páginas escritas.</returns>
    public static async Task<int> WriteAsync(Document document, Stream output, string? title = null, Range? pages = null)
    {
        var laidOut = PageLayout.Paginate(document);
        var (offset, count) = (pages ?? Range.All).GetOffsetAndLength(laidOut.Length);
        var metadata = new SKDocumentPdfMetadata
        {
            Title = title ?? string.Empty,
            Creator = "TeXSync",
            Producer = "TeXSync",
            Creation = DateTime.Now,
            Modified = DateTime.Now,

            // Skia escala el contenido por 72 / RasterDpi: con 96, una unidad de página (1/96 in) es justo su tamaño.
            // Las imágenes van incrustadas con su resolución; solo los efectos que no son vectores se rasterizan a 96 ppp.
            RasterDpi = 96,
        };

        using (var pdf = SKDocument.CreatePdf(output, metadata))
        {
            foreach (var page in laidOut.Skip(offset).Take(count))
            {
                var canvas = pdf.BeginPage((float)page.Size.Width * PointsPerUnit, (float)page.Size.Height * PointsPerUnit);
                var visual = new PageVisual(page);
                visual.Measure(page.Size);
                visual.Arrange(new Rect(page.Size));
                await DrawingContextHelper.RenderAsync(canvas, visual, new Rect(page.Size), new Vector(96, 96));

                pdf.EndPage();
            }

            pdf.Close();
        }

        return count;
    }

    /// <summary>Una página como en pantalla, sin el fondo blanco (el papel ya lo es) ni nada de la edición.</summary>
    private sealed class PageVisual(LaidOutPage page) : Control
    {
        protected override Size MeasureOverride(Size availableSize) => page.Size;

        public override void Render(DrawingContext context) => Draw(page, context);
    }

    internal static void Draw(LaidOutPage page, DrawingContext context)
    {
        foreach (var item in page.Decorations)
        {
            item.Draw(context);
        }

        foreach (var item in page.Items)
        {
            item.Draw(context);
        }
    }
}
