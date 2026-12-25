using System.Collections.Immutable;
using Avalonia;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>
/// La regla horizontal, como la de Word: dónde están los márgenes, las sangrías y las tabulaciones del párrafo
/// del cursor, y los cambios que hace arrastrar sus marcas. Las medidas van en unidades de pantalla (DIP) desde
/// el borde izquierdo de la hoja.
/// </summary>
internal sealed partial class DocumentEditor
{
    /// <summary>Marcas de sangría de la regla.</summary>
    public enum IndentMarker
    {
        /// <summary>Triángulo de arriba: solo la primera línea.</summary>
        FirstLine,

        /// <summary>Triángulo de abajo: las demás líneas, sin mover la primera (sangría francesa).</summary>
        Hanging,

        /// <summary>Cuadro de abajo: todo el párrafo, primera línea incluida.</summary>
        Left,

        /// <summary>Triángulo de la derecha.</summary>
        Right,
    }

    /// <summary>Lo que muestra la regla para el párrafo del cursor.</summary>
    /// <param name="Page">Hoja del cursor.</param>
    /// <param name="PageWidth">Ancho de la hoja.</param>
    /// <param name="Left">Borde izquierdo del texto: el margen, la columna o la celda.</param>
    /// <param name="Width">Ancho del texto.</param>
    /// <param name="Margins">Se pueden arrastrar los márgenes de la página (el texto va de margen a margen).</param>
    public readonly record struct RulerState(
        int Page, double PageWidth, double Left, double Width, double LeftIndent, double FirstLine, double RightIndent, ImmutableArray<TabStop> Tabs, bool Margins)
    {
        /// <summary>Posición de una marca de sangría.</summary>
        public double X(IndentMarker marker) => marker switch
        {
            IndentMarker.FirstLine => Left + LeftIndent + FirstLine,
            IndentMarker.Right => Left + Width - RightIndent,
            _ => Left + LeftIndent,
        };

        /// <summary>Posición de una tabulación.</summary>
        public double X(TabStop tab) => Left + Units.FromPoints(tab.Position);
    }

    /// <summary>Estado de la regla, o <c>null</c> sin cursor o fuera del cuerpo (encabezados, notas).</summary>
    public RulerState? Ruler()
    {
        if (CaretLine() is not (var page, { } line) || CurrentParagraphStyle is not { } style || page >= Pages.Length)
        {
            return null;
        }

        var left = line.Origin.X - line.Indent;
        var setup = CurrentPage;
        var margins = _story is null && _note is null && setup.Columns is null
            && Math.Abs(left - Pages[page].Content.Left) < 1 && Math.Abs(line.BoxWidth - Pages[page].Content.Width) < 1;
        return new RulerState(
            page, Pages[page].Size.Width, left, line.BoxWidth, Units.FromPoints(style.LeftIndent), Units.FromPoints(style.FirstLineIndent),
            Units.FromPoints(style.RightIndent), [.. style.Tabs.Where(t => t.Alignment != TabAlignment.Clear)], margins);
    }

    /// <summary>El punto cae en un margen de los lados, a la altura del texto y sin nada seleccionado allí.</summary>
    public bool IsSideMargin(int page, Point point) =>
        page >= 0 && page < Pages.Length && Pages[page].Content is var text && point.Y > text.Top && point.Y < text.Bottom && (point.X < text.Left - 10 || point.X > text.Right + 10)
        && SelectedImageBox(page) is null;

    /// <summary>Paso de las órdenes de sangría: la tabulación predeterminada de Word (1,27 cm).</summary>
    public const double IndentStep = 36;

    /// <summary>Lleva la sangría izquierda al paso siguiente o al anterior; en una lista, cambia de nivel, como en Word.</summary>
    public void StepIndent(int by)
    {
        if (CurrentList is not null)
        {
            ChangeListLevel(by);
            return;
        }

        FormatParagraphs((style, format) => format with { LeftIndent = Step(style.LeftIndent, by) });
    }

    /// <summary>Mete o saca un paso las líneas del párrafo menos la primera (Ctrl+T y Ctrl+Mayús+T).</summary>
    public void StepHanging(int by) => FormatParagraphs((style, format) =>
        format.WithIndents(style, first: Step(-Math.Min(style.FirstLineIndent, 0), by) is > 0 and var hang ? -hang : by < 0 && style.FirstLineIndent > 0 ? style.FirstLineIndent : 0));

    private static double Step(double value, int by) =>
        by > 0 ? (Math.Floor((value / IndentStep) + 1e-6) + 1) * IndentStep : Math.Max((Math.Ceiling((value / IndentStep) - 1e-6) - 1) * IndentStep, 0);

    /// <summary>Lleva una marca de sangría a <paramref name="x"/>, en todos los párrafos de la selección.</summary>
    public void MoveIndent(IndentMarker marker, double x)
    {
        if (Ruler() is not { } ruler)
        {
            return;
        }

        var at = Points(x - ruler.Left);
        var right = Points(ruler.Left + ruler.Width - x);
        FormatParagraphs((style, format) => marker switch
        {
            IndentMarker.FirstLine => format with { FirstLineIndent = Math.Round(at - style.LeftIndent, 2) },
            IndentMarker.Hanging => format with { LeftIndent = at, FirstLineIndent = Math.Round(style.LeftIndent + style.FirstLineIndent - at, 2) },
            IndentMarker.Left => format with { LeftIndent = at, FirstLineIndent = style.FirstLineIndent },
            _ => format with { RightIndent = right },
        });
    }

    /// <summary>Pone una tabulación en <paramref name="x"/> en los párrafos de la selección.</summary>
    public void AddTab(double x, TabAlignment alignment)
    {
        if (Ruler() is { } ruler)
        {
            var stop = new TabStop(Points(x - ruler.Left), alignment);
            FormatParagraphs((style, format) => WithTab(WithoutTab(style, format, stop.Position), stop));
        }
    }

    /// <summary>Mueve una tabulación a <paramref name="x"/>, o la quita si <paramref name="x"/> es <c>null</c>.</summary>
    public void MoveTab(TabStop tab, double? x)
    {
        if (Ruler() is not { } ruler)
        {
            return;
        }

        FormatParagraphs((style, format) =>
        {
            var without = WithoutTab(style, format, tab.Position);
            return x is { } to ? WithTab(without, tab with { Position = Points(to - ruler.Left) }) : without;
        });
    }

    /// <summary>Lleva el margen izquierdo o el derecho de la sección a <paramref name="x"/>.</summary>
    public void MoveMargin(bool right, double x)
    {
        if (Ruler() is not { Margins: true } ruler)
        {
            return;
        }

        var width = Points(ruler.PageWidth);
        var at = Length.FromPoints(Math.Clamp(Points(right ? ruler.PageWidth - x : x), 0, width / 2));
        var outer = right != Pages[ruler.Page].Swapped;
        var gutterAtTop = Document.Binding.GutterAtTop;
        SetPage(page => page with
        {
            // El borde interior del texto incluye el margen de encuadernación.
            Margins = outer ? page.Margins with { Right = at }
                : page.Margins with { Left = gutterAtTop ? at : Length.FromPoints(Math.Max(0, (at - page.Margins.Gutter).Points)) },
        });
    }

    /// <summary>DIP a puntos, redondeados a la décima.</summary>
    private static double Points(double dip) => Math.Round(dip * 72 / Units.DipPerInch, 1);

    private static bool SamePlace(TabStop tab, double position) => Math.Abs(tab.Position - position) < 0.5;

    /// <summary>
    /// Formato sin la tabulación en <paramref name="position"/>: si es propia del párrafo, se quita; si viene del
    /// estilo, se anula con una tabulación <see cref="TabAlignment.Clear"/>, como lo guarda Word.
    /// </summary>
    internal static ParagraphFormat WithoutTab(ParagraphStyle style, ParagraphFormat format, double position)
    {
        var own = format.Tabs.Any(t => SamePlace(t, position) && t.Alignment != TabAlignment.Clear);
        var inherited = !own && style.Tabs.Any(t => SamePlace(t, position) && t.Alignment != TabAlignment.Clear);
        var tabs = format.Tabs.RemoveAll(t => SamePlace(t, position) && t.Alignment != TabAlignment.Clear);
        return format with { Tabs = inherited ? [.. tabs, new TabStop(position, TabAlignment.Clear)] : tabs };
    }

    private static ParagraphFormat WithTab(ParagraphFormat format, TabStop stop) =>
        format with { Tabs = [.. format.Tabs.RemoveAll(t => SamePlace(t, stop.Position)).Add(stop).OrderBy(t => t.Position)] };
}
