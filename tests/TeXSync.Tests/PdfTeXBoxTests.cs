using System.Globalization;
using System.Text;
using TeXSync.Formats.Pdf;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>Lo que dibujan los paquetes de LaTeX alrededor del texto: recuadros con título, código con números y dibujos (ADR-0034).</summary>
public sealed class PdfTeXBoxTests
{
    public PdfTeXBoxTests() => Headless.Start();

    private const string Sentence = "Una frase inventada que ocupa casi todo el ancho de la hoja para que se lea";

    /// <summary>Un PDF de una página con esas órdenes de dibujo: las letras F1, F2 y F3 son Times, Times negrita y Courier.</summary>
    private static Document Read(params string[] commands) => Read(commands, null);

    /// <summary>Lo mismo, con otra página si se le dan sus órdenes.</summary>
    private static Document Read(string[] commands, string[]? second)
    {
        const string page = "<</Type/Page/Parent 2 0 R/MediaBox[0 0 500 600]/Resources<</Font<</F1 5 0 R/F2 6 0 R/F3 7 0 R>>>>/Contents";
        var (content, other) = (string.Join('\n', commands), string.Join('\n', second ?? []));
        return PdfImport.Load(Encoding.Latin1.GetBytes($"""
            %PDF-1.4
            1 0 obj <</Type/Catalog/Pages 2 0 R>> endobj
            2 0 obj <</Type/Pages/Count {(second is null ? 1 : 2)}/Kids[3 0 R{(second is null ? "" : " 8 0 R")}]>> endobj
            3 0 obj {page} 4 0 R>> endobj
            4 0 obj <</Length {content.Length}>> stream
            {content}
            endstream endobj
            5 0 obj <</Type/Font/Subtype/Type1/BaseFont/Times-Roman>> endobj
            6 0 obj <</Type/Font/Subtype/Type1/BaseFont/Times-Bold>> endobj
            7 0 obj <</Type/Font/Subtype/Type1/BaseFont/Courier>> endobj
            8 0 obj {page} 9 0 R>> endobj
            9 0 obj <</Length {other.Length}>> stream
            {other}
            endstream endobj
            trailer <</Root 1 0 R>>
            %%EOF
            """));
    }

    private static string Write(string text, double left, double y, string font = "F1", double size = 11, string color = "0 0 0") =>
        string.Create(CultureInfo.InvariantCulture, $"BT {color} rg /{font} {size} Tf {left} {y} Td ({text}) Tj ET");

    /// <summary>Renglones de relleno, para que la página tenga su letra y sus márgenes.</summary>
    private static IEnumerable<string> Lines(double y, int count) => Enumerable.Range(0, count).Select(i => Write(Sentence, 60, y - (i * 13.6)));

    [Fact]
    public void A_box_with_a_title_is_a_table_of_one_column()
    {
        var read = Read([.. Lines(550, 4),
            "0.8 0.2 0.2 rg 60 379 380 91 re f", "0.98 0.95 0.95 rg 60.5 379.5 379 73 re f", "0.2 0.4 0.6 rg 60.5 452.5 379 17 re f",
            Write("3. Un ejemplo", 68, 457, "F2", color: "1 1 1"), Write("Primero va una frase corta.", 68, 438), Write("1.", 74, 420), Write("Una cosa.", 88, 420), Write("2.", 74, 402), Write("Otra cosa.", 88, 402),
            .. Lines(350, 4)]);

        var table = Assert.Single(read.Blocks.OfType<Table>());
        Assert.Equal(2, table.Rows.Length);
        Assert.All(table.Rows, r => Assert.Single(r.Cells));
        Assert.Equal(("336699", "FAF2F2"), (table.Rows[0].Cells[0].Shading, table.Rows[1].Cells[0].Shading));

        // El número del título es suyo, y los de dentro son una lista.
        var title = Assert.IsType<Paragraph>(Assert.Single(table.Rows[0].Cells[0].Blocks));
        Assert.Equal(("3. Un ejemplo", null), (title.PlainText, title.List));
        Assert.All(title.Inlines.OfType<TextRun>(), r => Assert.Equal("FFFFFF", r.Format.Color));
        Assert.Equal(["Una cosa.", "Otra cosa."], table.Rows[1].Cells[0].Blocks.OfType<Paragraph>().Where(p => p.List is not null).Select(p => p.PlainText));
    }

    [Fact]
    public void Code_with_its_numbers_keeps_a_paragraph_for_each_line()
    {
        string[] code = ["function y = doble(x)", "    y = 2 * x;", "end"];
        var read = Read([.. Lines(550, 4), "0.95 0.96 0.97 rg 60 440 380 44 re f",
            .. code.SelectMany((c, i) => new[] { Write((i + 1).ToString(CultureInfo.InvariantCulture), 52, 472 - (i * 12), "F1", 5, "0.5 0.5 0.5"), Write(c.TrimStart(), 64 + ((c.Length - c.TrimStart().Length) * 5.4), 472 - (i * 12), "F3", 9) }),
            .. Lines(410, 4)]);

        var lines = read.Blocks.OfType<Paragraph>().Where(p => code.Contains(p.PlainText)).ToList();
        Assert.Equal(code, lines.Select(l => l.PlainText));
        Assert.All(lines, l => Assert.NotNull(l.List));
        Assert.All(lines, l => Assert.Equal("F2F5F7", l.Format.Shading));
    }

    /// <summary>Como las pone «listings»: cada letra en una casilla más ancha que ella, y los números de la letra del texto.</summary>
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, true, false)]
    public void Code_in_a_frame_keeps_it_and_its_spaces(bool isNumbered, bool hasFill, bool hasFrame)
    {
        const double step = 6.3;
        string[] code = ["for i in range(3):", "    m = i", "    print(i)"];
        IEnumerable<string> Spaced(string text, double y) => text.Index().Where(c => c.Item != ' ').Select(c => Write(c.Item is '(' or ')' ? "\\" + c.Item : c.Item.ToString(), 64 + (c.Index * step), y, "F3", 9));
        var read = Read([.. Lines(550, 4),
            .. hasFill ? ["0.95 0.96 0.97 rg 60 440 380 44 re f"] : Array.Empty<string>(),
            .. hasFrame ? ["0 0 0 RG 0.4 w 60 440 m 440 440 l S", "60 484 m 440 484 l S", "60 440 m 60 484 l S", "440 440 m 440 484 l S"] : Array.Empty<string>(),
            .. code.SelectMany((c, i) => Spaced(c, 472 - (i * 12))),
            .. isNumbered ? code.Select((_, i) => Write((i + 1).ToString(CultureInfo.InvariantCulture), 48, 472 - (i * 12), size: 9)) : [],
            .. Lines(410, 4)]);

        var lines = read.Blocks.OfType<Paragraph>().Where(p => code.Contains(p.PlainText)).ToList();
        Assert.Equal(code, lines.Select(l => l.PlainText));
        Assert.All(lines, l => Assert.Equal((isNumbered, hasFill ? "F2F5F7" : null), (l.List is not null, l.Format.Shading)));
        Assert.All(lines, l => Assert.True(l.Format.Borders is { Top: not null, Left: not null, Right: not null, Bottom: not null }));
        Assert.All(lines.SelectMany(l => l.Inlines).OfType<TextRun>(), r => Assert.InRange(r.Format.LetterSpacing ?? 0, 0.7, 1.1));
    }

    [Fact]
    public void Coloured_tiles_with_numbers_are_one_drawing_and_not_a_table()
    {
        var tiles = Enumerable.Range(0, 9).SelectMany(i => new[] { string.Create(CultureInfo.InvariantCulture, $"0.{9 - i} 0.8 0.9 rg {200 + (i % 3 * 24)} {440 - (i / 3 * 24)} 23 23 re f"), Write((i + 1).ToString(CultureInfo.InvariantCulture), 208 + (i % 3 * 24), 448 - (i / 3 * 24)) });
        var read = Read([.. Lines(550, 4), .. tiles, .. Lines(350, 4)]);

        Assert.Empty(read.Blocks.OfType<Table>());
        var drawing = Assert.Single(read.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Image>());
        Assert.InRange(drawing.Width.Points, 70, 76);
        Assert.InRange(drawing.Height.Points, 70, 76);
        Assert.Single(read.Resources.Ids);
    }

    [Fact]
    public void The_square_behind_the_number_of_a_heading_stays_with_it()
    {
        var read = Read([.. Lines(550, 4), "0.1 0.3 0.5 rg 60 456 16 18 re f", Write("4", 64.5, 460, "F2", 14, "1 1 1"), Write("Un apartado", 86, 460, "F2", 14), .. Lines(430, 6)]);

        var heading = Assert.Single(read.Blocks.OfType<Paragraph>(), p => p.PlainText.Contains("Un apartado", StringComparison.Ordinal));
        Assert.Equal("1A4D80", heading.Inlines.OfType<TextRun>().First().Format.Highlight);
        Assert.Null(heading.Format.Shading);
    }

    [Theory]
    [InlineData(1, 3, false)]
    [InlineData(3, 1, false)]
    [InlineData(2, 2, true)]
    public void A_line_left_alone_at_the_end_of_a_page_stays_there(int before, int after, bool isControlled)
    {
        IEnumerable<string> Part(double y, int count) => Enumerable.Range(0, count).Select(i => Write(Sentence.ToLowerInvariant(), 60, y - (i * 13.6)));
        var read = Read([.. Lines(550, 6), .. Part(440, before)], [.. Part(550, after), .. Lines(550 - (after * 13.6) - 14, 6)]);

        Assert.Contains(read.Blocks.OfType<Paragraph>(), p => p.PlainText.Split("una frase").Length == before + after + 1);
        Assert.Equal(isControlled, read.Styles.DefaultParagraph.WidowControl);
    }

    [Fact]
    public void The_space_over_a_rule_belongs_to_the_text_above()
    {
        var read = Read([.. Lines(550, 4), "0.2 0.4 0.6 rg 60 470 380 1.2 re f", .. Lines(440, 4)]);

        var at = read.Blocks.ToList().FindIndex(b => b is Paragraph { Inlines: [], Format.Borders: not null });
        Assert.InRange(Assert.IsType<Paragraph>(read.Blocks[at - 1]).Format.SpaceAfter ?? 0, 25, 45);
        Assert.Null(Assert.IsType<Paragraph>(read.Blocks[at]).Format.SpaceBefore);
    }

    [Fact]
    public void A_table_with_one_rule_down_separates_the_other_columns_by_their_blank()
    {
        string[][] cells = [["", "antes", "ahora"], ["norte", "2 + 5", "3 + 14"], ["sur", "6 + 5", "7 + 14"]];
        double[] at = [150, 200, 250];
        var read = Read([.. Lines(550, 4), "0 0 0 RG 0.4 w 145 466 m 300 466 l S", "190 438 m 190 480 l S",
            .. cells.SelectMany((row, r) => row.Select((text, c) => Write(text, at[c], 470 - (r * 13.6)))), .. Lines(410, 4)]);

        var table = Assert.Single(read.Blocks.OfType<Table>());
        Assert.Equal(cells, table.Rows.Select(r => r.Cells.Select(c => string.Concat(c.Blocks.OfType<Paragraph>().Select(p => p.PlainText))).ToArray()));
    }

    [Fact]
    public void Numbers_that_end_with_their_label_go_to_the_right()
    {
        // En Courier, a 6 puntos por letra con cuerpo 10: el rótulo ocupa de 100 a 136 y cada número acaba también en 136.
        var read = Read([.. Lines(550, 4), "0 0 0 RG 0.4 w 95 482 m 300 482 l S", "95 466 m 300 466 l S", "95 420 m 300 420 l S",
            Write("Conteo", 100, 470, "F3", 10), Write("Nombre", 200, 470, "F3", 10),
            .. Enumerable.Range(0, 3).SelectMany(i => new[] { Write((i + 2).ToString(CultureInfo.InvariantCulture), 130, 454 - (i * 13.6), "F3", 10), Write("gris", 200, 454 - (i * 13.6), "F3", 10) }), .. Lines(390, 4)]);

        var table = Assert.Single(read.Blocks.OfType<Table>());
        Assert.Equal(4, table.Rows.Length);
        Assert.All(table.Rows.Skip(1), r => Assert.Equal(ParagraphAlignment.Right, ((Paragraph)r.Cells[0].Blocks[0]).Alignment));
        Assert.All(table.Rows.Skip(1), r => Assert.NotEqual(ParagraphAlignment.Right, ((Paragraph)r.Cells[1].Blocks[0]).Alignment));
    }

    /// <summary>Word dibuja cada borde de celda con un rectángulo relleno y cada cruce con otro: tantos cuadrados pequeños no son una curva.</summary>
    [Fact]
    public void A_whole_page_of_a_table_drawn_by_word_is_a_table()
    {
        const int rows = 30, columns = 4;
        var commands = new List<string>();
        for (var r = 0; r <= rows; r++)
        {
            var y = 560 - (r * 15);
            for (var c = 0; c <= columns; c++)
            {
                var x = 50 + (c * 100);
                commands.Add($"0 0 0 rg {x} {y} 0.5 0.5 re f*");
                commands.Add(c < columns ? $"{x + 0.5:0.0} {y} 99.5 0.5 re f*".Replace(',', '.') : string.Empty);
                commands.Add(r < rows ? $"{x} {y - 14.5:0.0} 0.5 14.5 re f*".Replace(',', '.') : string.Empty);
                commands.Add(r < rows && c < columns ? Write($"Dato {r} {c}", x + 5, y - 11, size: 10) : string.Empty);
            }
        }

        var table = Assert.IsType<Table>(Assert.Single(Read([.. commands]).Blocks));
        Assert.Equal((rows, columns), (table.Rows.Length, table.Rows[0].Cells.Length));
        Assert.Equal("Dato 29 3", table.Rows[^1].Cells[^1].PlainText);
    }
}
