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
    /// <param name="pages">Páginas que exportar, por su índice desde 0 y en ese orden; las que no existen se saltan. <c>null</c> = todas.</param>
    /// <returns>Número de páginas escritas.</returns>
    public static async Task<int> WriteAsync(Document document, Stream output, string? title = null, IReadOnlyCollection<int>? pages = null)
    {
        var laidOut = PageLayout.Paginate(document);
        var chosen = (pages ?? [.. Enumerable.Range(0, laidOut.Length)]).Where(i => i >= 0 && i < laidOut.Length).Select(i => laidOut[i]).ToList();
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
            foreach (var page in chosen)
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

        return chosen.Count;
    }

    /// <summary>
    /// Las páginas de un intervalo como el del cuadro Imprimir de Word («1-3, 5, 8-»), por su índice desde 0, en orden y
    /// sin repetir. <c>null</c> si el texto no se entiende o no deja ninguna página.
    /// </summary>
    public static IReadOnlyList<int>? ParsePages(string text, int pageCount)
    {
        ArgumentNullException.ThrowIfNull(text);
        var pages = new SortedSet<int>();
        foreach (var part in text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var bounds = part.Split('-', StringSplitOptions.TrimEntries);
            if (bounds.Length > 2 || !TryPage(bounds[0], 1, out var first) || !TryPage(bounds.Length == 2 ? bounds[1] : bounds[0], pageCount, out var last) || last < first)
            {
                return null;
            }

            for (var page = first; page <= Math.Min(last, pageCount); page++)
            {
                pages.Add(page - 1);
            }
        }

        return pages.Count == 0 ? null : [.. pages];

        static bool TryPage(string value, int empty, out int page)
        {
            page = empty;
            return value.Length == 0 || (int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out page) && page >= 1);
        }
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
