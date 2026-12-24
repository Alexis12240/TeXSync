using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>El texto alrededor de imágenes, tablas y marcos que flotan, comparado con lo que mide Word (en puntos) con Arial de 10 puntos.</summary>
public sealed class WordWrapTests
{
    public WordWrapTests() => Headless.Start();

    private static readonly string Filler = string.Concat(Enumerable.Repeat("uno dos tres cuatro cinco seis siete ocho nueve diez once doce trece catorce quince ", 4)).Trim();

    private const string Anchor = "<wp:anchor xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:wps=\"http://schemas.microsoft.com/office/word/2010/wordprocessingShape\" "
        + "distT=\"12700\" distB=\"25400\" distL=\"38100\" distR=\"50800\" simplePos=\"0\" relativeHeight=\"9\" behindDoc=\"0\" locked=\"0\" layoutInCell=\"1\" allowOverlap=\"1\"><wp:simplePos x=\"0\" y=\"0\"/>";

    /// <summary>Un renglón: borde izquierdo y derecho, borde de abajo y texto.</summary>
    private sealed record Row(double Left, double Right, double Bottom, string Text);

    private static List<Row> Rows(Document document, int page = 0) =>
        [.. PageLayout.Paginate(document)[page].Items.OfType<TextPrimitive>()
            .Select(t => new Row((t.Origin.X + t.Line.Start) * 0.75, (t.Origin.X + t.Line.Start + t.Line.Width) * 0.75, (t.Origin.Y + t.Line.Baseline) * 0.75, string.Concat(t.Line.TextRuns.Select(r => r.Text.ToString())).Trim()))
            .Where(r => r.Text.Length > 0)];

    /// <summary>Un párrafo con una imagen anclada delante de su texto, y otro vacío antes.</summary>
    private static Document Around(double width, double height, double x, double y, Func<FloatingPlacement, FloatingPlacement>? change = null, int mode = 15, string properties = "")
    {
        var document = OfficeLayoutTests.Load(OfficeLayoutTests.P("antes") + OfficeLayoutTests.P(Filler, properties) + OfficeLayoutTests.P(Filler), mode: mode);
        var place = new FloatingPlacement(AnchorFrame.Column, Length.FromPoints(x), PositionAlignment.None, AnchorFrame.Paragraph, Length.FromPoints(y), PositionAlignment.None, TextWrap.Square)
        {
            Distance = new WrapMargins(Length.FromPoints(9), Length.Zero, Length.FromPoints(9), Length.Zero),
        };
        var text = (Paragraph)document.Blocks[1];
        return document.ReplaceBlock(1, text with { Inlines = text.Inlines.Insert(0, new Image("no", Length.FromPoints(width), Length.FromPoints(height), change?.Invoke(place) ?? place)) });
    }

    [Fact]
    public void Text_is_written_on_both_sides_of_a_square_object()
    {
        var rows = Rows(Around(100, 40, 180, 0));

        foreach (var pair in rows.Skip(1).Take(8).Chunk(2))
        {
            Assert.Equal(72, pair[0].Left, 0.2);
            Assert.Equal(361, pair[1].Left, 0.2);
            Assert.Equal(pair[0].Bottom, pair[1].Bottom, 0.01);
            Assert.True(pair[0].Right <= 243.1, $"{pair[0]}");
        }

        Assert.Equal(72, rows[9].Left, 0.2);
        Assert.True(rows[9].Right > 243.1, string.Join("\n", rows));
        Assert.StartsWith(Filler, string.Join(' ', rows.Skip(1).Select(r => r.Text)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(12, false)]
    [InlineData(20, true)]
    public void A_gap_is_used_from_a_quarter_of_an_inch(double gap, bool used)
    {
        var document = Around(90, 20, gap, 0, f => f with { Distance = default(WrapMargins) });
        var text = (Paragraph)document.Blocks[1];
        var rows = Rows(document.ReplaceBlock(1, text with { Inlines = text.Inlines.SetItem(1, new TextRun("a " + Filler)) }));

        Assert.Equal(used ? 72 : 162 + gap, rows[1].Left, 0.2);
    }

    [Theory]
    [InlineData(WrapSide.Left, 72)]
    [InlineData(WrapSide.Right, 361)]
    [InlineData(WrapSide.Largest, 361)]
    public void The_side_of_the_text_can_be_chosen(WrapSide side, double left) =>
        Assert.All(Rows(Around(100, 30, 180, 0, f => f with { Side = side })).Skip(1).Take(3), r => Assert.Equal(left, r.Left, 0.2));

    [Fact]
    public void Top_and_bottom_leaves_the_lines_that_fit_above()
    {
        var rows = Rows(Around(100, 40, 100, 14, f => f with { Wrap = TextWrap.TopAndBottom }));

        Assert.Equal(11.5, rows[1].Bottom - rows[0].Bottom, 0.1);
        Assert.Equal(54, rows[2].Bottom - rows[1].Bottom, 0.1);
    }

    [Fact]
    public void An_object_also_moves_the_text_before_its_anchor()
    {
        var rows = Rows(Around(100, 40, 0, -10));

        Assert.Equal(181, rows[0].Left, 0.2);
        Assert.Equal("antes", rows[0].Text);
        Assert.Equal(181, rows[1].Left, 0.2);
    }

    [Fact]
    public void The_first_line_keeps_its_indent_beside_an_object()
    {
        var rows = Rows(Around(90, 30, 20, 0, properties: "<w:ind w:firstLine=\"720\"/>"));

        Assert.Equal(227.1, rows[1].Left, 0.2);
        Assert.Equal(191.1, rows[2].Left, 0.2);
    }

    [Theory]
    [InlineData(12, 72, 267.9)]
    [InlineData(15, 77.3, 273.2)]
    public void A_floating_table_takes_no_room_and_moves_the_text(int mode, double cell, double text)
    {
        const string Width = "<w:tcPr><w:tcW w:w=\"2000\" w:type=\"dxa\"/></w:tcPr>";
        var table = "<w:tbl><w:tblPr><w:tblpPr w:vertAnchor=\"text\" w:tblpY=\"1\"/><w:tblBorders><w:top w:val=\"single\" w:sz=\"4\"/><w:left w:val=\"single\" w:sz=\"4\"/><w:bottom w:val=\"single\" w:sz=\"4\"/><w:right w:val=\"single\" w:sz=\"4\"/></w:tblBorders>"
            + "<w:tblCellMar><w:left w:w=\"100\" w:type=\"dxa\"/><w:right w:w=\"100\" w:type=\"dxa\"/></w:tblCellMar></w:tblPr><w:tblGrid><w:gridCol w:w=\"2000\"/><w:gridCol w:w=\"2000\"/></w:tblGrid>"
            + $"<w:tr><w:tc>{Width}<w:p><w:r><w:t>celda</w:t></w:r></w:p></w:tc><w:tc>{Width}{OfficeLayoutTests.P("otra")}</w:tc></w:tr></w:tbl>";
        var document = OfficeLayoutTests.Load(OfficeLayoutTests.P("antes") + table + OfficeLayoutTests.P(Filler), mode: mode);
        var rows = Rows(document);

        Assert.Equal(cell, rows.Single(r => r.Text == "celda").Left, 0.5);
        var beside = rows.First(r => r.Text.StartsWith("uno", StringComparison.Ordinal));
        Assert.Equal(text, beside.Left, 1.5);
        Assert.Equal(11.5, beside.Bottom - rows[0].Bottom, 0.1);
    }

    [Fact]
    public void Paragraphs_with_the_same_frame_go_together_beside_the_text()
    {
        const string Frame = "<w:framePr w:w=\"2000\" w:hSpace=\"180\" w:wrap=\"around\" w:vAnchor=\"text\" w:hAnchor=\"margin\" w:xAlign=\"right\" w:y=\"100\"/>";
        var rows = Rows(OfficeLayoutTests.Load(OfficeLayoutTests.P("antes") + OfficeLayoutTests.P("marco", Frame) + OfficeLayoutTests.P("segunda", Frame) + OfficeLayoutTests.P(Filler)));
        var (frame, second) = (rows.Single(r => r.Text == "marco"), rows.Single(r => r.Text == "segunda"));

        Assert.Equal(440, frame.Left, 0.2);
        Assert.Equal(16.5, frame.Bottom - rows[0].Bottom, 0.1);
        Assert.Equal(11.5, second.Bottom - frame.Bottom, 0.1);
        var text = rows.Where(r => r.Left < 100 && r.Text != "antes").ToList();
        Assert.Equal(11.5, text[0].Bottom - rows[0].Bottom, 0.1);
        Assert.All(text.Take(3), r => Assert.True(r.Right <= 431.1, $"{r}"));
        Assert.True(text[3].Right > 440);
    }

    /// <summary>El número de página que Word pone en un marco del encabezado, pegado al margen derecho.</summary>
    [Fact]
    public void A_frame_in_a_header_is_aligned_to_its_side()
    {
        var document = OfficeLayoutTests.Load(OfficeLayoutTests.P("marco", "<w:framePr w:wrap=\"around\" w:vAnchor=\"text\" w:hAnchor=\"margin\" w:xAlign=\"right\" w:y=\"1\"/>"));
        document = document with { Blocks = [new Paragraph(null, [])], Headers = document.Headers with { Header = new HeaderFooter(document.Blocks) } };
        var page = PageLayout.Paginate(document)[0];

        var frame = Assert.Single(page.Header.Items.OfType<TextPrimitive>());
        Assert.Equal(page.Content.Right, frame.Origin.X + frame.Line.Width, 1.0);
    }

    [Fact]
    public void A_frame_that_text_does_not_follow_takes_its_own_lines()
    {
        const string Frame = "<w:framePr w:w=\"3000\" w:wrap=\"notBeside\" w:vAnchor=\"text\" w:hAnchor=\"margin\" w:xAlign=\"center\" w:y=\"1\"/>";
        var rows = Rows(OfficeLayoutTests.Load(OfficeLayoutTests.P("antes") + OfficeLayoutTests.P("marco", Frame) + OfficeLayoutTests.P(Filler)));

        Assert.Equal(231.2, rows.Single(r => r.Text == "marco").Left, 0.3);
        Assert.Equal(23, rows.First(r => r.Text.StartsWith("uno", StringComparison.Ordinal)).Bottom - rows[0].Bottom, 0.2);
    }

    [Fact]
    public void The_distance_and_the_sides_of_the_text_are_read_and_kept_when_the_wrap_changes()
    {
        var anchor = Anchor
            + "<wp:positionH relativeFrom=\"rightMargin\"><wp:posOffset>127000</wp:posOffset></wp:positionH><wp:positionV relativeFrom=\"bottomMargin\"><wp:posOffset>63500</wp:posOffset></wp:positionV>"
            + "<wp:extent cx=\"914400\" cy=\"914400\"/><wp:effectExtent l=\"0\" t=\"0\" r=\"12700\" b=\"0\"/><wp:wrapSquare wrapText=\"right\"/><wp:docPr id=\"1\" name=\"x\"/><wp:cNvGraphicFramePr/>"
            + "<a:graphic><a:graphicData uri=\"http://schemas.microsoft.com/office/word/2010/wordprocessingShape\"><wps:wsp><wps:cNvSpPr/><wps:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"914400\" cy=\"914400\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></wps:spPr><wps:bodyPr/></wps:wsp></a:graphicData></a:graphic></wp:anchor>";
        var document = OfficeLayoutTests.Load($"<w:p><w:r><w:drawing>{anchor}</w:drawing></w:r></w:p>");
        var inline = (PreservedInline)((Paragraph)document.Blocks[0]).Inlines[0];
        var floating = inline.Shape!.Floating!;

        Assert.Equal(new WrapMargins(Length.FromPoints(3), Length.FromPoints(1), Length.FromPoints(5), Length.FromPoints(2)), floating.Distance);
        Assert.Equal((WrapSide.Right, AnchorFrame.RightMargin, AnchorFrame.BottomMargin), (floating.Side, floating.HorizontalFrame, floating.VerticalFrame));

        var stream = new MemoryStream();
        var changed = inline with { Shape = inline.Shape with { Floating = floating with { Wrap = TextWrap.Tight } } };
        DocxFile.Save(document.ReplaceBlock(0, (Paragraph)document.Blocks[0] with { Inlines = [changed] }), stream);
        stream.Position = 0;
        var saved = ((PreservedInline)((Paragraph)DocxFile.Load(stream).Blocks[0]).Inlines[0]).Shape!.Floating!;

        Assert.Equal((TextWrap.Tight, floating.Distance, AnchorFrame.RightMargin, AnchorFrame.BottomMargin), (saved.Wrap, saved.Distance, saved.HorizontalFrame, saved.VerticalFrame));
    }
}
