using TeXSync.Pdfium;

namespace TeXSync.Formats.Pdf;

/// <summary>Una barra de color o un recuadro con texto dentro.</summary>
/// <param name="Color">El fondo; <c>null</c> si es el del papel.</param>
/// <param name="Line">La línea de alrededor; <c>null</c> si no la tiene.</param>
internal sealed record Panel(PdfBox Box, string? Color, Rule? Line)
{
    /// <summary>La banda de su título, de otro color; <c>null</c> si no lleva.</summary>
    public (double Bottom, string Color)? Title { get; init; }

    /// <summary>Su línea va solo encima y debajo, sin lados.</summary>
    public bool IsOpen { get; init; }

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

    /// <summary>Junta los rectángulos del mismo color y ancho que van uno debajo de otro: Word pinta el fondo de un párrafo renglón a renglón.</summary>
    public static List<(PdfBox Box, string Color)> Stack(IReadOnlyList<(PdfBox Box, string Color)> fills)
    {
        const double same = 0.6;
        var stacked = new List<(PdfBox Box, string Color)>();
        foreach (var fill in fills)
        {
            var at = stacked.FindIndex(s => s.Color == fill.Color && Math.Abs(s.Box.Left - fill.Box.Left) < same && Math.Abs(s.Box.Right - fill.Box.Right) < same
                && fill.Box.Top < s.Box.Bottom + same && s.Box.Top < fill.Box.Bottom + same);
            if (at < 0)
            {
                stacked.Add(fill);
            }
            else
            {
                stacked[at] = (stacked[at].Box.Union(fill.Box), fill.Color);
            }
        }

        return stacked;
    }

    /// <param name="fills">Los rectángulos de color que no resaltan palabras, y los blancos.</param>
    /// <param name="frames">Los rectángulos con línea.</param>
    /// <param name="taken">Las tablas y las figuras.</param>
    public static List<Panel> Find(PdfPage page, IReadOnlyList<(PdfBox Box, string Color)> fills, IReadOnlyList<PdfObject> frames, IReadOnlyList<Rule> rules, IReadOnlyList<PdfBox> taken)
    {
        var panels = new List<Panel>();
        foreach (var (box, color) in fills.Where(f => IsWide(f.Box)))
        {
            Add(new Panel(box, color, null));
        }

        foreach (var frame in frames)
        {
            var edge = frame.LineWidth;
            var box = new PdfBox(frame.Box.Left + edge, frame.Box.Top + edge, frame.Box.Right - edge, frame.Box.Bottom - edge);
            if (IsWide(box))
            {
                Add(new Panel(box, frame.Fill, new Rule(box, frame.Stroke!, edge)));
            }
        }

        // Cuatro rayas que se tocan por las puntas.
        var across = TableFinder.Join(rules.Where(r => r.IsAcross));
        var down = GridFinder.JoinDown(rules.Where(r => r.IsDown));
        foreach (var (top, bottom) in across.SelectMany((a, i) => across.Skip(i + 1).Where(b => Near(a.Box.Left, b.Box.Left) && Near(a.Box.Right, b.Box.Right)).Take(1).Select(b => (a, b))))
        {
            var box = new PdfBox(top.Box.Left, top.Box.Top, top.Box.Right, bottom.Box.Bottom);
            if (IsWide(box) && IsSide(box.Left) && IsSide(box.Right))
            {
                Add(new Panel(box, null, top));
            }

            bool IsSide(double x) => down.Exists(r => Near((r.Box.Left + r.Box.Right) / 2, x) && r.Box.Top < box.Top + Around && r.Box.Bottom > box.Bottom - Around);
        }

        Entitle(panels);
        return [.. panels.Select(p => p with { Color = p.Color == "FFFFFF" ? null : p.Color, Line = taken.Any(t => t.Touches(p.Box)) ? null : p.Line }).Where(p => p.Color is not null || p.Line is not null)];

        static bool Near(double a, double b) => Math.Abs(a - b) < Around;

        // Uno claro sobre otro oscuro que asoma mucho por arriba: lo que asoma es la banda de un título, y lo demás, la línea.
        static void Entitle(List<Panel> panels)
        {
            for (var i = panels.Count - 1; i > 0; i--)
            {
                var own = panels[i];
                var at = panels.FindLastIndex(i - 1, p => p is { Color: { } band, Title: null } && band != own.Color && own is { Color: not null, Title: null } && Near(p.Box.Left, own.Box.Left) && Near(p.Box.Right, own.Box.Right)
                    && Near(p.Box.Bottom, own.Box.Bottom) && own.Box.Top - p.Box.Top is > 8 and < 60 && own.Box.Height > 8);
                if (at < 0)
                {
                    continue;
                }

                var under = panels[at];
                var shown = Math.Clamp((under.Box.Width - own.Box.Width) / 2, 0.25, Around);
                panels[at] = new Panel(under.Box, own.Color, new Rule(under.Box, under.Color!, shown)) { Title = (own.Box.Top, under.Color!) };
                panels.RemoveAt(i);

                // El título puede llevar su propio fondo, distinto del de la línea.
                if (panels.FindIndex(p => p is { Color: not null, Title: null } && Near(p.Box.Left, own.Box.Left) && Near(p.Box.Right, own.Box.Right) && Near(p.Box.Top, under.Box.Top) && Near(p.Box.Bottom, own.Box.Top)) is >= 0 and var name)
                {
                    panels[at] = panels[at] with { Title = (own.Box.Top, panels[name].Color!) };
                    panels.RemoveAt(name);
                    i = Math.Min(i, panels.Count);
                }
            }
        }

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
