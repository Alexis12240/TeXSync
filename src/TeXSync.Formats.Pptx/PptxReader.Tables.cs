using System.Collections.Immutable;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.Pptx;

/// <content>Las tablas, con las partes de su estilo ya aplicadas a cada celda.</content>
internal sealed partial class PptxReader
{
    /// <summary>
    /// «Estilo medio 2 - Énfasis 1», el que PowerPoint da a las tablas nuevas. Lo lleva dentro y no siempre lo escribe en el
    /// archivo.
    /// </summary>
    internal const string DefaultTableStyle = "{5C22544A-7EE6-4342-B048-85BDC9FD1C3A}";

    private static readonly string[] TableSides = ["left", "right", "top", "bottom", "insideH", "insideV"];

    private static XElement DefaultTableStyleParts()
    {
        static XElement Solid(string color, int tint = 0) => new(A + "solidFill", new XElement(A + "schemeClr", new XAttribute("val", color),
            tint == 0 ? null : new XElement(A + "tint", new XAttribute("val", tint))));
        static XElement Fill(string color, int tint = 0) => new(A + "tcStyle", new XElement(A + "fill", Solid(color, tint)));
        static XElement Accent(string name) => new(A + name,
            new XElement(A + "tcTxStyle", new XAttribute("b", "on"), new XElement(A + "schemeClr", new XAttribute("val", "lt1"))), Fill("accent1"));

        var whole = Fill("accent1", 20_000);
        whole.AddFirst(new XElement(A + "tcBdr", TableSides
            .Select(side => new XElement(A + side, new XElement(A + "ln", new XAttribute("w", 12_700), Solid("lt1"))))));
        return new XElement(A + "tblStyle",
            new XElement(A + "wholeTbl", new XElement(A + "tcTxStyle", new XElement(A + "schemeClr", new XAttribute("val", "dk1"))), whole),
            new XElement(A + "band1H", Fill("accent1", 40_000)),
            new XElement(A + "band1V", Fill("accent1", 40_000)),
            Accent("firstCol"), Accent("lastCol"), Accent("firstRow"), Accent("lastRow"));
    }

    private XElement? TableStyle(string? id)
    {
        if (id is null)
        {
            return null;
        }

        _tableStyles ??= (_index.PartOfType("/tableStyles") is { } part ? Part(part) : null) ?? new XElement(A + "tblStyleLst");
        return _tableStyles.Elements(A + "tblStyle").FirstOrDefault(s => (string?)s.Attribute("styleId") == id) ?? (id == DefaultTableStyle ? DefaultTableStyleParts() : null);
    }

    private Table ReadTable(XElement table, Context context)
    {
        var properties = table.Element(A + "tblPr");
        var style = TableStyle(properties?.Element(A + "tableStyleId")?.Value.Trim());
        var grid = (table.Element(A + "tblGrid")?.Elements(A + "gridCol") ?? []).Select(c => DrawingReader.Emu(c, "w") ?? default).ToImmutableArray();
        var rows = table.Elements(A + "tr").ToList();
        bool On(string name) => PptxNames.IsOn(properties?.Attribute(name));

        // Las partes del estilo que tocan a una celda, de la más general a la más concreta.
        IEnumerable<(string Part, XElement Style)> StyleOf(int row, int column)
        {
            var (first, last) = (On("firstRow") && row == 0, On("lastRow") && row == rows.Count - 1);
            var band = On("bandRow") && !first && !last ? (row - (On("firstRow") ? 1 : 0)) % 2 == 0 ? "band1H" : "band2H" : null;
            var stripe = On("bandCol") ? (column - (On("firstCol") ? 1 : 0)) % 2 == 0 ? "band1V" : "band2V" : null;
            string?[] names =
            [
                "wholeTbl", stripe, band, On("lastCol") && column == grid.Length - 1 ? "lastCol" : null,
                On("firstCol") && column == 0 ? "firstCol" : null, last ? "lastRow" : null, first ? "firstRow" : null,
                last && On("lastCol") && column == grid.Length - 1 ? "seCell" : null, last && On("firstCol") && column == 0 ? "swCell" : null,
                first && On("lastCol") && column == grid.Length - 1 ? "neCell" : null, first && On("firstCol") && column == 0 ? "nwCell" : null,
            ];
            return names.OfType<string>().Where(n => style?.Element(A + n) is not null).Select(n => (n, style!.Element(A + n)!));
        }

        var read = ImmutableArray.CreateBuilder<TableRow>();
        for (var r = 0; r < rows.Count; r++)
        {
            var cells = ImmutableArray.CreateBuilder<TableCell>();
            var column = 0;
            foreach (var cell in rows[r].Elements(A + "tc"))
            {
                if (!PptxNames.IsOn(cell.Attribute("hMerge")))
                {
                    cells.Add(ReadCell(cell, StyleOf(r, column), (r == 0, r == rows.Count - 1, column == 0, grid.Length - column), context));
                }

                column++;
            }

            read.Add(Remember(new TableRow(cells.ToImmutable()) { MinHeight = DrawingReader.Emu(rows[r], "h") ?? default }, rows[r], context));
        }

        return Remember(new Table(null, grid, default, read.ToImmutable()), table, context);
    }

    /// <param name="at">Está en la primera o en la última fila, en la primera columna, y cuántas quedan hasta el borde.</param>
    private TableCell ReadCell(XElement cell, IEnumerable<(string Part, XElement Style)> styles, (bool Top, bool Bottom, bool Left, int Remaining) at, Context context)
    {
        var look = context.Look.Text;
        var levels = Defaults(context.Look);
        var drawing = new DrawingReader(context.Look.Colors, (_, _) => null, (_, s) => s);
        string? fill = null;
        var borders = default(BorderSet);
        var span = (int)(Measures.Integer((string?)cell.Attribute("gridSpan")) ?? 1);
        foreach (var (part, style) in styles)
        {
            if (style.Element(A + "tcTxStyle") is { } text)
            {
                var color = look.Color(text.Elements().LastOrDefault(e => e.Name.LocalName.EndsWith("Clr", StringComparison.Ordinal)));
                var (bold, italic) = (Toggle(text, "b"), Toggle(text, "i"));
                levels = [.. levels.Select(l => l with { Color = color ?? l.Color, Bold = bold ?? l.Bold, Italic = italic ?? l.Italic })];
            }

            var aspect = style.Element(A + "tcStyle");
            fill = aspect?.Element(A + "fill") is { } own ? Fill(own)
                : aspect?.Element(A + "fillRef") is { } reference ? look.Color(reference.Elements().FirstOrDefault()) : fill;
            var sides = aspect?.Element(A + "tcBdr");
            // Los bordes de fuera de una parte son los suyos: una fila de encabezado tiene debajo el de abajo, aunque la tabla siga.
            var row = part is "firstRow" or "lastRow" or "band1H" or "band2H" || part.EndsWith("Cell", StringComparison.Ordinal);
            var file = part is "firstCol" or "lastCol" or "band1V" or "band2V" || part.EndsWith("Cell", StringComparison.Ordinal);
            borders = new BorderSet(Side(sides, at.Top || row ? "top" : "insideH"), Side(sides, at.Bottom || row ? "bottom" : "insideH"),
                Side(sides, at.Left || file ? "left" : "insideV"), Side(sides, span >= at.Remaining || file ? "right" : "insideV")).Or(borders);
        }

        var properties = cell.Element(A + "tcPr");
        borders = new BorderSet(Line(properties?.Element(A + "lnT")), Line(properties?.Element(A + "lnB")), Line(properties?.Element(A + "lnL")), Line(properties?.Element(A + "lnR"))).Or(borders);
        if (properties?.Elements().Any(e => e.Name.LocalName.EndsWith("Fill", StringComparison.Ordinal)) == true)
        {
            fill = Fill(properties);
        }

        var body = cell.Element(A + "txBody");
        levels = Over(levels, body?.Element(A + "lstStyle"), look);
        var blocks = body is null ? [] : ReadBody(body, levels, SlideRole.None, context);
        var merge = PptxNames.IsOn(cell.Attribute("vMerge")) ? VerticalMerge.Continue
            : Measures.Integer((string?)cell.Attribute("rowSpan")) is > 1 ? VerticalMerge.Restart : VerticalMerge.None;
        return Remember(new TableCell(blocks.IsEmpty ? [new Paragraph(_styles.Style(levels, 0, SlideRole.None), [])] : blocks, Math.Max(span, 1), merge, borders)
        {
            Shading = fill,
            Padding = (Inset("marL", 91_440), Inset("marT", 45_720), Inset("marR", 91_440), Inset("marB", 45_720)),
            VerticalAlignment = (string?)properties?.Attribute("anchor") switch { "ctr" => CellAlignment.Center, "b" => CellAlignment.Bottom, _ => CellAlignment.Top },
        }, cell, context, levels);

        // Un relleno translúcido deja ver el fondo de la diapositiva.
        string? Fill(XElement holder) => drawing.Fill(holder, null) is { } color
            && Measures.Integer((string?)holder.Element(A + "solidFill")?.Descendants(A + "alpha").FirstOrDefault()?.Attribute("val")) is { } alpha
            ? LinearColor.Over(color, context.Paper ?? context.Look.Colors.GetValueOrDefault("bg1") ?? "FFFFFF", alpha / 100_000.0) : drawing.Fill(holder, null);

        Length Inset(string name, long usual) => new(Measures.Integer((string?)properties?.Attribute(name)) ?? usual);

        static bool? Toggle(XElement text, string name) => (string?)text.Attribute(name) switch { "on" => true, "off" => false, _ => null };

        Border? Side(XElement? sides, string name)
        {
            var side = sides?.Element(A + name);
            return Line(side?.Element(A + "ln")) ?? (side?.Element(A + "lnRef") is { } reference && Measures.Integer((string?)reference.Attribute("idx")) is > 0
                ? new Border(BorderStyle.Solid, 0.75, look.Color(reference.Elements().FirstOrDefault()))
                : null);
        }

        Border? Line(XElement? line)
        {
            if (line?.Element(A + "noFill") is not null)
            {
                return new Border(BorderStyle.None);
            }

            if (line?.Element(A + "solidFill") is not { } solid)
            {
                return null;
            }

            var width = Measures.Integer((string?)line.Attribute("w")) is { } w ? new Length(w).Points : 1;
            var style = (string?)line.Element(A + "prstDash")?.Attribute("val") switch
            {
                null or "solid" => BorderStyle.Solid,
                "dot" or "sysDot" => BorderStyle.Dotted,
                _ => BorderStyle.Dashed,
            };
            return new Border(width > 0 ? style : BorderStyle.None, width, look.Color(solid.Elements().FirstOrDefault()));
        }
    }
}
