using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>
/// Una hoja de papel para imprimir: una página del documento o, con varias páginas por hoja, varias reducidas en
/// cuadrícula, como el «Páginas por hoja» de Word. Una hoja sin páginas sale en blanco.
/// </summary>
public sealed class PrintSheet
{
    internal PrintSheet(Size size, ImmutableArray<(LaidOutPage Page, Matrix Transform)> pages) => (Size, Pages) = (size, pages);

    /// <summary>Tamaño del papel, en unidades de página (1/96 in).</summary>
    public Size Size { get; }

    internal ImmutableArray<(LaidOutPage Page, Matrix Transform)> Pages { get; }

    /// <summary>Números de página (desde 1) que lleva la hoja.</summary>
    public IReadOnlyList<int> Numbers { get; private init; } = [];

    /// <summary>Una hoja en blanco del mismo papel, para dejar sin imprimir el dorso de la última al imprimir a doble cara.</summary>
    public PrintSheet Blank() => new(Size, []);

    /// <summary>Los valores que admite «Páginas por hoja».</summary>
    public static IReadOnlyList<int> PerSheetChoices { get; } = [1, 2, 4, 6, 8, 16];

    /// <summary>
    /// Las hojas que salen al imprimir el documento: las páginas elegidas (índices desde 0; <c>null</c> = todas) en orden,
    /// de <paramref name="perSheet"/> en <paramref name="perSheet"/>.
    /// </summary>
    public static IReadOnlyList<PrintSheet> Arrange(Document document, IReadOnlyCollection<int>? pages, int perSheet) =>
        PrintPages.Of(document).Arrange(pages, perSheet);

    /// <summary>Hojas de <paramref name="perSheet"/> páginas; el papel es el de la primera página de cada hoja.</summary>
    internal static IReadOnlyList<PrintSheet> Arrange(ImmutableArray<LaidOutPage> laidOut, IReadOnlyCollection<int>? pages, int perSheet)
    {
        var chosen = (pages ?? [.. Enumerable.Range(0, laidOut.Length)]).Where(i => i >= 0 && i < laidOut.Length).ToList();
        var (columns, rows) = Grid(perSheet);
        var sheets = new List<PrintSheet>();
        for (var start = 0; start < chosen.Count; start += columns * rows)
        {
            var group = chosen.Skip(start).Take(columns * rows).ToList();
            var paper = laidOut[group[0]].Size;
            if (columns * rows == 1)
            {
                sheets.Add(new PrintSheet(paper, [(laidOut[group[0]], Matrix.Identity)]) { Numbers = [group[0] + 1] });
                continue;
            }

            // Cada página, reducida a su celda y centrada en ella, con un poco de margen entre celdas; por filas.
            var margin = 0.25 * 96;
            var (cellWidth, cellHeight) = ((paper.Width - (2 * margin)) / columns, (paper.Height - (2 * margin)) / rows);
            var placed = ImmutableArray.CreateBuilder<(LaidOutPage, Matrix)>();
            for (var i = 0; i < group.Count; i++)
            {
                var page = laidOut[group[i]];
                var scale = Math.Min((cellWidth - 8) / page.Size.Width, (cellHeight - 8) / page.Size.Height);
                var x = margin + ((i % columns) * cellWidth) + ((cellWidth - (page.Size.Width * scale)) / 2);
                var y = margin + ((i / columns) * cellHeight) + ((cellHeight - (page.Size.Height * scale)) / 2);
                placed.Add((page, Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(x, y)));
            }

            sheets.Add(new PrintSheet(paper, placed.ToImmutable()) { Numbers = [.. group.Select(i => i + 1)] });
        }

        return sheets;
    }

    /// <summary>
    /// Impresión manual a doble cara, como la de Word: primero las caras de delante (hojas 1, 3, 5...) y, tras voltear el
    /// montón, los dorsos (2, 4, 6...) en el mismo orden. Las copias van seguidas en cada pasada; si una copia acaba en
    /// una hoja impar, su dorso sale en blanco para que la copia siguiente no caiga detrás.
    /// </summary>
    public static (IReadOnlyList<PrintSheet> Fronts, IReadOnlyList<PrintSheet> Backs) ManualDuplex(IReadOnlyList<PrintSheet> sheets, int copies)
    {
        ArgumentNullException.ThrowIfNull(sheets);
        var (fronts, backs) = (new List<PrintSheet>(), new List<PrintSheet>());
        for (var copy = 0; copy < Math.Max(copies, 1); copy++)
        {
            for (var i = 0; i < sheets.Count; i += 2)
            {
                fronts.Add(sheets[i]);
                backs.Add(i + 1 < sheets.Count ? sheets[i + 1] : sheets[i].Blank());
            }
        }

        // La última hoja del todo no necesita dorso.
        if (backs.Count > 0 && backs[^1].Pages.IsEmpty)
        {
            backs.RemoveAt(backs.Count - 1);
        }

        return (fronts, backs);
    }

    /// <summary>Columnas y filas de la cuadrícula en un papel vertical.</summary>
    private static (int Columns, int Rows) Grid(int perSheet) => perSheet switch
    {
        <= 1 => (1, 1),
        2 => (1, 2),
        <= 4 => (2, 2),
        <= 6 => (2, 3),
        <= 8 => (2, 4),
        _ => (4, 4),
    };

    /// <summary>Dibuja la hoja a su tamaño, sin el fondo (el papel ya es blanco).</summary>
    internal void Draw(DrawingContext context)
    {
        foreach (var (page, transform) in Pages)
        {
            using (context.PushTransform(transform))
            using (context.PushClip(new Rect(page.Size)))
            {
                page.Draw(context);
            }

            if (Pages.Length > 1)
            {
                // El borde de cada página reducida, para distinguirlas en la hoja.
                context.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromRgb(0xBB, 0xBB, 0xBB)), 0.5), new Rect(page.Size).TransformToAABB(transform));
            }
        }
    }
}

/// <summary>Las páginas del documento ya maquetadas, para disponerlas en hojas varias veces sin volver a maquetarlo.</summary>
public sealed class PrintPages
{
    private readonly ImmutableArray<LaidOutPage> _pages;

    private PrintPages(ImmutableArray<LaidOutPage> pages) => _pages = pages;

    /// <summary>Maqueta el documento como al imprimirlo.</summary>
    public static PrintPages Of(Document document) => new(PageLayout.Paginate(document));

    /// <summary>Las de un PDF, dibujadas como están.</summary>
    public static PrintPages Of(PdfView pdf) => new(pdf.AsPages());

    /// <summary>Número de páginas.</summary>
    public int Count => _pages.Length;

    /// <summary>Las hojas con las páginas elegidas (índices desde 0; <c>null</c> = todas), de <paramref name="perSheet"/> en <paramref name="perSheet"/>.</summary>
    public IReadOnlyList<PrintSheet> Arrange(IReadOnlyCollection<int>? pages, int perSheet) => PrintSheet.Arrange(_pages, pages, perSheet);
}

/// <summary>
/// Vista previa de una hoja: el papel blanco con su sombra, reducido a lo que quepa. Con <see cref="FillsWidth"/>, el papel
/// ocupa todo el ancho y lo que no quepa a lo alto se corta, para enseñar el principio de la página.
/// </summary>
public sealed class SheetPreview : Control
{
    private PrintSheet? _sheet;

    /// <summary>El papel llena el ancho del control, sin sombra.</summary>
    public bool FillsWidth { get; init; }

    /// <summary>La hoja no se pudo dibujar: queda en blanco, o hasta donde llegó.</summary>
    internal bool Failed { get; private set; }

    /// <summary>La hoja que se muestra; <c>null</c> deja la vista vacía.</summary>
    public PrintSheet? Sheet
    {
        get => _sheet;
        set
        {
            _sheet = value;
            Failed = false;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    protected override Size MeasureOverride(Size availableSize) =>
        FillsWidth && _sheet is { } sheet && double.IsFinite(availableSize.Width)
            ? new Size(availableSize.Width, Math.Min(availableSize.Width * sheet.Size.Height / sheet.Size.Width, availableSize.Height))
            : base.MeasureOverride(availableSize);

    public override void Render(DrawingContext context)
    {
        if (_sheet is not { } sheet || Bounds.Width < 16 || Bounds.Height < 16)
        {
            return;
        }

        if (FillsWidth)
        {
            var whole = Bounds.Width / sheet.Size.Width;
            using (context.PushClip(new Rect(Bounds.Size)))
            using (context.PushTransform(Matrix.CreateScale(whole, whole)))
            {
                context.FillRectangle(Brushes.White, new Rect(0, 0, sheet.Size.Width, Math.Max(sheet.Size.Height, Bounds.Height / whole)));
                Paint(context, sheet);
            }

            return;
        }

        var scale = Math.Min((Bounds.Width - 16) / sheet.Size.Width, (Bounds.Height - 16) / sheet.Size.Height);
        var (width, height) = (sheet.Size.Width * scale, sheet.Size.Height * scale);
        var origin = new Point((Bounds.Width - width) / 2, (Bounds.Height - height) / 2);
        context.FillRectangle(new SolidColorBrush(Color.FromArgb(0x40, 0, 0, 0)), new Rect(origin.X + 3, origin.Y + 3, width, height));
        context.FillRectangle(Brushes.White, new Rect(origin, new Size(width, height)));
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(origin.X, origin.Y)))
        using (context.PushClip(new Rect(sheet.Size)))
        {
            Paint(context, sheet);
        }
    }

    /// <summary>
    /// Es solo una vista previa: si algo del documento no se puede dibujar, no puede llevarse la app por delante. Con el más
    /// reciente en el inicio, ni siquiera se podría abrir.
    /// </summary>
    [SuppressMessage("Design", "CA1031", Justification = "Lo que falle al dibujar un documento ajeno no se puede prever.")]
    private void Paint(DrawingContext context, PrintSheet sheet)
    {
        if (Failed)
        {
            return;
        }

        try
        {
            sheet.Draw(context);
        }
        catch (Exception exception)
        {
            Failed = true;
            Trace.TraceError($"Vista previa: {exception}");
        }
    }
}
