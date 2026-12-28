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
/// reducidas a los caracteres usados, y los dibujos como vectores. Los vínculos se pueden pulsar: los de una dirección
/// la abren y los de un marcador (también los de la tabla de contenido) llevan a su sitio en el PDF.
/// </summary>
public static class PdfExport
{
    /// <summary>Puntos PDF (1/72 in) por unidad de página (1/96 in).</summary>
    private const float PointsPerUnit = 72f / 96f;

    /// <summary>Escribe el documento como PDF.</summary>
    /// <param name="title">Título de las propiedades del PDF, si el documento no tiene el suyo.</param>
    /// <param name="pages">Páginas que exportar, por su índice desde 0 y en ese orden; las que no existen se saltan. <c>null</c> = todas.</param>
    /// <returns>Número de páginas escritas.</returns>
    public static Task<int> WriteAsync(Document document, Stream output, string? title = null, IReadOnlyCollection<int>? pages = null) =>
        WriteAsync(PrintSheet.Arrange(document, pages, 1), output, title, document.Kind, document.Info);

    /// <summary>Escribe hojas ya dispuestas (<see cref="PrintSheet.Arrange(Document, IReadOnlyCollection{int}?, int)"/>) como PDF, una por página.</summary>
    /// <param name="kind">Queda en las propiedades del PDF, para que al abrirlo se sepa qué era (ADR-0034).</param>
    /// <returns>Número de páginas del PDF.</returns>
    public static async Task<int> WriteAsync(IReadOnlyList<PrintSheet> sheets, Stream output, string? title = null, DocumentKind kind = DocumentKind.Article, DocumentInfo? info = null)
    {
        ArgumentNullException.ThrowIfNull(sheets);
        var metadata = new SKDocumentPdfMetadata
        {
            Title = info?.Title is { Length: > 0 } own ? own : title ?? string.Empty,
            Author = info?.Author ?? string.Empty,
            Subject = info?.Subject ?? string.Empty,
            Keywords = info?.Keywords ?? string.Empty,
            Creator = kind == DocumentKind.Presentation ? "TeXSync (presentación)" : "TeXSync",
            Producer = "TeXSync",
            Creation = DateTime.Now,
            Modified = DateTime.Now,

            // Skia escala el contenido por 72 / RasterDpi: con 96, una unidad de página (1/96 in) es justo su tamaño.
            // Las imágenes van incrustadas con su resolución; solo los efectos que no son vectores se rasterizan a 96 ppp.
            RasterDpi = 96,

            // Sin decirlo sería 0, y las fotos saldrían a cuadros. A 95 no se distinguen de las originales y no pesan de más.
            EncodingQuality = 95,
        };

        var headings = new List<PdfOutline.Entry>();
        using var buffer = new MemoryStream();
        using (var pdf = SKDocument.CreatePdf(buffer, metadata))
        {
            foreach (var (sheet, index) in sheets.Select((sheet, index) => (sheet, index)))
            {
                headings.AddRange(Headings(sheet, index));
                var canvas = pdf.BeginPage(Math.Max((float)sheet.Size.Width * PointsPerUnit, 1), Math.Max((float)sheet.Size.Height * PointsPerUnit, 1)); // Skia no da lienzo a una hoja sin tamaño.
                var visual = new SheetVisual(sheet);
                visual.Measure(sheet.Size);
                visual.Arrange(new Rect(sheet.Size));
                await DrawingContextHelper.RenderAsync(canvas, visual, new Rect(sheet.Size), new Vector(96, 96));
                Annotate(canvas, sheet);

                pdf.EndPage();
            }

            pdf.Close();
        }

        var bytes = PdfOutline.Add(buffer.ToArray(), headings, [.. sheets.Select(s => s.Size.Height * PointsPerUnit)]);
        output.Write(bytes); // De una vez: el lienzo de Skia ya escribía así, y sin bucle de mensajes (TeXSync.Render) una espera no volvería.
        return sheets.Count;
    }

    /// <summary>
    /// Los vínculos de la hoja como zonas que se pulsan y sus marcadores como destinos con nombre, en el sitio de cada
    /// página en la hoja. El texto de las formas giradas no lleva vínculos.
    /// </summary>
    private static void Annotate(SKCanvas canvas, PrintSheet sheet)
    {
        foreach (var (page, transform) in sheet.Pages)
        {
            foreach (var line in Lines(page.Items.Concat(page.Header.Items).Concat(page.Footer.Items)))
            {
                foreach (var (box, target) in line.LinkBoxes())
                {
                    var area = box.TransformToAABB(transform);
                    var rect = new SKRect((float)area.Left, (float)area.Top, (float)area.Right, (float)area.Bottom);
                    if (target.StartsWith('#'))
                    {
                        canvas.DrawLinkDestinationAnnotation(rect, target[1..]);
                    }
                    else
                    {
                        canvas.DrawUrlAnnotation(rect, target);
                    }
                }

                foreach (var (at, name) in line.AnchorPoints())
                {
                    var point = at.Transform(transform);
                    canvas.DrawNamedDestinationAnnotation(new SKPoint((float)point.X, (float)point.Y), name);
                }
            }
        }
    }

    /// <summary>Los títulos de una hoja, en puntos desde su esquina de arriba a la izquierda, para los marcadores del PDF.</summary>
    private static IEnumerable<PdfOutline.Entry> Headings(PrintSheet sheet, int index)
    {
        foreach (var (page, transform) in sheet.Pages)
        {
            foreach (var line in Lines(page.Items))
            {
                if (line.Heading is var (level, title))
                {
                    var at = line.Bounds.TopLeft.Transform(transform);
                    yield return new PdfOutline.Entry(index, at.X * PointsPerUnit, at.Y * PointsPerUnit, level, title);
                }
            }
        }
    }

    /// <summary>Las líneas de texto de unos elementos de página, también las de las formas sin girar y las notas.</summary>
    private static IEnumerable<TextPrimitive> Lines(IEnumerable<Primitive> items)
    {
        foreach (var item in items)
        {
            var inner = item switch
            {
                TextPrimitive line => [line],
                ShapePrimitive { Angle: 0 } shape => Lines(shape.Items),
                NotesPrimitive notes => Lines(notes.Items),
                _ => [],
            };
            foreach (var line in inner)
            {
                yield return line;
            }
        }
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

    /// <summary>Una hoja como en pantalla, sin el fondo blanco (el papel ya lo es) ni nada de la edición.</summary>
    private sealed class SheetVisual(PrintSheet sheet) : Control
    {
        protected override Size MeasureOverride(Size availableSize) => sheet.Size;

        public override void Render(DrawingContext context) => sheet.Draw(context);
    }
}
