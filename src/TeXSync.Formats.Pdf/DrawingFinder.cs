using System.Text.RegularExpressions;
using TeXSync.Pdfium;

namespace TeXSync.Formats.Pdf;

/// <summary>
/// Encuentra los dibujos hechos de trazos y letras, como los diagramas y las gráficas de LaTeX, enteros y con sus rótulos: las cajas,
/// las flechas y lo que dicen no significan nada por separado.
/// </summary>
internal static partial class DrawingFinder
{
    [GeneratedRegex(@"^(Figura|Figure|Fig\.)\s*\d", RegexOptions.IgnoreCase)]
    private static partial Regex Caption { get; }

    /// <summary>Un trozo de renglón.</summary>
    private readonly record struct Label(PdfBox Box, bool IsBody, bool IsCaption, bool IsTitle);

    /// <summary>
    /// ¿Es un dibujo un grupo de trazos que se tocan? Lo dicen sus flechas y rayas en diagonal, que no hay en una tabla ni en un
    /// recuadro, y las cuadrículas de casillas de color, casi cuadradas, con las que se pinta una matriz.
    /// </summary>
    public static bool IsDrawing(IReadOnlyList<PdfObject> items)
    {
        if (items.Count < 3)
        {
            return false;
        }

        // La punta de una flecha: pequeña, y pintada o al final de una raya.
        var tips = items.Count(i => i.Kind == PdfObjectKind.Path && !i.IsBox && (i.Curved ? i.Box is { Width: > 2 and < 12, Height: > 2 and < 12 } && (i.Fill is not null || items.Any(l => l is { Curved: false, Stroke: not null } && EndsAt(l, i.Box)))
            : i.Stroke is not null && i.IsOblique && i.Box.Width - i.LineWidth > 4 && i.Box.Height - i.LineWidth > 4));
        var tiles = items.Where(i => i is { IsBox: true, Fill: not (null or "FFFFFF"), Box: { Width: > 8 and < 32, Height: > 8 and < 32 } } && i.Box.Width / i.Box.Height is > 0.75 and < 1.34).ToList();
        return tips > 0 || (tiles.Count >= 4 && tiles.Select(t => Math.Round(t.Box.Left)).Distinct().Count() > 1 && tiles.Select(t => Math.Round(t.Box.Top)).Distinct().Count() > 1);
    }

    private static bool EndsAt(PdfObject line, PdfBox tip) => Math.Min(line.Box.Width, line.Box.Height) - line.LineWidth < TableFinder.Thin
        && (tip.Contains((line.Box.Left + line.Box.Right) / 2, line.Box.Top) || tip.Contains((line.Box.Left + line.Box.Right) / 2, line.Box.Bottom)
            || tip.Contains(line.Box.Left, (line.Box.Top + line.Box.Bottom) / 2) || tip.Contains(line.Box.Right, (line.Box.Top + line.Box.Bottom) / 2));

    /// <summary>
    /// Alarga cada dibujo hasta sus rótulos: lo que tiene pegado y, si lleva pie de figura, todo lo que hay hasta él. Los que comparten
    /// pie son uno.
    /// </summary>
    /// <param name="turned">Los rótulos girados.</param>
    /// <param name="others">Los demás grupos de trazos.</param>
    public static List<PdfBox> WithLabels(IReadOnlyList<PdfBox> drawings, IEnumerable<Row> rows, IEnumerable<PdfBox> turned, IReadOnlyList<PdfBox> others)
    {
        const double above = 12, beside = 10, title = 26;
        if (drawings.Count == 0)
        {
            return [];
        }

        var cells = rows.SelectMany(r => r.Cells().Select(c => (Box: new PdfBox(c[0].Left, r.Baseline - (r.Size * 0.75), c[^1].Right, r.Baseline + (r.Size * 0.22)), Words: c, IsTitle: !r.Cells().Any(o => o.Any(w => w.Text.Contains('='))) && c.Any(w => w.Text.Count(char.IsLetter) > 2)))).ToList();

        // Donde empieza el texto seguido: lo que empieza ahí es del texto, por corto que sea.
        var margins = cells.Where(c => c.Words.Count > 4).GroupBy(c => Math.Round(c.Box.Left)).Where(g => g.Count() > 1).Select(g => g.First().Box.Left).ToList();
        var labels = cells.ConvertAll(c => Caption.IsMatch(string.Join(' ', c.Words.Take(2).Select(w => w.Text))) is var isCaption
            ? new Label(c.Box, isCaption || c.Words.Count(w => w.Text.Count(char.IsLetter) > 1) > 5 || margins.Exists(m => Math.Abs(m - c.Box.Left) < 1.5), isCaption, c.IsTitle) : default);
        labels.AddRange(turned.Select(t => new Label(t, false, false, true)));
        var whole = drawings.Select(Attach).ToList();
        foreach (var caption in labels.Where(l => l.IsCaption))
        {
            var over = whole.FindAll(d => d.Bottom < caption.Box.Top + 4 && d.Left < caption.Box.Right && caption.Box.Left < d.Right);
            var (left, right) = (over.Append(caption.Box).Min(d => d.Left), over.Append(caption.Box).Max(d => d.Right));
            bool IsIn(PdfBox box) => (box.Left + box.Right) / 2 is var middle && middle > left && middle < right;
            var last = labels.Where(l => l.IsBody && l.Box.Bottom < caption.Box.Top + 1 && IsIn(l.Box) && !over.Exists(d => d.Contains((l.Box.Left + l.Box.Right) / 2, (l.Box.Top + l.Box.Bottom) / 2))).Select(l => l.Box.Bottom).DefaultIfEmpty(0).Max();
            over.RemoveAll(d => d.Top < last - 2);
            if (over.Count == 0)
            {
                continue;
            }

            whole.RemoveAll(over.Contains);
            var all = over.Aggregate((a, b) => a.Union(b));
            whole.Add(labels.Where(l => !l.IsBody && IsIn(l.Box) && l.Box.Top > last - 2 && l.Box.Bottom > all.Top - (l.IsTitle ? title : above) && l.Box.Bottom < caption.Box.Top + 2).Aggregate(all, (box, label) => box.Union(label.Box)));
        }

        // Lo que alcanza de otros trazos, como la caja a la que apunta una flecha, entra entero.
        return Merge(whole.ConvertAll(d => others.Where(o => o.Touches(d) && o.Top > d.Top - above && o.Bottom < d.Bottom + above).Aggregate(d, (all, o) => all.Union(o))));

        PdfBox Attach(PdfBox drawing)
        {
            for (var before = default(PdfBox); before != drawing;)
            {
                before = drawing;
                foreach (var label in labels.Where(l => !l.IsBody))
                {
                    var (dx, dy) = (Math.Max(label.Box.Left - drawing.Right, drawing.Left - label.Box.Right), Math.Max(label.Box.Top - drawing.Bottom, drawing.Top - label.Box.Bottom));
                    drawing = (dx < 0 && dy < above) || (dy < 0 && dx < beside) ? drawing.Union(label.Box) : drawing;
                }
            }

            return drawing;
        }
    }

    private static List<PdfBox> Merge(List<PdfBox> boxes)
    {
        var merged = new List<PdfBox>();
        foreach (var box in boxes)
        {
            var all = box;
            for (var at = merged.FindIndex(m => m.Touches(all)); at >= 0; at = merged.FindIndex(m => m.Touches(all)))
            {
                all = all.Union(merged[at]);
                merged.RemoveAt(at);
            }

            merged.Add(all);
        }

        return merged;
    }
}
