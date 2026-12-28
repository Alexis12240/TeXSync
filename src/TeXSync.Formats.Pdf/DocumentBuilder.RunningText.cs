using System.Collections.Immutable;
using System.Globalization;
using TeXSync.Model;

namespace TeXSync.Formats.Pdf;

/// <summary>El encabezado y el pie: lo que se repite en los márgenes de las páginas.</summary>
internal sealed partial class DocumentBuilder
{
    /// <summary>El número de la primera página del PDF, contando hacia atrás desde las que lo llevan; <c>null</c> si ninguna.</summary>
    private int? _firstNumber;

    /// <summary>
    /// El encabezado y el pie de la mayoría de las páginas de una sección, y la suya con el sitio que ocupan. Si la
    /// primera no los lleva, como una portada, se quedan fuera de ella.
    /// </summary>
    private (PageSetup Page, HeaderSet Headers) WithRunningText(PageSetup setup, bool isFirst)
    {
        (_page, _textWidth) = (setup, (setup.Width - setup.Margins.Left - setup.Margins.Right).Points);
        var pages = _pages.Where(p => IsWide(p) == setup.Width > setup.Height).ToList();
        var (header, footer) = (Common(pages, p => p.Header), Common(pages, p => p.Footer));
        if (header is null && footer is null)
        {
            return (setup, HeaderSet.Empty);
        }

        var headers = new HeaderSet(
            Header: header is null ? null : new HeaderFooter(Story(header, header.Header, isHeader: true)),
            Footer: footer is null ? null : new HeaderFooter(Story(footer, footer.Footer, isHeader: false)),
            TitlePage: isFirst && _pages.Count > 1 && _pages[0].Header.Count == 0 && _pages[0].Footer.Count == 0);
        var margins = setup.Margins;
        var top = header?.Header.Where(r => r.Block is null).Select(r => TopOf(r)).DefaultIfEmpty(margins.Header.Points).Min();
        var bottom = footer?.Footer.Where(r => r.Block is null).Select(r => footer.Height - BottomOf(r)).DefaultIfEmpty(margins.Footer.Points).Min();
        return (setup with
        {
            Margins = margins with
            {
                Header = Length.FromPoints(Math.Clamp(top ?? margins.Header.Points, 5, margins.Top.Points)),
                Footer = Length.FromPoints(Math.Min(Math.Max(bottom ?? margins.Footer.Points, 5), margins.Bottom.Points)),
            },
        }, headers);
    }

    /// <summary>La página cuyo encabezado o pie es el más repetido, sin contar los números.</summary>
    private static PageContent? Common(IEnumerable<PageContent> pages, Func<PageContent, List<Row>> part) =>
        pages.Where(p => part(p).Count > 0)
            .GroupBy(p => string.Join('|', part(p).Select(r => r.Block?.GetType().Name ?? string.Concat(r.Text.Where(c => !char.IsDigit(c))))))
            .MaxBy(g => g.Count())?.First();

    private ImmutableArray<Block> Story(PageContent page, List<Row> rows, bool isHeader)
    {
        var paragraphs = new List<Paragraph>();
        double? bottom = null;
        ImmutableArray<TabStop> tabs = [new TabStop(Math.Round(_textWidth / 2, 1), TabAlignment.Center), new TabStop(Math.Round(_textWidth, 1), TabAlignment.Right)];
        foreach (var row in rows.Where(r => r.Block is null).OrderBy(r => r.Baseline))
        {
            var before = bottom is { } last ? Math.Max(0, Tenths(TopOf(row) - last)) : 0;
            paragraphs.Add(new Paragraph(null, Line(page, row, isHeader)) { Format = ParagraphFormat.None with { SpaceBefore = before, SpaceAfter = 0, Tabs = tabs } });
            bottom = BottomOf(row);
        }

        if (paragraphs.Count == 0)
        {
            paragraphs.Add(new Paragraph(null, []) { Format = ParagraphFormat.None with { SpaceAfter = 0 } });
        }

        // La raya que lo separa del texto es el borde de su último renglón, o del primero en un pie.
        if (rows.Select(r => r.Block).OfType<RulePiece>().FirstOrDefault() is { Rule: var rule })
        {
            var at = isHeader ? paragraphs.Count - 1 : 0;
            var border = new Border(BorderStyle.Solid, rule.Width, rule.Color == "000000" ? null : rule.Color);
            paragraphs[at] = paragraphs[at] with { Format = paragraphs[at].Format with { Borders = isHeader ? new BorderSet(Bottom: border) : new BorderSet(Top: border) } };
        }

        // Los logotipos, donde están en la página.
        foreach (var figure in rows.Select(r => r.Block).OfType<FigurePiece>().Select(f => f.Figure))
        {
            var id = ResourceOf(figure);
            var place = new FloatingPlacement(
                AnchorFrame.Page, Length.FromPoints(figure.Box.Left), PositionAlignment.None, AnchorFrame.Page, Length.FromPoints(figure.Box.Top), PositionAlignment.None, TextWrap.InFrontOfText);
            var logo = new Image(id, Length.FromPoints(figure.Box.Width), Length.FromPoints(figure.Box.Height), place);
            paragraphs[0] = paragraphs[0] with { Inlines = [logo, .. paragraphs[0].Inlines] };
        }

        return [.. paragraphs];
    }

    /// <summary>Un renglón: lo de la izquierda, lo del centro y lo de la derecha, separados por tabulaciones.</summary>
    private ImmutableArray<Inline> Line(PageContent page, Row row, bool isHeader)
    {
        var (left, right) = (_page.Margins.Left.Points - ShiftOf(page), _page.Margins.Left.Points - ShiftOf(page) + _textWidth);
        List<Word>[] sides = [[], [], []];
        foreach (var cell in row.Cells(3))
        {
            var (before, after) = (cell[0].Left - left, right - cell[^1].Right);
            sides[Math.Abs(before - after) is var apart && ((apart < 12 && before > 12) || (apart < _textWidth * 0.06 && before > _textWidth * 0.3)) ? 1 : before <= after ? 0 : 2].AddRange(cell);
        }

        var inlines = ImmutableArray.CreateBuilder<Inline>();
        var side = 0;
        for (var i = 0; i < sides.Length; i++)
        {
            if (sides[i].Count == 0)
            {
                continue;
            }

            if (i > side)
            {
                inlines.Add(new TextRun(new string('\t', i - side)));
                side = i;
            }

            var number = sides[i].FindIndex(w => IsPageNumber(page, w.Text, isHeader));
            if (number < 0)
            {
                inlines.AddRange(Inlines([new Row(sides[i])]).Inlines);
                continue;
            }

            if (number > 0)
            {
                inlines.AddRange(Inlines([new Row(sides[i].Take(number))]).Inlines);
                inlines.Add(new TextRun(" "));
            }

            inlines.AddRange(Inlines([new Row([sides[i][number]])]).Inlines.Select(r => r with { Field = "PAGE" }));
            if (number + 1 < sides[i].Count)
            {
                inlines.Add(new TextRun(" "));
                inlines.AddRange(Inlines([new Row(sides[i].Skip(number + 1))]).Inlines);
            }
        }

        return inlines.ToImmutable();
    }

    /// <summary>¿Es el número que cambia con la página? Está a la misma distancia de su orden en casi todas.</summary>
    private bool IsPageNumber(PageContent page, string text, bool isHeader)
    {
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            return false;
        }

        var offset = _pages.ToList().IndexOf(page) - number;
        var others = _pages.Select((p, i) => (Rows: isHeader ? p.Header : p.Footer, Number: (i - offset).ToString(CultureInfo.InvariantCulture))).Where(p => p.Rows.Count > 0).ToList();
        if (others.Count(p => p.Rows.Exists(r => r.Words.Any(w => w.Text == p.Number))) <= others.Count * 0.6)
        {
            return false;
        }

        _firstNumber = Math.Max(0, -offset);
        return true;
    }
}
