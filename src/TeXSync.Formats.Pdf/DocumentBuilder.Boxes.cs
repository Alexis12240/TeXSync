using System.Collections.Immutable;
using TeXSync.Model;

namespace TeXSync.Formats.Pdf;

/// <summary>Los recuadros con título, listas o fórmulas: una tabla de una columna, con una fila para el título y otra para lo demás.</summary>
internal sealed partial class DocumentBuilder
{
    /// <summary>Lee lo que hay dentro de cada recuadro, con el número de su página.</summary>
    private readonly Dictionary<Panel, Func<Column, List<Piece>>> _readers = new(ReferenceEqualityComparer.Instance);

    private Table BoxOf(BoxPiece piece)
    {
        var (panel, box) = (piece.Panel, piece.Panel.Box);
        var texts = piece.Title.Concat(piece.Body).ToList();
        Border? line = panel.Line is { } drawn ? new Border(BorderStyle.Solid, Math.Max(0.25, drawn.Width * _scale), drawn.Color == "000000" ? null : drawn.Color) : null;
        var air = Math.Clamp(texts.Min(r => r.Left) - box.Left, 0, MostSpace);
        var right = Math.Min(box.Right, texts.Max(r => r.Right) is var end && end > box.Right - air + 0.5 ? end : box.Right - air);
        var split = panel.Title?.Bottom ?? box.Top;
        var isShort = box.Height < _page.Height.Points * 0.3;
        var rows = ImmutableArray.CreateBuilder<TableRow>();
        if (panel.Title is { } title)
        {
            rows.Add(RowOf(piece.Title, box.Top, split, title.Color, new BorderSet(Top: line, Left: line, Right: line)));
        }

        rows.Add(RowOf(piece.Body, split, box.Bottom, panel.Color, new BorderSet(panel.Title is null ? line : null, line, line, line)));
        return new Table(null, [Length.FromPoints(box.Width * _scale)], default, rows.ToImmutable())
        {
            Indent = Length.FromPoints((box.Left * _scale) - _textLeft),
            Margins = new CellMargins(Left: Length.FromPoints(Tenths(air)), Right: Length.FromPoints(Tenths(box.Right - right))),
        };

        TableRow RowOf(IReadOnlyList<Row> own, double top, double bottom, string? color, BorderSet borders) => new([new TableCell(Inside(panel, new Column(own, box.Left + air, right), top, isTitle: top < split), Borders: borders) { Shading = color }])
        {
            MinHeight = Length.FromPoints(Tenths(bottom - top - ((line?.WidthPoints ?? 0) * (panel.Title is null ? 2 : 1)))),
            KeepTogether = isShort,
        };
    }

    /// <summary>
    /// Los bloques de una celda, hechos como los de fuera y con el espacio entre ellos ya puesto: el primero lo lleva encima, y los
    /// demás, detrás del anterior.
    /// </summary>
    private ImmutableArray<Block> Inside(Panel panel, Column column, double top, bool isTitle)
    {
        var (from, next, breaks, pageTop, room, beside, left, width, spacing) = (_blocks.Count, _next, _breaks, _pageTop, _room, _beside, _textLeft, _textWidth, _spacing);

        // En una banda no cabe más que un renglón sencillo, por abierto que vaya el texto.
        double? single = isTitle && _spacing > 1 ? 1 : null;
        _spacing = single ?? _spacing;
        (_breaks, _pageTop, _room, _textLeft, _textWidth) = (false, null, null, column.Left * _scale, (column.Right - column.Left) * _scale);
        Close();
        foreach (var read in _readers[panel](column))
        {
            // El número de un título («3. Ejemplo») es suyo, con su letra y su color: no empieza una lista.
            var piece = isTitle && read is TextPiece { Marker: not null } text ? text with { Marker = null } : read;
            _next = (Extent(piece).Top, HeightOf(piece));
            Add(piece);
        }

        Close();
        var (blocks, places) = (_blocks.Skip(from).ToList(), _places.Skip(from).ToList());
        _blocks.RemoveRange(from, _blocks.Count - from);
        _places.RemoveRange(from, _places.Count - from);
        (_next, _breaks, _pageTop, _room, _beside, _textLeft, _textWidth, _spacing) = (next, breaks, pageTop, room, beside, left, width, spacing);

        var reached = top;
        for (var i = 0; i < blocks.Count; i++)
        {
            var gap = Math.Round(Math.Clamp((places[i].Top ?? reached) - reached, 0, 300) * 20) / 20;
            if (i > 0 && blocks[i - 1] is Paragraph above)
            {
                blocks[i - 1] = above with { Format = above.Format with { SpaceAfter = gap } };
            }

            if (i == 0 && blocks[0] is Table && gap > 1)
            {
                // Una tabla no lleva espacio encima: lo hace un párrafo vacío.
                blocks.Insert(0, new Paragraph(null, []) { Format = ParagraphFormat.None with { ExactLineHeight = gap, SpaceBefore = 0, SpaceAfter = 0 } });
                places.Insert(0, new Place(reached, gap, null));
            }
            else if (blocks[i] is Paragraph own)
            {
                blocks[i] = own with { Format = own.Format with { SpaceBefore = i > 0 && blocks[i - 1] is Paragraph ? 0 : gap, SpaceAfter = 0, LineSpacing = own.Format.LineSpacing ?? single, KeepWithNext = isTitle ? true : own.Format.KeepWithNext } };
            }

            reached = Math.Max(reached, places[i].Top ?? reached) + places[i].Height;
        }

        // Una celda acaba siempre en un párrafo.
        if (blocks.Count == 0 || blocks[^1] is Table)
        {
            blocks.Add(new Paragraph(null, []) { Format = ParagraphFormat.None with { ExactLineHeight = 1, SpaceBefore = 0, SpaceAfter = 0 } });
        }

        return [.. blocks];
    }
}
