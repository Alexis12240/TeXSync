using System.Text.RegularExpressions;
using TeXSync.Model;
using TeXSync.Pdfium;

namespace TeXSync.Formats.Pdf;

/// <summary>
/// Abre un PDF como documento editable (ADR-0034). Un PDF guarda letras y trazos en su sitio, no párrafos ni tablas: se
/// deducen de cómo está dispuesto. Solo se lee: al guardar, se elige otro formato.
/// </summary>
public static partial class PdfImport
{
    /// <summary>Programas de presentaciones, como firman sus PDF.</summary>
    private static readonly string[] SlideMakers = ["beamer", "powerpoint", "impress", "keynote", "google slides", "presentaci"];

    /// <summary>Los programas de LaTeX, como firman sus PDF: el que lo compone y, en los de antes, el que lo convierte.</summary>
    [GeneratedRegex(@"pdfTeX|Lua(?:HB)?TeX|XeTeX|dvipdfmx?|\bdvips\b|MiKTeX|\bLaTeX\b|^TeX\b|Overleaf", RegexOptions.IgnoreCase)]
    private static partial Regex LatexMakers { get; }

    /// <summary>Las letras de fórmula que solo pone LaTeX: lo delatan si otro programa cambió la firma.</summary>
    [GeneratedRegex(@"^(CM(MI|SY|EX)\d|LMMath(Italic|Symbols|Extension)\d)", RegexOptions.IgnoreCase)]
    private static partial Regex LatexFonts { get; }

    public static Document Load(string path, PdfFonts? fonts = null) => Load(File.ReadAllBytes(path), fonts);

    /// <param name="fonts">Las letras del equipo, para elegir la que más se parece a cada una del PDF.</param>
    public static Document Load(byte[] bytes, PdfFonts? fonts = null)
    {
        using var file = PdfFile.Open(bytes, out var locked)
            ?? throw new InvalidDataException(locked ? "El PDF está protegido con contraseña." : "El PDF está dañado o no es un PDF.");
        var pages = new List<PageContent>();
        for (var number = 1; number <= file.PageCount; number++)
        {
            using var page = file.Page(number);
            pages.Add(page is null ? new PageContent(595, 842, [], IsPicture: false) : PageReader.Read(file, number, page));
        }

        if (pages.Count == 0)
        {
            throw new InvalidDataException("El PDF no tiene páginas.");
        }

        // La forma de la página no dice si es una presentación (ADR-0033): lo dice el programa que lo hizo.
        var maker = file.Info("Creator") + " " + file.Info("Producer");
        var kind = SlideMakers.Any(m => maker.Contains(m, StringComparison.OrdinalIgnoreCase)) ? DocumentKind.Presentation : DocumentKind.Article;
        var letters = pages.SelectMany(p => p.Rows).SelectMany(r => r.Words).SelectMany(w => w.Letters).ToList();
        if (letters.Count(l => l.Glyph.Font.Monospaced) * 2 < letters.Count)
        {
            pages = pages.ConvertAll(p => p with { HasCode = true });
        }

        SeparateRunningText(pages, kind);
        if (kind == DocumentKind.Article)
        {
            pages.ForEach(p => p.Enclose());
        }

        var isLatex = LatexMakers.IsMatch(maker) || letters.Exists(l => LatexFonts.IsMatch(l.Glyph.Font.Name));
        var drawings = pages.SelectMany(p => p.Rows).Count(r => r.Block is FigurePiece { Figure.IsDrawn: true });
        return new DocumentBuilder(file, pages, kind, Declared.Of(pages, file.Outline()), fonts).Build() with
        {
            Origin = new DocumentOrigin(isLatex, isLatex ? drawings : 0),
            Info = new DocumentInfo(file.Info("Title").Trim(), file.Info("Author").Trim(), file.Info("Subject").Trim(), file.Info("Keywords").Trim()),
        };
    }

    /// <summary>Un número, también los romanos de un prólogo.</summary>
    [GeneratedRegex(@"\d+|\b[ivxl]{2,}\b|^[ivxl]$")]
    private static partial Regex Digits { get; }

    /// <summary>
    /// Aparta encabezados, pies y números de página: se repiten en los márgenes de varias páginas y en un texto seguido
    /// quedarían en medio de los párrafos. En una presentación, arriba está el título, que se queda.
    /// </summary>
    private static void SeparateRunningText(List<PageContent> pages, DocumentKind kind)
    {
        // El título de un recuadro puede caer arriba en varias páginas, y no es un encabezado.
        bool InMargin(PageContent page, Row row) => row.Block is null && page.PanelOf(row) is not { Title: not null } && (row.Baseline > page.Height * 0.88 || (kind == DocumentKind.Article && row.Baseline < page.Height * 0.1));
        static string Shape(Row row) => Digits.Replace(row.Text, "#");
        bool IsRepeated<T>(IGrouping<T, T> group) => group.Count() >= (pages.Count > 11 ? 3 : 2);

        // Siempre a la misma altura: los totales de unas tablas también se repiten en los márgenes, pero cada vez en un sitio.
        var margins = pages.SelectMany((p, i) => p.Rows.Where(r => InMargin(p, r)).Select(r => (Page: i, Text: Shape(r), r.Baseline))).ToLookup(r => r.Text, StringComparer.Ordinal);
        bool Repeats(Row row) => margins[Shape(row)].Where(r => Math.Abs(r.Baseline - row.Baseline) < 3).Select(r => r.Page).Distinct().Count() >= (pages.Count > 11 ? 3 : 2);

        // Un encabezado va por encima del texto: si a su altura casi todas las páginas tienen texto suyo, es el primer renglón de
        // las que lo repiten, como el rótulo de varios anexos.
        var tops = pages.Select(p => p.Rows.Where(r => r.Block is null).MinBy(r => r.Baseline)).OfType<Row>().Select(r => (r.Baseline, IsRunning: Shape(r) == "#" || Repeats(r))).ToList();
        bool IsAboveText(Row row) => tops.Where(t => Math.Abs(t.Baseline - row.Baseline) < 3).ToList() is var level && level.Count(t => !t.IsRunning) <= level.Count(t => t.IsRunning);

        // Los logotipos y las rayas de un encabezado, siempre en el mismo sitio.
        static (double, double, double)? Place(PageContent page, Row row) =>
            row.Block is FigurePiece or RulePiece && (row.Baseline < page.Height * 0.16 || row.Top > page.Height * 0.88) ? (Math.Round(row.Left / 4), Math.Round(row.Right / 4), Math.Round(row.Baseline / 4)) : null;
        var logos = pages.SelectMany(p => p.Rows.Select(r => Place(p, r)).Where(b => b is not null).Distinct()).GroupBy(b => b).Where(IsRepeated).Select(g => g.Key).ToHashSet();
        var running = new List<(PageContent Page, Row Row, bool IsHeader)>();
        foreach (var page in pages)
        {
            var (last, isBody) = (double.MinValue, true); // Dónde acaba el texto, y si aún no ha empezado el pie.
            foreach (var r in page.Rows)
            {
                var isRunning = (kind == DocumentKind.Article && Place(page, r) is { } place && logos.Contains(place)) || (InMargin(page, r) && (Shape(r) == "#" || Repeats(r)) && (r.Baseline > page.Height / 2 || IsAboveText(r)));

                // Pegado al texto de encima es su último renglón, como los de unas tablas que se repiten.
                if (isRunning && isBody && r.Block is null && r.Baseline > page.Height / 2 && r.Top - last < r.Size * 0.6 && Shape(r) != "#")
                {
                    isRunning = false;
                }

                isBody = !isRunning || r.Baseline < page.Height / 2;
                last = r.Baseline;
                if (isRunning)
                {
                    running.Add((page, r, r.Baseline < page.Height / 2));
                }
            }
        }

        // Lo que solo llevan unas pocas páginas es texto suyo: como encabezado saldría en todas.
        foreach (var group in running.GroupBy(r => (IsWide: r.Page.Width > r.Page.Height, r.IsHeader)))
        {
            if (group.Select(r => r.Page).Distinct().Count() < pages.Count(p => p.Width > p.Height == group.Key.IsWide) * 0.25)
            {
                continue;
            }

            foreach (var (page, row, isHeader) in group)
            {
                page.Rows.Remove(row);
                (isHeader ? page.Header : page.Footer).Add(row);
            }
        }
    }
}
