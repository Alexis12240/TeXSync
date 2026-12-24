using Avalonia;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>
/// Alto de los renglones con dibujos, espacios o saltos y sitio de las tablas con espacio entre celdas, comparados con lo que
/// mide Word (en puntos) en documentos con Arial de 10 puntos.
/// </summary>
public sealed class WordLineTests
{
    public WordLineTests() => Headless.Start();

    private static string Run(string text, int size = 20) => $"<w:r><w:rPr><w:sz w:val=\"{size}\"/></w:rPr><w:t xml:space=\"preserve\">{text}</w:t></w:r>";

    private static string Break(int size) => $"<w:r><w:rPr><w:sz w:val=\"{size}\"/></w:rPr><w:br/></w:r>";

    private static string Rule(string height, int size) =>
        $"<w:r><w:rPr><w:sz w:val=\"{size}\"/></w:rPr><w:pict xmlns:v=\"urn:schemas-microsoft-com:vml\" xmlns:o=\"urn:schemas-microsoft-com:office:office\"><v:rect style=\"width:0;height:{height}pt\" o:hr=\"t\" fillcolor=\"#808080\"/></w:pict></w:r>";

    private static List<(double X, double Y, string Text)> Lines(Document document) =>
        [.. PageLayout.Paginate(document)[0].Items.OfType<TextPrimitive>().Select(t => ((t.Origin.X + t.Line.Start) * 72 / 96, (t.Origin.Y + t.Line.Baseline) * 72 / 96, string.Concat(t.Line.TextRuns.Select(r => r.Text.ToString())).Trim()))
            .Where(t => t.Item3.Length > 0)];

    /// <summary>Lo que bajan los renglones «a» y «b» entre los que va <paramref name="between"/>.</summary>
    private static double Step(string between, int mode = 15) =>
        Lines(OfficeLayoutTests.Load(OfficeLayoutTests.P("a") + $"<w:p>{between}</w:p>" + OfficeLayoutTests.P("b"), mode: mode)) is var lines
            ? lines.Last(l => l.Text == "b").Y - lines.First(l => l.Text == "a").Y : 0;

    [Theory]
    [InlineData("1.5", 16, 20.7)]
    [InlineData("1.5", 40, 34.5)]
    [InlineData("9", 16, 25.5)]
    public void A_horizontal_rule_keeps_two_and_a_half_points_around_it(string height, int size, double step) => Assert.Equal(step, Step(Rule(height, size)), 0.2);

    [Fact]
    public void A_bookmark_between_paragraphs_takes_no_room() =>
        Assert.Equal(11.5, Lines(OfficeLayoutTests.Load(OfficeLayoutTests.P("a") + "<w:bookmarkStart w:id=\"1\" w:name=\"x\"/><w:bookmarkEnd w:id=\"1\"/>" + OfficeLayoutTests.P("b"))) is var lines ? lines[1].Y - lines[0].Y : 0, 0.1);

    /// <summary>Word solo corta en espacios y guiones: ni antes de un paréntesis ni con el espacio del final.</summary>
    [Fact]
    public void A_line_does_not_break_before_a_parenthesis_nor_with_the_last_space()
    {
        var text = string.Join(' ', Enumerable.Repeat("palabra", 13));
        var lines = PageLayout.Paginate(OfficeLayoutTests.Load(OfficeLayoutTests.P(text + " final.(4)Temporalidad y más")))[0].Items.OfType<TextPrimitive>().ToList();
        Assert.Equal(text.Length + 1, lines[1].First);

        for (var room = -4; room < 12; room++)
        {
            var right = 9360 - (int)(lines[0].Line.Width * 15) + 40 - (room * 10);
            var page = PageLayout.Paginate(OfficeLayoutTests.Load($"<w:p><w:pPr><w:ind w:right=\"{right}\"/></w:pPr>{Run(text + " ")}</w:p>"))[0];
            Assert.All(page.Items.OfType<TextPrimitive>(), line => Assert.True(line.Line.Width > 1));
        }
    }

    /// <summary>Un símbolo insertado se ve, y su renglón mide lo que pide su fuente (12,25 puntos en Symbol de 10) y no la que lo dibuja.</summary>
    [Theory]
    [InlineData("Symbol", "F061", "α")]
    [InlineData("Symbol", "F0B3", "≥")]
    [InlineData("Symbol", "F0E5", "∑")]
    [InlineData("Symbol", "F094", "□")]
    [InlineData("Wingdings", "F0FC", "✓")]
    [InlineData("Arial", "2603", "\u2603")]
    public void An_inserted_symbol_is_shown(string font, string code, string shown)
    {
        var symbol = $"<w:p><w:r><w:sym w:font=\"{font}\" w:char=\"{code}\"/></w:r></w:p>";
        var document = OfficeLayoutTests.Load(symbol + symbol + symbol);
        var lines = Lines(document);
        Assert.Equal([shown, shown, shown], lines.Select(l => l.Text));
        if (font == "Symbol")
        {
            Assert.Equal(12.25, lines[2].Y - lines[1].Y, 0.1);
        }
    }

    /// <summary>Hay programas que escriben estilos sin identificador ni tipo: Word los busca por su nombre.</summary>
    [Fact]
    public void A_style_without_an_id_is_found_by_its_name()
    {
        var document = OfficeLayoutTests.Load("<w:p><w:pPr><w:pStyle w:val=\"Vacia\"/></w:pPr><w:r><w:t>a</w:t></w:r></w:p>",
            "<w:style><w:name w:val=\"Vacia\"/><w:basedOn w:val=\"Normal\"/><w:rPr><w:sz w:val=\"2\"/></w:rPr></w:style>");
        Assert.Equal(1, document.Styles.Resolve((Paragraph)document.Blocks[0]).FontSize);
    }

    /// <summary>Lo que sobresalen los efectos de una imagen en línea y el borde de su fragmento le hacen sitio en el renglón.</summary>
    [Fact]
    public void An_image_in_line_makes_room_for_its_effects_and_its_border()
    {
        var plain = new Image("x", Length.FromPoints(40), Length.FromPoints(30));
        static (Rect Box, double Bottom) Lay(Image image)
        {
            var items = PageLayout.Paginate(new Document([new Paragraph(null, [image]), new Paragraph(null, [new TextRun("a")])]))[0].Items;
            return (items.OfType<ImagePrimitive>().Single().Box, items.OfType<TextPrimitive>().Last().Origin.Y);
        }

        var (box, bottom) = Lay(plain);
        var (moved, lower) = Lay(plain with { Room = new WrapMargins(Length.FromPoints(1.5), Length.Zero, Length.Zero, Length.FromPoints(0.75)), Border = new Border(BorderStyle.Solid, 0.75) });

        Assert.Equal(box.Size, moved.Size);
        Assert.Equal((3, 1), (moved.X - box.X, moved.Y - box.Y));
        Assert.Equal(3, lower - bottom, 0.01);
    }

    /// <summary>Dos tablas seguidas son una: en la página siguiente se repite el encabezado de la primera.</summary>
    [Fact]
    public void Two_tables_in_a_row_share_the_header_of_the_first()
    {
        static string Table(string first, string rest) => $"<w:tbl><w:tblPr/><w:tblGrid><w:gridCol w:w=\"2000\"/></w:tblGrid><w:tr><w:trPr><w:tblHeader/></w:trPr><w:tc>{OfficeLayoutTests.P(first)}</w:tc></w:tr>"
            + string.Concat(Enumerable.Repeat($"<w:tr><w:tc>{OfficeLayoutTests.P(rest)}</w:tc></w:tr>", 40)) + "</w:tbl>";
        var pages = PageLayout.Paginate(OfficeLayoutTests.Load(Table("Uno", "a") + Table("Dos", "b")));

        Assert.Equal("Uno", string.Concat(Assert.IsType<RepeatedPrimitive>(pages[1].Items.First(i => i is RepeatedPrimitive)).Items.OfType<TextPrimitive>().SelectMany(t => t.Line.TextRuns).Select(r => r.Text.ToString())).Trim());
    }

    /// <summary>El alto mínimo de una fila no cuenta los márgenes de sus celdas; el exacto suma el de arriba.</summary>
    [Theory]
    [InlineData("", 26.1)]
    [InlineData(" w:hRule=\"exact\"", 20.1)]
    public void The_height_of_a_row_leaves_out_the_margins_of_its_cells(string rule, double step)
    {
        static string Row(string height, string text) => $"<w:tr><w:trPr><w:trHeight w:val=\"282\"{height}/></w:trPr><w:tc><w:tcPr><w:tcW w:w=\"2000\" w:type=\"dxa\"/></w:tcPr>{OfficeLayoutTests.P(text)}</w:tc></w:tr>";
        var table = "<w:tbl><w:tblPr><w:tblCellMar><w:top w:w=\"120\" w:type=\"dxa\"/><w:bottom w:w=\"120\" w:type=\"dxa\"/></w:tblCellMar></w:tblPr><w:tblGrid><w:gridCol w:w=\"2000\"/></w:tblGrid>" + Row(rule, "a") + Row(rule, "b") + "</w:tbl>";
        var lines = Lines(OfficeLayoutTests.Load(table));

        Assert.Equal(step, lines[1].Y - lines[0].Y, 0.15);
    }

    /// <summary>Los bordes que una fila pone en lugar de los de su tabla, y uno doble, que ocupa el triple.</summary>
    [Fact]
    public void A_row_has_its_own_borders()
    {
        static string Row(string own, string text) => $"<w:tr>{own}<w:tc><w:tcPr><w:tcW w:w=\"2000\" w:type=\"dxa\"/></w:tcPr>{OfficeLayoutTests.P(text)}</w:tc></w:tr>";
        var table = "<w:tbl><w:tblPr><w:tblBorders><w:top w:val=\"double\" w:sz=\"8\"/><w:insideH w:val=\"single\" w:sz=\"8\"/></w:tblBorders></w:tblPr><w:tblGrid><w:gridCol w:w=\"2000\"/></w:tblGrid>"
            + Row(string.Empty, "a") + Row("<w:tblPrEx><w:tblBorders><w:insideH w:val=\"none\"/><w:bottom w:val=\"none\"/></w:tblBorders></w:tblPrEx>", "b") + "</w:tbl>";
        var document = OfficeLayoutTests.Load(OfficeLayoutTests.P("x") + table + OfficeLayoutTests.P("y"));
        var borders = PageLayout.Paginate(document)[0].Items.OfType<LinePrimitive>().ToList();

        Assert.Equal([BorderStyle.DoubleLine, BorderStyle.Solid], borders.Where(b => b.Border.IsVisible).Select(b => b.Border.Style));
        var lines = Lines(document);
        Assert.Equal(11.5 + 3, lines[1].Y - lines[0].Y, 0.15);
        Assert.Equal(BorderStyle.None, document.Blocks.OfType<Table>().Single().Rows[1].Borders.InsideHorizontal!.Value.Style);
    }

    [Fact]
    public void A_hidden_paragraph_does_not_separate_its_neighbours()
    {
        const string Hidden = "<w:p><w:pPr><w:rPr><w:vanish/></w:rPr></w:pPr></w:p>";
        var lines = Lines(OfficeLayoutTests.Load(OfficeLayoutTests.P("a", "<w:spacing w:after=\"280\"/>") + Hidden + OfficeLayoutTests.P("b", "<w:spacing w:before=\"240\"/>")));

        Assert.Equal(25.5, lines[1].Y - lines[0].Y, 0.1);
    }

    /// <summary>Un borde de párrafo pide su separación y su grosor; el sombreado, nada.</summary>
    [Theory]
    [InlineData("<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"DDEEFF\"/>", 23)]
    [InlineData("<w:pBdr><w:bottom w:val=\"single\" w:sz=\"4\" w:space=\"0\"/></w:pBdr>", 23.5)]
    [InlineData("<w:pBdr><w:top w:val=\"single\" w:sz=\"24\" w:space=\"1\"/></w:pBdr>", 27)]
    [InlineData("<w:pBdr><w:top w:val=\"single\" w:sz=\"8\" w:space=\"10\"/><w:bottom w:val=\"single\" w:sz=\"8\" w:space=\"10\"/></w:pBdr>", 45)]
    public void A_paragraph_border_asks_for_its_space_and_its_width(string properties, double step) =>
        Assert.Equal(step, Lines(OfficeLayoutTests.Load(OfficeLayoutTests.P("a") + OfficeLayoutTests.P("x", properties) + OfficeLayoutTests.P("b"))) is var lines ? lines[2].Y - lines[0].Y : 0, 0.15);

    /// <summary>El borde de una fila se suma a su margen de arriba; el que solo pone la de encima cabe en él.</summary>
    [Theory]
    [InlineData("top", 55, 4, 17.5)]
    [InlineData("bottom", 55, 4, 17)]
    [InlineData("bottom", 0, 4, 12)]
    [InlineData("bottom", 55, 24, 17.25)]
    [InlineData("top", 55, 24, 20)]
    public void The_border_of_the_row_above_fits_in_the_top_margin(string side, int margin, int size, double step)
    {
        var row = $"<w:tr><w:tc><w:tcPr><w:tcW w:w=\"4000\" w:type=\"dxa\"/><w:tcBorders><w:{side} w:val=\"single\" w:sz=\"{size}\"/></w:tcBorders></w:tcPr>{OfficeLayoutTests.P("x")}</w:tc></w:tr>";
        var table = $"<w:tbl><w:tblPr><w:tblCellMar><w:top w:w=\"{margin}\" w:type=\"dxa\"/><w:bottom w:w=\"{margin}\" w:type=\"dxa\"/></w:tblCellMar></w:tblPr><w:tblGrid><w:gridCol w:w=\"4000\"/></w:tblGrid>{row}{row}{row}</w:tbl>";
        var lines = Lines(OfficeLayoutTests.Load(table));

        Assert.Equal(step, lines[2].Y - lines[1].Y, 0.15);
    }

    /// <summary>La letra de la viñeta sube la línea lo que sube la suya, aunque se dibuje con otra, y no la baja.</summary>
    [Theory]
    [InlineData("Symbol", "\uF0B7", "", 12.2)]
    [InlineData("Symbol", "\uF0B7", "<w:sz w:val=\"28\"/>", 16)]
    [InlineData("Wingdings", "\uF06C", "", 11.5)]
    [InlineData("Courier New", "o", "", 11.5)]
    public void A_bullet_makes_its_line_taller_above(string font, string bullet, string size, double step)
    {
        var numbering = $"<w:abstractNum w:abstractNumId=\"0\"><w:lvl w:ilvl=\"0\"><w:start w:val=\"1\"/><w:numFmt w:val=\"bullet\"/><w:lvlText w:val=\"{bullet}\"/><w:lvlJc w:val=\"left\"/><w:pPr><w:ind w:left=\"720\" w:hanging=\"360\"/></w:pPr><w:rPr><w:rFonts w:ascii=\"{font}\" w:hAnsi=\"{font}\"/>{size}</w:rPr></w:lvl></w:abstractNum><w:num w:numId=\"1\"><w:abstractNumId w:val=\"0\"/></w:num>";
        var lines = Lines(OfficeLayoutTests.Load(OfficeLayoutTests.P("a") + OfficeLayoutTests.P("b", "<w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"1\"/></w:numPr>") + OfficeLayoutTests.P("c"), numbering: numbering));

        Assert.Equal(step, lines[1].Y - lines[0].Y, 0.2);
        Assert.Equal(11.5, lines[2].Y - lines[1].Y, 0.2);
    }

    [Fact]
    public void Spaces_do_not_make_a_line_taller()
    {
        Assert.Equal(23, Step(Run("x") + Run(" ", 48)), 0.2);
        Assert.Equal(23, Step(Run(" ", 48) + Run("x")), 0.2);
        Assert.Equal(23, Step(Run(" ", 48)), 0.2);
        Assert.Equal(23, Step("<w:r><w:rPr><w:sz w:val=\"48\"/></w:rPr><w:tab/></w:r>"), 0.2);
    }

    [Fact]
    public void A_break_only_counts_when_it_is_alone_in_its_line()
    {
        Assert.Equal(34.5, Step(Run("x") + Break(48) + Run("x")), 0.2);
        Assert.Equal(50.6, Step(Break(48) + Run("x")), 0.2);
        Assert.Equal(34.5, Step(Run("x") + Break(48)), 0.2);
    }

    [Theory]
    [InlineData(2, 8, 0, 20.7)]
    [InlineData(2, 20, 0, 34.5)]
    [InlineData(20, 10, 0, 31.5)]
    [InlineData(4, 10, 5, 23)]
    [InlineData(4, 10, -20, 31.5)]
    [InlineData(20, 10, 5, 36.5)]
    public void A_picture_alone_asks_for_the_letter_it_goes_in_and_its_position(double height, double size, double raise, double step)
    {
        var document = OfficeLayoutTests.Load(OfficeLayoutTests.P("a") + OfficeLayoutTests.P("x") + OfficeLayoutTests.P("b"));
        var image = new Image("no", Length.FromPoints(10), Length.FromPoints(height)) { Format = new RunFormat { Size = size, Raise = raise } };
        var lines = Lines(document.ReplaceBlock(1, (Paragraph)document.Blocks[1] with { Inlines = [image] }));

        Assert.Equal(step, lines.Last(l => l.Text == "b").Y - lines[0].Y, 0.2);
    }

    private static string Table(string properties, string[] rows, string row = "") =>
        $"<w:tbl><w:tblPr>{properties}<w:tblCellMar><w:left w:w=\"60\" w:type=\"dxa\"/><w:right w:w=\"60\" w:type=\"dxa\"/></w:tblCellMar></w:tblPr><w:tblGrid><w:gridCol w:w=\"2000\"/><w:gridCol w:w=\"2000\"/></w:tblGrid>"
        + string.Concat(rows.Select(r => $"<w:tr>{row}{string.Concat(r.Split('|').Select(c => $"<w:tc><w:tcPr><w:tcW w:w=\"2000\" w:type=\"dxa\"/></w:tcPr>{(c.StartsWith('<') ? c : OfficeLayoutTests.P(c))}</w:tc>"))}</w:tr>")) + "</w:tbl>";

    [Fact]
    public void The_edge_of_a_table_with_cell_spacing_is_as_wide_as_the_gap_between_two_cells()
    {
        var lines = Lines(OfficeLayoutTests.Load(OfficeLayoutTests.P("a") + Table("<w:tblCellSpacing w:w=\"100\" w:type=\"dxa\"/>", ["uno|dos", "tres|cuatro"]) + OfficeLayoutTests.P("b")));
        (double X, double Y, string Text) At(string text) => lines.Single(l => l.Text == text);

        Assert.Equal(72 + 10 + 3, At("uno").X, 0.2);
        Assert.Equal(11.5 + 10, At("uno").Y - At("a").Y, 0.2);
        Assert.Equal(11.5 + 10, At("tres").Y - At("uno").Y, 0.2);
        Assert.Equal(11.5 + 10, At("b").Y - At("cuatro").Y, 0.2);
    }

    [Fact]
    public void A_table_inside_another_does_not_hang_out_of_its_cell()
    {
        var inner = Table("", ["dentro|x"]) + "<w:p><w:r><w:rPr/></w:r></w:p>";
        var lines = Lines(OfficeLayoutTests.Load(Table("", ["fuera|y", $"{inner}|z"]) + OfficeLayoutTests.P("b"), mode: 12));

        Assert.Equal(72, lines.Single(l => l.Text == "fuera").X, 0.2);
        Assert.Equal(75, lines.Single(l => l.Text == "dentro").X, 0.2);
        Assert.Equal(23, lines.Single(l => l.Text == "b").Y - lines.Single(l => l.Text == "fuera").Y, 0.2); // El párrafo vacío tras la tabla no ocupa sitio.
    }

    [Fact]
    public void A_row_can_change_the_padding_of_its_cells()
    {
        const string Exception = "<w:tblPrEx><w:tblCellMar><w:left w:w=\"400\" w:type=\"dxa\"/></w:tblCellMar></w:tblPrEx>";
        var lines = Lines(OfficeLayoutTests.Load(Table("", ["uno|dos"], Exception) + OfficeLayoutTests.P("b")));

        Assert.Equal(92, lines.Single(l => l.Text == "uno").X, 0.2);
    }

    /// <summary>
    /// En cada página se partían todas las tablas y se dibujaba entero lo que quedaba: con 20 tablas y miles de líneas, minutos.
    /// </summary>
    [Fact]
    public void Tables_inside_tables_over_many_pages_are_laid_out_in_seconds()
    {
        const int Count = 4000;
        var content = string.Concat(Enumerable.Range(0, Count).Select(i => OfficeLayoutTests.P($"n{i}")));
        for (var level = 0; level < 20; level++)
        {
            content = Table("", [$"{content}|x"]) + OfficeLayoutTests.P("");
        }

        var document = OfficeLayoutTests.Load(content);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var pages = PageLayout.Paginate(document);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"Tardó {watch.Elapsed}.");
        Assert.True(pages.Length > 50);
        var lines = pages.SelectMany(p => p.Items.OfType<TextPrimitive>()).Select(t => (Text: document.ParagraphAt(new BlockPath(t.Path)).PlainText, t.First)).Where(l => l.Text.StartsWith('n')).ToList();
        Assert.Equal(lines.Count, lines.Distinct().Count());
        Assert.Equal(Enumerable.Range(0, Count).Select(i => $"n{i}"), lines.Select(l => l.Text).Distinct());
    }
}
