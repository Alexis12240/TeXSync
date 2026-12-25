using TeXSync.Pdfium;

namespace TeXSync.Formats.Pdf;

/// <summary>Una barra de color o un recuadro con texto dentro.</summary>
/// <param name="Color">El fondo; <c>null</c> si es el del papel.</param>
/// <param name="Line">La línea de alrededor; <c>null</c> si no la tiene.</param>
internal sealed record Panel(PdfBox Box, string? Color, Rule? Line)
{
    /// <summary>¿Está ese renglón entero dentro?</summary>
    public bool Holds(Row row) => row.Left > Box.Left - 1 && row.Right < Box.Right + 1 && row.Baseline - (row.Size * 0.3) is var middle && middle > Box.Top && middle < Box.Bottom;
}

/// <summary>
/// Encuentra las barras y los recuadros, que en el documento son el fondo y los bordes de sus párrafos: así su texto se sigue
/// escribiendo como cualquier otro.
/// </summary>
internal static class PanelFinder
{
    /// <summary>Un rectángulo dentro de otro, a esta distancia o menos, es su relleno: el de fuera es la línea.</summary>
    private const double Around = 4;

    /// <param name="shapes">Los trazos que no son de una figura ni resaltan palabras, en el orden en que se pintan.</param>
    /// <param name="frames">De ellos, los rectángulos con línea.</param>
    /// <param name="taken">Las tablas y las figuras.</param>
    public static List<Panel> Find(PdfPage page, IReadOnlyList<PdfObject> shapes, IReadOnlyList<PdfObject> frames, IReadOnlyList<Rule> rules, IReadOnlyList<PdfBox> taken)
    {
        var panels = new List<Panel>();
        foreach (var shape in shapes.Where(s => s.Fill is not null || frames.Contains(s)))
        {
            var edge = frames.Contains(shape) ? shape.LineWidth : 0;
            var box = new PdfBox(shape.Box.Left + edge, shape.Box.Top + edge, shape.Box.Right - edge, shape.Box.Bottom - edge);
            if (IsWide(box))
            {
                Add(new Panel(box, shape.Fill, edge > 0 ? new Rule(box, shape.Stroke!, edge) : null));
            }
        }

        // Cuatro rayas que se tocan por las puntas.
        var across = TableFinder.Join(rules.Where(r => r.IsAcross));
        foreach (var (top, bottom) in across.SelectMany((a, i) => across.Skip(i + 1).Where(b => Near(a.Box.Left, b.Box.Left) && Near(a.Box.Right, b.Box.Right)).Take(1).Select(b => (a, b))))
        {
            var box = new PdfBox(top.Box.Left, top.Box.Top, top.Box.Right, bottom.Box.Bottom);
            if (IsWide(box) && IsSide(box.Left) && IsSide(box.Right))
            {
                Add(new Panel(box, null, top));
            }

            bool IsSide(double x) => rules.Any(r => r.IsDown && Near((r.Box.Left + r.Box.Right) / 2, x) && r.Box.Top < box.Top + Around && r.Box.Bottom > box.Bottom - Around);
        }

        return [.. panels.Select(p => p with { Color = p.Color == "FFFFFF" ? null : p.Color, Line = taken.Any(t => t.Touches(p.Box)) ? null : p.Line }).Where(p => p.Color is not null || p.Line is not null)];

        static bool Near(double a, double b) => Math.Abs(a - b) < Around;

        // Ni una mancha pequeña ni el marco de toda la página.
        bool IsWide(PdfBox box) => box.Width > page.Width * 0.2 && box.Height is > 6 && box.Height < page.Height * 0.7;

        void Add(Panel panel)
        {
            var (at, box) = (panels.FindLastIndex(p => Near(p.Box.Left, panel.Box.Left) && Near(p.Box.Right, panel.Box.Right) && Near(p.Box.Top, panel.Box.Top) && Near(p.Box.Bottom, panel.Box.Bottom)), panel.Box);
            if (at < 0)
            {
                panels.Add(panel);
                return;
            }

            // El mismo rectángulo, primero su fondo y luego su línea, o uno claro sobre otro oscuro que asoma alrededor.
            var under = panels[at];
            var shown = (under.Box.Width - box.Width + under.Box.Height - box.Height) / 4;
            panels[at] = new Panel(under.Box, panel.Color ?? under.Color, panel.Line ?? under.Line ?? (panel.Color is not null && under.Color is { } dark && shown > 0.15 ? new Rule(under.Box, dark, shown) : null));
        }
    }
}
