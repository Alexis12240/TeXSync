using TeXSync.Model;
using TeXSync.Pdfium;

namespace TeXSync.Formats.Pdf;

/// <summary>Las barras de color y los recuadros: el fondo y los bordes de sus párrafos.</summary>
internal sealed partial class DocumentBuilder
{
    /// <summary>Lo que el fondo de un párrafo sobresale de su texto si no lleva borde a ese lado.</summary>
    private const double Beyond = 1.5;

    /// <summary>La separación más grande entre un borde y su texto que guarda Word.</summary>
    private const double MostSpace = 31;

    /// <summary>El recuadro de cada texto que está en uno.</summary>
    private readonly Dictionary<TextPiece, Panel> _panels = new(ReferenceEqualityComparer.Instance);

    /// <summary>Los de la página que se lee, con las sangrías y los bordes que los dejan en su sitio.</summary>
    private readonly Dictionary<Panel, Fitted> _fitted = new(ReferenceEqualityComparer.Instance);

    /// <summary>El estilo del título que se escribe: su letra solo dice lo que cambia de él.</summary>
    private ParagraphStyle? _heading;

    /// <param name="Left">Dónde empieza su texto, y <paramref name="Right"/>, dónde acaba, en puntos del PDF.</param>
    private sealed record Fitted(double Left, double Right, BorderSet Borders, TextPiece First, TextPiece Last);

    private void FindPanels(IEnumerable<(PageContent Page, TextPiece Text)> texts)
    {
        foreach (var (page, text) in texts)
        {
            if (page.PanelOf(text.Rows[0]) is { } panel && text.Rows.TrueForAll(r => ReferenceEquals(page.PanelOf(r), panel)))
            {
                _panels[text] = panel;
            }
        }
    }

    /// <summary>
    /// Mide los recuadros de una página. El aire entre el rectángulo y el texto es la separación de los bordes, que en una barra sin
    /// línea son de su mismo color. Todos sus párrafos llevan los mismos, y así Word los une en uno solo.
    /// </summary>
    private void Fit(List<Piece> pieces)
    {
        _fitted.Clear();
        foreach (var group in pieces.OfType<TextPiece>().Where(_panels.ContainsKey).GroupBy(t => _panels[t], ReferenceEqualityComparer.Instance))
        {
            var (panel, texts) = ((Panel)group.Key!, group.ToList());
            var box = panel.Box;
            var plain = texts.Where(t => !t.IsCentered && !t.IsRight).SelectMany(t => t.Rows).ToList();
            var air = plain.Count == 0 ? 6 : Math.Clamp(plain.Min(r => r.Left) - box.Left, 0, MostSpace);
            var right = Math.Min(box.Right, Math.Max(box.Right - air, plain.Select(r => r.Right + 1).DefaultIfEmpty(0).Max()));
            var (first, last) = (Measure(texts[0].Rows, TitleOf(texts[0])), Measure(texts[^1].Rows, TitleOf(texts[^1])));
            var line = panel.Line is { } drawn ? new Border(BorderStyle.Solid, drawn.Width, drawn.Color == "000000" ? null : drawn.Color) : new Border(BorderStyle.Solid, 0.5, panel.Color);

            // Lo que haya del texto al rectángulo; sin línea y sin sitio, no hace falta.
            Border? Side(double room) => panel.Line is null && room * _scale < line.WidthPoints ? null
                : line with { Space = Math.Round(Math.Clamp((room * _scale) - line.WidthPoints, 0, MostSpace)) };
            _fitted[panel] = new Fitted(box.Left + air, right, new BorderSet(Side(first.Top - box.Top), Side(box.Bottom - last.Top - last.Height), Side(air - Beyond), Side(box.Right - right - Beyond)), texts[0], texts[^1]);
        }
    }

    /// <summary>Pone un párrafo de texto, con el fondo y los bordes de su recuadro si está en uno.</summary>
    private void Put(TextPiece text, Paragraph paragraph)
    {
        if (!_panels.TryGetValue(text, out var panel) || !_fitted.TryGetValue(panel, out var fitted))
        {
            Put(paragraph);
            return;
        }

        static double Room(Border? border) => border is { } side ? (side.Space ?? 0) + side.WidthPoints : 0;
        var above = ReferenceEquals(fitted.First, text) ? Room(fitted.Borders.Top) : 0;
        _next = (_next.Top - above, _next.Height + above + (ReferenceEquals(fitted.Last, text) ? Room(fitted.Borders.Bottom) : 0));
        var format = paragraph.Format with { Shading = panel.Color, Borders = fitted.Borders };
        Put(paragraph with
        {
            Format = paragraph.List is not null ? format : format with
            {
                LeftIndent = Tenths(fitted.Left - text.Left) + Math.Max(0, -(format.FirstLineIndent ?? 0)),
                RightIndent = Tenths(text.Edge - fitted.Right),
            },
        });
    }
}
