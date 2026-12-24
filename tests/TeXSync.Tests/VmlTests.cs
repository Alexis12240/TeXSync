using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Los dibujos del formato antiguo de Word (<c>w:pict</c>) se ven en su sitio y se conservan sin editar.</summary>
public sealed class VmlTests
{
    public VmlTests() => Headless.Start();

    private static PreservedInline Read(string shape) => (PreservedInline)((Paragraph)OfficeLayoutTests.Load(
        $"<w:p><w:r><w:pict xmlns:v=\"urn:schemas-microsoft-com:vml\" xmlns:o=\"urn:schemas-microsoft-com:office:office\" xmlns:w10=\"urn:schemas-microsoft-com:office:word\">{shape}</w:pict></w:r></w:p>").Blocks[0]).Inlines[0];

    [Fact]
    public void A_line_floats_from_one_end_to_the_other()
    {
        var line = Read("<v:line style=\"position:absolute;z-index:-3\" from=\"252pt,146.8pt\" to=\"525pt,140.8pt\" strokecolor=\"red\"/>").View!;

        Assert.Equal((ShapeGeometry.Line, "FF0000", true), (line.Geometry, line.Line, line.FlipVertical));
        Assert.Equal((273, 6), (line.Width.Points, line.Height.Points), (a, b) => Math.Abs(a.Item1 - b.Item1) < 0.01 && Math.Abs(a.Item2 - b.Item2) < 0.01);
        Assert.Equal((252d, 140.8, TextWrap.BehindText), (Math.Round(line.Floating!.OffsetX!.Value.Points, 1), Math.Round(line.Floating.OffsetY!.Value.Points, 1), line.Floating.Wrap));
    }

    [Fact]
    public void The_shapes_of_a_group_are_placed_in_its_own_units()
    {
        var read = Read("<v:group style=\"width:200pt;height:100pt\" coordorigin=\"1000,500\" coordsize=\"2000,1000\"><v:shape type=\"#_x0000_t75\" style=\"left:1000;top:500;width:2000;height:1000\"/>"
            + "<v:shape type=\"#_x0000_t202\" style=\"left:1500;top:700;width:1000;height:400\"><v:textbox><w:txbxContent><w:p><w:r><w:t>dentro</w:t></w:r></w:p></w:txbxContent></v:textbox></v:shape></v:group>");
        var box = Assert.Single(read.View!.Children);

        Assert.Null(read.View.Floating);
        Assert.Equal((50d, 20d, 100d, 40d), (box.X.Points, box.Y.Points, box.Width.Points, box.Height.Points));
        Assert.Equal(("FFFFFF", "000000", "dentro"), (box.Fill, box.Line, box.Blocks[0].PlainText));
    }

    [Fact]
    public void A_WordArt_fills_its_box_with_its_letters()
    {
        var art = Read("<v:shape type=\"#_x0000_t136\" style=\"width:150pt;height:30pt\" fillcolor=\"#9400ed\" stroked=\"f\"><v:fill color2=\"blue\" type=\"gradient\"/><v:textpath style=\"font-family:&quot;Arial&quot;;font-size:20pt\" string=\"Rótulo\"/></v:shape>").View!;
        var run = Assert.IsType<TextRun>(Assert.Single(((Paragraph)Assert.Single(art.Blocks)).Inlines));

        Assert.Equal(("Rótulo", "Arial", "9400ED", "0000FF"), (run.Text, run.Format.Font, run.Format.Color, run.Format.Gradient));
        Assert.Equal((null, 2), (art.Fill, art.WarpCurves.Length));
    }

    /// <summary>Un cuadro que flota no ocupa sitio ni deja su texto en el renglón, y una forma desconocida no se dibuja.</summary>
    [Fact]
    public void A_floating_box_is_drawn_outside_the_text()
    {
        var document = OfficeLayoutTests.Load("<w:p><w:r><w:pict xmlns:v=\"urn:schemas-microsoft-com:vml\"><v:rect style=\"position:absolute;margin-left:300pt;margin-top:10pt;width:90pt;height:40pt\"><v:textbox><w:txbxContent>"
            + "<w:p><w:r><w:t>cuadro</w:t></w:r></w:p></w:txbxContent></v:textbox></v:rect></w:pict></w:r><w:r><w:t>renglón</w:t></w:r></w:p>");
        var page = PageLayout.Paginate(document)[0];

        Assert.Equal(120, Assert.Single(page.Items.OfType<PicturePrimitive>(), p => p.Floating is not null).Box.Width, 0.01);
        Assert.DoesNotContain("cuadro", string.Concat(Assert.Single(page.Items.OfType<TextPrimitive>()).Line.TextRuns.Select(r => r.Text.ToString())), StringComparison.Ordinal);
        Assert.Null(Read("<v:shape style=\"width:9pt;height:9pt\" path=\"m,l1,1e\"/>").View);
    }
}
