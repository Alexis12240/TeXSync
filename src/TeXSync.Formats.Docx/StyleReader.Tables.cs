using System.Collections.Immutable;
using System.Globalization;
using DocumentFormat.OpenXml;
using TeXSync.Model;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace TeXSync.Formats.Docx;

/// <summary>Los estilos de tabla: aire de las celdas y formato de toda la tabla y de sus partes.</summary>
internal static partial class StyleReader
{
    private static TableStyle ReadTable(List<W.Style> chain, (string? Major, string? Minor) theme)
    {
        var whole = new TablePart();
        var parts = ImmutableDictionary.CreateBuilder<TableRegion, TablePart>();
        var margins = default(CellMargins);
        var (rows, columns) = (1, 1);
        foreach (var style in chain)
        {
            var table = style.StyleTableProperties;
            whole = Part(style, theme).Over(whole);
            margins = Margins(table?.GetFirstChild<W.TableCellMarginDefault>()).Or(margins);
            rows = (int?)Measures.Integer(table?.GetFirstChild<W.TableStyleRowBandSize>()?.Val?.InnerText) ?? rows;
            columns = (int?)Measures.Integer(table?.GetFirstChild<W.TableStyleColumnBandSize>()?.Val?.InnerText) ?? columns;
            foreach (var conditional in style.Elements<W.TableStyleProperties>())
            {
                if (Region(conditional.Type?.InnerText) is { } region)
                {
                    parts[region] = Part(conditional, theme).Over(parts.GetValueOrDefault(region) ?? new TablePart());
                }
                else if (conditional.Type?.InnerText == "wholeTable")
                {
                    whole = Part(conditional, theme).Over(whole);
                }
            }
        }

        return new TableStyle(whole, parts.ToImmutable()) { Margins = margins.Or(NoMargins), RowBand = Math.Clamp(rows, 1, 1000), ColumnBand = Math.Clamp(columns, 1, 1000) };
    }

    /// <summary>Word solo deja aire a los lados de las celdas si lo dice un estilo; el de siempre lo trae «Tabla normal».</summary>
    private static CellMargins NoMargins => new() { Left = Length.Zero, Right = Length.Zero };

    private static TableRegion? Region(string? type) => type switch
    {
        "band1Vert" => TableRegion.OddColumns,
        "band2Vert" => TableRegion.EvenColumns,
        "band1Horz" => TableRegion.OddRows,
        "band2Horz" => TableRegion.EvenRows,
        "firstCol" => TableRegion.FirstColumn,
        "lastCol" => TableRegion.LastColumn,
        "firstRow" => TableRegion.FirstRow,
        "lastRow" => TableRegion.LastRow,
        "nwCell" => TableRegion.TopLeft,
        "neCell" => TableRegion.TopRight,
        "swCell" => TableRegion.BottomLeft,
        "seCell" => TableRegion.BottomRight,
        _ => null,
    };

    /// <summary>Lo que define un <c>w:style</c> de tabla o uno de sus <c>w:tblStylePr</c>: tienen los mismos hijos.</summary>
    private static TablePart Part(OpenXmlCompositeElement style, (string? Major, string? Minor) theme)
    {
        OpenXmlCompositeElement? Child(string name) => style.ChildElements.OfType<OpenXmlCompositeElement>().FirstOrDefault(e => e.LocalName == name);
        var (paragraph, run, cell) = (Child("pPr"), Child("rPr"), Child("tcPr"));
        var spacing = paragraph?.GetFirstChild<W.SpacingBetweenLines>();
        var ind = paragraph?.GetFirstChild<W.Indentation>();
        var (before, after, line, exact, minimum) = Spacing(spacing?.Before?.InnerText, spacing?.After?.InnerText, spacing?.Line?.InnerText, spacing?.LineRule?.InnerText, spacing?.BeforeAutoSpacing?.InnerText, spacing?.AfterAutoSpacing?.InnerText);
        var (left, right, first) = Indent(ind?.Left?.Value ?? ind?.Start?.Value, ind?.Right?.Value ?? ind?.End?.Value, ind?.FirstLine?.Value, ind?.Hanging?.Value);
        var look = Apply(Props.Empty, null, run, theme);
        var cells = Measures.Borders(cell?.GetFirstChild<W.TableCellBorders>());
        return new TablePart
        {
            Format = new ParagraphFormat(before, after, line, exact, left, right, first) { MinimumLineHeight = minimum },
            Alignment = paragraph?.GetFirstChild<W.Justification>()?.Val?.InnerText is { } jc ? Alignment(jc) : null,
            FontFamily = look.Font,
            FontSize = look.Size,
            Bold = Toggle(run?.GetFirstChild<W.Bold>()),
            Italic = Toggle(run?.GetFirstChild<W.Italic>()),
            Color = look.Color,
            Shading = cell?.GetFirstChild<W.Shading>()?.Fill?.InnerText is { Length: 6 } fill ? fill : null,
            Borders = cells.Or(Measures.Borders(Child("tblPr")?.GetFirstChild<W.TableBorders>())),
        };
    }

    /// <summary>Aire de <c>w:tblCellMar</c> o <c>w:tcMar</c>.</summary>
    public static CellMargins Margins(OpenXmlCompositeElement? margins)
    {
        Length? Side(string name, string? other = null) => margins?.ChildElements.FirstOrDefault(e => e.LocalName == name || e.LocalName == other) is { } side
            && side.GetAttributes().FirstOrDefault(a => a.LocalName == "type").Value is null or "" or "dxa" or "nil"
                ? Measures.Twips(side.GetAttributes().FirstOrDefault(a => a.LocalName == "w").Value) : null;
        return new CellMargins(Side("left", "start"), Side("top"), Side("right", "end"), Side("bottom"));
    }

    /// <summary>Dónde flota una tabla (<c>w:tblpPr</c>); <c>null</c> si va en el texto.</summary>
    public static FloatingPlacement? Floating(W.TablePositionProperties? position)
    {
        if (position is null)
        {
            return null;
        }

        static AnchorFrame From(string? anchor, AnchorFrame text, AnchorFrame other) => anchor switch { "text" => text, "margin" => AnchorFrame.Margin, "page" => AnchorFrame.Page, _ => other };
        static Length Of(OpenXmlSimpleType? value) => Measures.Twips(value?.InnerText) ?? Length.Zero;
        var x = Drawings.Align(position.TablePositionXAlignment?.InnerText);
        var y = Drawings.Align(position.TablePositionYAlignment?.InnerText);
        return new FloatingPlacement(
            From(position.HorizontalAnchor?.InnerText, AnchorFrame.Column, AnchorFrame.Column), x == PositionAlignment.None ? Of(position.TablePositionX) : null, x,
            From(position.VerticalAnchor?.InnerText, AnchorFrame.Paragraph, AnchorFrame.Page), y == PositionAlignment.None ? Of(position.TablePositionY) : null, y, TextWrap.Square)
        {
            Distance = new WrapMargins(Of(position.LeftFromText), Of(position.TopFromText), Of(position.RightFromText), Of(position.BottomFromText)),
        };
    }

    /// <summary>Partes del estilo que enseña una tabla: de sus atributos o, en archivos antiguos, de su número hexadecimal.</summary>
    public static TableOptions Look(W.TableLook? look)
    {
        if (look is null)
        {
            return default;
        }

        _ = int.TryParse(look.Val?.InnerText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var bits);
        bool Shows(OnOffValue? own, int bit) => own?.Value ?? (bits & bit) != 0;
        return new TableOptions(
            Shows(look.FirstRow, 0x20), Shows(look.LastRow, 0x40), Shows(look.FirstColumn, 0x80), Shows(look.LastColumn, 0x100), Shows(look.NoHorizontalBand, 0x200), Shows(look.NoVerticalBand, 0x400));
    }
}
