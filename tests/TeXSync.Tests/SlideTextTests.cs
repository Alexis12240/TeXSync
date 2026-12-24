using System.IO.Compression;
using TeXSync.Formats.Pptx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>El texto de las diapositivas, con las medidas tomadas de PowerPoint 16.</summary>
public sealed class SlideTextTests
{
    public SlideTextTests() => Headless.Start();

    /// <summary>Alto de una línea sencilla de 20 puntos.</summary>
    private const double Line = 24;

    /// <summary>Una presentación con un cuadro de texto de 200 × 200 puntos sin márgenes, en Arial de 20 puntos.</summary>
    private static Document Box(string paragraphs, string body = "", string fit = "", string after = "")
    {
        var output = new MemoryStream();
        PptxFile.Save(PptxFile.New("es-MX"), output);
        using (var zip = new ZipArchive(output, ZipArchiveMode.Update, leaveOpen: true))
        {
            var entry = zip.GetEntry("ppt/slides/slide1.xml")!;
            string xml;
            using (var reader = new StreamReader(entry.Open()))
            {
                xml = reader.ReadToEnd();
            }

            entry.Delete();
            var shape = "<p:sp><p:nvSpPr><p:cNvPr id=\"90\" name=\"Texto\"/><p:cNvSpPr txBox=\"1\"/><p:nvPr/></p:nvSpPr><p:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"2540000\" cy=\"2540000\"/></a:xfrm>"
                + $"<a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></p:spPr><p:txBody><a:bodyPr lIns=\"0\" tIns=\"0\" rIns=\"0\" bIns=\"0\" {body}>{fit}</a:bodyPr>"
                + $"<a:lstStyle><a:lvl1pPr><a:defRPr sz=\"2000\"><a:latin typeface=\"Arial\"/></a:defRPr></a:lvl1pPr></a:lstStyle>{paragraphs}</p:txBody></p:sp>";
            var start = xml.IndexOf("<p:sp>", StringComparison.Ordinal);
            var end = xml.LastIndexOf("</p:sp>", StringComparison.Ordinal) + "</p:sp>".Length;
            using var writer = new StreamWriter(zip.CreateEntry("ppt/slides/slide1.xml").Open());
            writer.Write(xml[..start] + shape + after + xml[end..]);
        }

        return PptxFile.Load(new MemoryStream(output.ToArray()));
    }

    private static string P(string text, string properties = "", string run = "", string attributes = "", string end = "") =>
        $"<a:p><a:pPr {attributes}>{properties}</a:pPr>{(text.Length == 0 ? "" : $"<a:r><a:rPr lang=\"es-MX\" {run}/><a:t>{text}</a:t></a:r>")}{end}</a:p>";

    private static string Space(string name, int percent) => $"<a:{name}><a:spcPct val=\"{percent * 1000}\"/></a:{name}>";

    private static string Points(string name, double points) => $"<a:{name}><a:spcPts val=\"{points * 100}\"/></a:{name}>";

    private static List<(string Text, double X, double Y)> Lines(Document document)
    {
        var lines = new List<(string, double, double)>();
        void Visit(IEnumerable<Primitive> items)
        {
            foreach (var item in items)
            {
                switch (item)
                {
                    case TextPrimitive text when text.Line.TextRuns.Any(r => r.Text.Length > 0 && !r.Text.Span.IsWhiteSpace()):
                        lines.Add((string.Concat(text.Line.TextRuns.Select(r => r.Text.ToString())).Trim(), (text.Origin.X + text.Line.Start) * 0.75, (text.Origin.Y + text.Line.Baseline) * 0.75));
                        break;
                    case ShapePrimitive shape:
                        Visit(shape.Items);
                        break;
                }
            }
        }

        Visit(PageLayout.Paginate(document)[0].Items);
        return lines;
    }

    private static double[] Steps(Document document)
    {
        var lines = Lines(document);
        return [.. lines.Zip(lines.Skip(1)).Select(p => p.Second.Y - p.First.Y)];
    }

    [Fact]
    public void Spacing_in_lines_follows_the_letters_of_its_paragraph()
    {
        // 32 puntos sobre un estilo de 20: el espacio es la mitad de una línea de 32.
        var document = Box(P("a", run: "sz=\"3200\"") + P("b", Space("spcBef", 50), "sz=\"3200\""));

        Assert.Equal(38.4 * 1.5, Assert.Single(Steps(document)), 1);
    }

    [Fact]
    public void An_empty_paragraph_is_as_tall_as_its_mark()
    {
        var document = Box(P("a") + P("", end: "<a:endParaRPr sz=\"4000\"/>") + P("b"));

        Assert.Equal(Line + 48, Assert.Single(Steps(document)), 1);
    }

    [Fact]
    public void A_break_at_the_end_leaves_an_empty_line_also_in_a_list()
    {
        const string Break = "<a:br><a:rPr/></a:br>";
        var document = Box(P("a", "<a:buAutoNum type=\"arabicPeriod\"/>", attributes: "marL=\"342900\" indent=\"-342900\"", end: Break) + P("b"));

        Assert.Equal(2 * Line, Assert.Single(Steps(document)), 1);
    }

    [Fact]
    public void Fitted_text_shrinks_its_letters_and_lines_but_not_its_spaces()
    {
        // 20 puntos al 50 % son 10; la línea mide 12 menos el 20 %. El espacio en líneas va con la letra; el de puntos, igual.
        const string Fit = "<a:normAutofit fontScale=\"50000\" lnSpcReduction=\"20000\"/>";

        Assert.Equal(9.6 + 6, Assert.Single(Steps(Box(P("a") + P("b", Space("spcBef", 50)), fit: Fit))), 1);
        Assert.Equal(9.6 + 10, Assert.Single(Steps(Box(P("a") + P("b", Points("spcBef", 10)), fit: Fit))), 1);
    }

    [Theory]
    [InlineData(150, 27)]
    [InlineData(50, 9)]
    public void The_baseline_of_a_stretched_line_is_at_three_quarters_of_it(int percent, double baseline) =>
        Assert.Equal(baseline, Assert.Single(Lines(Box(P("a", Space("lnSpc", percent))))).Y, 1);

    [Fact]
    public void An_exact_line_also_has_its_baseline_at_three_quarters() =>
        Assert.Equal(30, Assert.Single(Lines(Box(P("a", Points("lnSpc", 40))))).Y, 1);

    [Fact]
    public void Text_at_the_bottom_ignores_the_spacing_of_its_last_line()
    {
        var plain = Assert.Single(Lines(Box(P("a"), "anchor=\"b\""))).Y;

        Assert.Equal(plain, Assert.Single(Lines(Box(P("a", Space("lnSpc", 150) + Points("spcAft", 30)), "anchor=\"b\""))).Y, 1);
        Assert.Equal(plain, Assert.Single(Lines(Box(P("a", Points("lnSpc", 40)), "anchor=\"b\""))).Y, 1);
    }

    [Fact]
    public void Outer_spacing_is_kept_only_when_the_box_asks()
    {
        var text = P("a", Points("spcBef", 30));
        var plain = Assert.Single(Lines(Box(text))).Y;

        Assert.Equal(plain + 30, Assert.Single(Lines(Box(text, "spcFirstLastPara=\"1\""))).Y, 1);
    }

    [Fact]
    public void Text_runs_in_the_columns_of_its_box()
    {
        // En 200 puntos caben ocho líneas; la novena pasa a la segunda columna, tras los 20 de separación.
        var lines = Lines(Box(string.Concat(Enumerable.Range(0, 10).Select(i => P("n" + i))), "numCol=\"2\" spcCol=\"254000\""));

        Assert.Equal(0, lines[7].X, 1);
        Assert.Equal(110, lines[8].X, 1);
        Assert.Equal(lines[0].Y, lines[8].Y, 1);
    }

    [Fact]
    public void A_centered_block_keeps_its_lines_aligned_to_the_left()
    {
        var lines = Lines(Box(P("corta") + P("bastante larga"), "anchorCtr=\"1\""));

        Assert.True(lines[0].X > 20);
        Assert.Equal(lines[0].X, lines[1].X, 1);
    }

    [Fact]
    public void Trailing_spaces_hang_out_of_a_right_aligned_line()
    {
        var lines = Lines(Box(P("fin", attributes: "algn=\"r\"") + P("fin   ", attributes: "algn=\"r\"")));

        Assert.Equal(lines[0].X, lines[1].X, 1);
    }

    [Fact]
    public void Tabs_stop_where_the_paragraph_says()
    {
        var document = Box(P("a\tb", "<a:tabLst><a:tab pos=\"1270000\" algn=\"l\"/></a:tabLst>") + P("a\tb", attributes: "defTabSz=\"635000\""));
        var styles = document.ObjectsOf(0).Single().Shape.Blocks.Cast<Paragraph>().Select(p => document.Styles.Resolve(p)).ToList();

        Assert.Equal(100, Assert.Single(styles[0].Tabs).Position, 1);
        Assert.Equal(50, styles[1].DefaultTabStop);
    }

    [Fact]
    public void Letters_are_kerned_only_from_the_size_the_text_says()
    {
        double Width(string kern) => Lines(Box(P("AVAVAVAV", run: kern, attributes: "algn=\"r\""))).Single().X;

        Assert.True(Width("kern=\"1200\"") > Width("kern=\"0\"") + 1);
        Assert.Equal(Width("kern=\"4000\""), Width("kern=\"0\""), 2);
    }

    [Fact]
    public void Bullets_take_their_own_color_and_size_or_those_of_the_first_letter()
    {
        const string Hanging = "marL=\"342900\" indent=\"-342900\"";
        var document = Box(P("a", "<a:buClr><a:srgbClr val=\"FF0000\"/></a:buClr><a:buSzPts val=\"1200\"/><a:buChar char=\"•\"/>", attributes: Hanging));
        var paragraph = (Paragraph)document.ObjectsOf(0).Single().Shape.Blocks[0];
        var level = document.Styles.Lists[document.Styles.ListOf(paragraph)!.Value.List].Level(0)!;

        Assert.Equal("FF0000", level.Color);
        Assert.Equal(12, level.Size);
    }

    [Fact]
    public void Numbering_restarts_after_a_paragraph_without_number_and_skips_the_empty_ones()
    {
        static string N(string text) => P(text, "<a:buAutoNum type=\"arabicPeriod\"/>", attributes: "marL=\"342900\" indent=\"-342900\"");
        var document = Box(N("uno") + N("") + N("dos") + P("corte") + N("otra vez uno"));
        var counter = new ListCounter(document.Styles) { OnSlides = true };

        Assert.Equal(["1.", null, "2.", null, "1."], document.ObjectsOf(0).Single().Shape.Blocks.Cast<Paragraph>().Select(p => counter.Next(p)?.Label));
    }

    [Fact]
    public void Letter_spacing_is_read_drawn_and_saved()
    {
        var document = Box(P("abcd", run: "spc=\"300\"") + P("abcd"));
        TextRun Run(Document of, int paragraph) => of.ObjectsOf(0).Single().Shape.Blocks.Cast<Paragraph>().ElementAt(paragraph).Inlines.OfType<TextRun>().Single();
        Assert.Equal((3, null), (Run(document, 0).Format.LetterSpacing, Run(document, 1).Format.LetterSpacing));

        var widths = PageLayout.Paginate(document)[0].Items.OfType<ShapePrimitive>().SelectMany(s => s.Items).OfType<TextPrimitive>().Select(t => t.Line.WidthIncludingTrailingWhitespace * 0.75).ToArray();
        Assert.Equal(12, widths[0] - widths[1], 0.1);

        var edited = document with
        {
            Blocks = [.. document.Blocks.Select(b => b is not Paragraph anchor ? b : anchor with
            {
                Inlines = [.. anchor.Inlines.Select(i => i is PreservedInline { Shape: { } shape } own
                    ? own with { Shape = shape.RestyleText(f => f with { LetterSpacing = f.LetterSpacing is null ? -1.5 : null }) } : i)],
            })],
        };
        using var saved = new MemoryStream();
        PptxFile.Save(edited, saved);
        var again = PptxFile.Load(new MemoryStream(saved.ToArray()));
        Assert.Equal((null, -1.5), (Run(again, 0).Format.LetterSpacing, Run(again, 1).Format.LetterSpacing));
    }

    [Fact]
    public void Table_bands_mix_their_tint_as_light_and_their_transparency_with_the_background()
    {
        const string Table = "<p:graphicFrame><p:nvGraphicFramePr><p:cNvPr id=\"91\" name=\"Tabla\"/><p:cNvGraphicFramePr/><p:nvPr/></p:nvGraphicFramePr><p:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"2540000\" cy=\"762000\"/></p:xfrm><a:graphic>"
            + "<a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/table\"><a:tbl><a:tblPr bandRow=\"1\"><a:tableStyleId>{5C22544A-7EE6-4342-B048-85BDC9FD1C3A}</a:tableStyleId></a:tblPr><a:tblGrid><a:gridCol w=\"2540000\"/></a:tblGrid>";
        static string Row(string fill) => $"<a:tr h=\"254000\"><a:tc><a:txBody><a:bodyPr/><a:p/></a:txBody><a:tcPr>{fill}</a:tcPr></a:tc></a:tr>";
        var document = Box(P("a"), after: Table + Row("<a:solidFill><a:srgbClr val=\"4472C4\"><a:tint val=\"20000\"/></a:srgbClr></a:solidFill>")
            + Row("<a:solidFill><a:srgbClr val=\"000000\"><a:alpha val=\"20000\"/></a:srgbClr></a:solidFill>") + "</a:tbl></a:graphicData></a:graphic></p:graphicFrame>");
        var table = (Table)document.ObjectsOf(0).Last().Shape.Blocks[0];

        Assert.Equal(["E9EBF5", "CCCCCC"], table.Rows.Select(r => r.Cells[0].Shading));
    }
}
