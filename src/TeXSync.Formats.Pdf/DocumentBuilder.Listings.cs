using System.Globalization;
using TeXSync.Model;

namespace TeXSync.Formats.Pdf;

/// <summary>
/// Los listados de código: un párrafo por renglón, con su número como el de una lista, que así ni se copia con el código ni hay que
/// escribirlo, y su sangría en espacios. Sin números, los que van en un recuadro.
/// </summary>
internal sealed partial class DocumentBuilder
{
    /// <summary>Lo que el fondo asoma a la izquierda de los números.</summary>
    private const double Gutter = 3;

    private void PutListing(ListingPiece listing)
    {
        if (_blocks.Count > 0 && _blocks[^1] is Paragraph { Format: { SuppressHyphenation: true, Borders: not null } })
        {
            // Dos listados seguidos se unirían en un solo recuadro.
            Separate();
        }

        var (lines, number, panel) = (listing.Lines, listing.Lines[0].Number, listing.Panel);
        var code = lines[0].Code!;
        var look = FormatOf(code.Words[0].Main, code, plain: false);
        var (up, down) = _fonts.MetricsOf(look.Font ?? _family, false);

        var natural = (Above: up * (look.Size ?? _points), Below: down * (look.Size ?? _points));
        if (number is { } shown)
        {
            // El número está en el mismo renglón: si es más alto que el código, manda él.
            var size = Points(shown.Size, shown.Font);
            var (numberUp, numberDown) = _fonts.MetricsOf(_fonts.Family(shown.Font), false);
            natural = (Math.Max(natural.Above, numberUp * size), Math.Max(natural.Below, numberDown * size));
            _list = _lists.Count + 1;
            var definition = ListDefinition.Default(numbered: true, _list);
            _lists[_list] = definition with
            {
                Levels = definition.Levels.SetItem(0, new ListLevel(NumberFormat.Arabic, "%1", int.Parse(lines[0].Row.Words[0].Text, CultureInfo.InvariantCulture))
                {
                    LeftIndent = Tenths(listing.Left - listing.Edge),
                    FirstLineIndent = Tenths(lines.Min(l => l.Number!.Value.Left) - listing.Left),
                    Font = _fonts.Family(shown.Font),
                    Look = new RunFormat(Size: size, Color: shown.Color == "000000" ? null : shown.Color),
                }),
            };
        }

        var spacing = lines.Count > 1 ? Multiple((lines[^1].Row.Baseline - lines[0].Row.Baseline) / (lines.Count - 1) * _scale / (natural.Above + natural.Below)) : _spacing;
        var (above, below) = Spaced(natural, spacing);

        // Todos sus renglones llevan los mismos bordes: así son un solo recuadro.
        var line = panel?.Line is { } drawn ? new Border(BorderStyle.Solid, drawn.Width, drawn.Color == "000000" ? null : drawn.Color) : panel is null ? null : (Border?)new Border(BorderStyle.Solid, 0.5, panel.Color);
        Border? Side(double room) => line is { } side ? side with { Space = Math.Round(Math.Clamp((room * _scale) - side.WidthPoints, 0, MostSpace)) } : null;
        Border? Edge(double room) => panel is not { IsOpen: true } ? Side(room) : panel.Color is { } fill && Side(room) is { } side ? side with { Color = fill } : null;
        static double Room(Border? border) => border is { } side ? (side.Space ?? 0) + side.WidthPoints : 0;
        var top = lines[0].Row.Baseline - (above / _scale);
        var borders = panel is null ? default : new BorderSet(Side(top - panel.Box.Top), Side(panel.Box.Bottom - lines[^1].Row.Baseline - (below / _scale)), Edge(number is null ? listing.Left - panel.Box.Left : Gutter), Edge(0));
        var width = Row.Spread(lines.Where(l => l.Code is not null).Select(l => l.Code!))?.Pitch ?? (code.Words[0].Main is var letter ? letter.Right - letter.Left : 1);
        foreach (var (at, (row, _, own)) in lines.Index())
        {
            var (first, last) = (at == 0 ? Room(borders.Top) : 0, at == lines.Count - 1 ? Room(borders.Bottom) : 0);
            _next = (row.Baseline - ((above + first) / _scale), above + below + first + last);
            var written = own is null ? default : Inlines([own]);
            var indent = own is null ? 0 : (int)Math.Round((own.Left - listing.Left) / width);
            Put(new Paragraph(null, own is null ? [] : indent > 0 && written.Inlines[0] is TextRun head ? written.Inlines.SetItem(0, head with { Text = new string(' ', indent) + head.Text }) : written.Inlines)
            {
                List = number is null ? null : new ListItem(_list, 0),
                Mark = new RunFormat(Font: look.Font, Size: look.Size),
                Alignment = _isJustified ? ParagraphAlignment.Left : null,
                Format = ParagraphFormat.None with
                {
                    LineSpacing = spacing,
                    LeftIndent = number is null ? Tenths(listing.Left - listing.Edge) : null,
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
