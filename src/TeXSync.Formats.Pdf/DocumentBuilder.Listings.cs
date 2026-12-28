using System.Globalization;
using TeXSync.Model;

namespace TeXSync.Formats.Pdf;

/// <summary>
/// Los listados de código: un párrafo por renglón, con su número como el de una lista, que así ni se copia con el código ni hay que
/// escribirlo, y su sangría en espacios.
/// </summary>
internal sealed partial class DocumentBuilder
{
    /// <summary>Lo que el fondo asoma a la izquierda de los números.</summary>
    private const double Gutter = 3;

    private void PutListing(ListingPiece listing)
    {
        if (_blocks.Count > 0 && _blocks[^1] is Paragraph { List: not null, Format.Shading: not null })
        {
            // Dos listados seguidos se unirían en un solo recuadro.
            Separate();
        }

        var (lines, number, panel) = (listing.Lines, listing.Lines[0].Number, listing.Panel);
        var code = lines[0].Code!;
        var look = FormatOf(code.Words[0].Main, code, plain: false);
        var (up, down) = _fonts.MetricsOf(look.Font ?? _family, false);
        var natural = (Above: up * (look.Size ?? _points), Below: down * (look.Size ?? _points));
        var spacing = lines.Count > 1 ? Multiple((lines[^1].Row.Baseline - lines[0].Row.Baseline) / (lines.Count - 1) * _scale / (natural.Above + natural.Below)) : _spacing;
        var (above, below) = Spaced(natural, spacing);
        var start = lines.Min(l => l.Number.Left);
        _list = _lists.Count + 1;
        var definition = ListDefinition.Default(numbered: true, _list);
        var family = _fonts.Family(number.Font);
        _lists[_list] = definition with
        {
            Levels = definition.Levels.SetItem(0, new ListLevel(NumberFormat.Arabic, "%1", int.Parse(lines[0].Row.Words[0].Text, CultureInfo.InvariantCulture))
            {
                LeftIndent = Tenths(listing.Left - listing.Edge),
                FirstLineIndent = Tenths(start - listing.Left),
                Look = new RunFormat(Font: family, Size: Points(number.Size, number.Font), Color: number.Color == "000000" ? null : number.Color),
            }),
        };

        // Todos sus renglones llevan los mismos bordes: así son un solo recuadro.
        var line = panel?.Line is { } drawn ? new Border(BorderStyle.Solid, drawn.Width, drawn.Color == "000000" ? null : drawn.Color) : panel is null ? null : (Border?)new Border(BorderStyle.Solid, 0.5, panel.Color);
        Border? Side(double room) => line is { } side ? side with { Space = Math.Round(Math.Clamp((room * _scale) - side.WidthPoints, 0, MostSpace)) } : null;
        static double Room(Border? border) => border is { } side ? (side.Space ?? 0) + side.WidthPoints : 0;
        var top = lines[0].Row.Baseline - (above / _scale);
        var borders = panel is null ? default : new BorderSet(Side(top - panel.Box.Top), Side(panel.Box.Bottom - lines[^1].Row.Baseline - (below / _scale)), Side(Gutter), Side(0));
        var width = code.Words[0].Main is var letter ? letter.Right - letter.Left : 1;
        foreach (var (at, (row, _, own)) in lines.Index())
        {
            var (first, last) = (at == 0 ? Room(borders.Top) : 0, at == lines.Count - 1 ? Room(borders.Bottom) : 0);
            _next = (row.Baseline - ((above + first) / _scale), above + below + first + last);
            var written = own is null ? default : Inlines([own]);
            var indent = own is null ? 0 : (int)Math.Round((own.Left - listing.Left) / width);
            Put(new Paragraph(null, own is null ? [] : indent > 0 && written.Inlines[0] is TextRun head ? written.Inlines.SetItem(0, head with { Text = new string(' ', indent) + head.Text }) : written.Inlines)
            {
                List = new ListItem(_list, 0),
                Mark = new RunFormat(Font: look.Font, Size: look.Size),
                Alignment = _isJustified ? ParagraphAlignment.Left : null,
                Format = ParagraphFormat.None with
                {
                    LineSpacing = spacing,
                    RightIndent = panel is null ? null : Tenths(listing.Right - panel.Box.Right),
                    Shading = panel?.Color,
                    Borders = borders,
                    SuppressHyphenation = true,
                },
            });
        }

        Close();
    }
}
