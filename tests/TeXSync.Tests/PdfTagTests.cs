using System.Globalization;
using System.Text;
using TeXSync.Formats.Pdf;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>Lo que un PDF dice de sí mismo: los marcadores y las etiquetas de sus títulos, tablas y fórmulas (ADR-0045).</summary>
public sealed class PdfTagTests
{
    public PdfTagTests() => Headless.Start();

    private const string Sentence = "Una frase inventada que ocupa casi todo el ancho de la hoja para que se lea";

    /// <summary>Un trozo de texto marcado de una página.</summary>
    private sealed record Mark(int Page, int Number);

    /// <summary>Una etiqueta con lo que tiene dentro: otras o trozos de texto.</summary>
    private sealed record Tag(string Type, params object[] Kids)
    {
        /// <summary>Lo demás de su diccionario, como sus atributos.</summary>
        public string More { get; init; } = string.Empty;
    }

    /// <summary>Un PDF inventado con sus etiquetas y sus marcadores: las letras F1 y F2 son Times y Times negrita.</summary>
    private sealed class Pdf(int pages)
    {
        private readonly List<string>[] _pages = [.. Enumerable.Range(0, pages).Select(_ => new List<string>())];
        private readonly int[] _marks = new int[pages];

        public List<(string Title, int Page)> Outline { get; } = [];

        /// <summary>El programa que lo firma.</summary>
        public string? Maker { get; init; }

        private static string Show(string text, double left, double y, string font, double size) =>
            string.Create(CultureInfo.InvariantCulture, $"BT /{font} {size} Tf {left} {y} Td ({text}) Tj ET");

        /// <summary>Texto sin etiqueta, como un encabezado de tabla repetido.</summary>
        public void Loose(int page, string text, double left, double y, string font = "F1", double size = 11) => _pages[page].Add(Show(text, left, y, font, size));

        public void Draw(int page, string command) => _pages[page].Add(command);

        public Mark Text(int page, string text, double left, double y, string font = "F1", double size = 11)
        {
            _pages[page].Add($"/Span <</MCID {_marks[page]}>> BDC {Show(text, left, y, font, size)} EMC");
            return new Mark(page, _marks[page]++);
        }

        /// <summary>Un párrafo de relleno con su etiqueta.</summary>
        public Tag Filler(int page, double y, int count = 3) => new("P", [.. Enumerable.Range(0, count).Select(i => (object)Text(page, i == count - 1 ? "Una frase corta." : Sentence, 60, y - (i * 13.6)))]);

        public Document Read(params Tag[] tags)
        {
            var objects = new List<string> { "", "", "<</Type/Font/Subtype/Type1/BaseFont/Times-Roman>>", "<</Type/Font/Subtype/Type1/BaseFont/Times-Bold>>" };
            int Add(string text)
            {
                objects.Add(text);
                return objects.Count;
            }

            var own = _pages.Select((lines, i) =>
            {
                var content = string.Join('\n', lines);
                var stream = Add($"<</Length {content.Length}>> stream\n{content}\nendstream");
                return Add($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 500 600]/StructParents {i}/Resources<</Font<</F1 3 0 R/F2 4 0 R>>>>/Contents {stream} 0 R>>");
            }).ToList();
            var parents = _marks.Select(n => new int[n]).ToArray();
            var root = Add(string.Empty);
            int Place(Tag tag, int parent)
            {
                var id = Add(string.Empty);
                var kids = string.Join(' ', tag.Kids.Select(k =>
                {
                    if (k is Tag inner)
                    {
                        return $"{Place(inner, id)} 0 R";
                    }

                    var mark = (Mark)k;
                    parents[mark.Page][mark.Number] = id;
                    return $"<</Type/MCR/Pg {own[mark.Page]} 0 R/MCID {mark.Number}>>";
                }));
                objects[id - 1] = $"<</Type/StructElem/S/{tag.Type}/P {parent} 0 R{tag.More}/K[{kids}]>>";
                return id;
            }

            var top = tags.Select(t => Place(t, root)).ToList();
            var tree = Add($"<</Nums[{string.Join(' ', parents.Select((p, i) => $"{i} [{string.Join(' ', p.Select(e => $"{e} 0 R"))}]"))}]>>");
            objects[root - 1] = $"<</Type/StructTreeRoot/K[{string.Join(' ', top.Select(t => $"{t} 0 R"))}]/ParentTree {tree} 0 R>>";
            var outline = objects.Count + 1;
            if (Outline.Count > 0)
            {
                Add($"<</Type/Outlines/First {outline + 1} 0 R/Last {outline + Outline.Count} 0 R/Count {Outline.Count}>>");
                foreach (var (i, (title, page)) in Outline.Index())
                {
                    Add($"<</Title({title})/Parent {outline} 0 R/Dest[{own[page]} 0 R/Fit]{(i > 0 ? $"/Prev {outline + i} 0 R" : "")}{(i < Outline.Count - 1 ? $"/Next {outline + i + 2} 0 R" : "")}>>");
                }
            }

            objects[0] = $"<</Type/Catalog/Pages 2 0 R{(tags.Length > 0 ? $"/MarkInfo<</Marked true>>/StructTreeRoot {root} 0 R" : "")}{(Outline.Count > 0 ? $"/Outlines {outline} 0 R" : "")}>>";
            objects[1] = $"<</Type/Pages/Count {own.Count}/Kids[{string.Join(' ', own.Select(p => $"{p} 0 R"))}]>>";
            var info = Maker is null ? string.Empty : $"/Info {Add($"<</Producer({Maker})>>")} 0 R";
            return PdfImport.Load(Encoding.Latin1.GetBytes($"%PDF-1.7\n{string.Join('\n', objects.Select((o, i) => $"{i + 1} 0 obj {o} endobj"))}\ntrailer <</Root 1 0 R{info}>>\n%%EOF"));
        }
    }

    private static List<(string? Style, string Text)> TitlesOf(Document document) =>
        [.. document.Blocks.OfType<Paragraph>().Where(p => p.StyleId?.StartsWith("Heading", StringComparison.Ordinal) == true).Select(p => (p.StyleId, p.PlainText))];

    [Fact]
    public void The_titles_are_the_ones_with_their_tag()
    {
        var pdf = new Pdf(1);
        var read = pdf.Read(
            new Tag("H1", pdf.Text(0, "Resultados", 60, 550, size: 11)), pdf.Filler(0, 530),
            new Tag("H2", pdf.Text(0, "Lo medido en la primera prueba", 60, 480, "F2")), pdf.Filler(0, 460),
            new Tag("P", pdf.Text(0, "Aviso importante", 60, 410, "F2", 14)), pdf.Filler(0, 390));

        // El que se ve como el texto lo es, y lo que solo va en negrita y más grande, no.
        Assert.Equal([("Heading1", "Resultados"), ("Heading2", "Lo medido en la primera prueba")], TitlesOf(read));
    }

    [Fact]
    public void Tags_that_call_everything_a_title_are_not_trusted()
    {
        var pdf = new Pdf(1);
        var read = pdf.Read([new Tag("H1", pdf.Text(0, "Resultados", 60, 550, "F2", 16)), .. Enumerable.Range(0, 20).Select(i => new Tag("H1", pdf.Text(0, Sentence, 60, 520 - (i * 13.6))))]);

        Assert.Equal([("Heading1", "Resultados")], TitlesOf(read));
    }

    [Fact]
    public void Bookmarks_with_only_the_chapters_do_not_hide_the_numbered_sections()
    {
        var pdf = new Pdf(3);
        string[] chapters = ["Antecedentes del problema", "Materiales y bombas", "Resultados"];
        for (var i = 0; i < 3; i++)
        {
            pdf.Outline.Add((chapters[i], i));
            pdf.Loose(i, $"{i + 1}", 60, 550, "F2", 15);
            pdf.Loose(i, chapters[i], 80, 550, "F2", 15);
            pdf.Loose(i, Sentence, 60, 525);
            pdf.Loose(i, "Una frase corta.", 60, 511.4);
            pdf.Loose(i, $"{i + 1}.1", 60, 480, "F2", 12);
            pdf.Loose(i, "Un apartado", 90, 480, "F2", 12);
            pdf.Loose(i, Sentence, 60, 460);
            pdf.Loose(i, "Una frase corta.", 60, 446.4);
            pdf.Loose(i, "Una frase destacada", 60, 415, "F2", 18);
            pdf.Loose(i, Sentence, 60, 390);
        }

        var titles = TitlesOf(pdf.Read());
        Assert.Equal(["Heading1", "Heading2", "Heading1", "Heading2", "Heading1", "Heading2"], titles.Select(t => t.Style));
        Assert.All(titles.Where(t => t.Style == "Heading2"), t => Assert.EndsWith("Un apartado", t.Text, StringComparison.Ordinal));
    }

    [Fact]
    public void A_table_without_rules_keeps_its_rows_and_its_merged_cells()
    {
        var pdf = new Pdf(1);
        Tag Cell(string text, double left, double y, string type = "TD") => new(type, new Tag("P", pdf.Text(0, text, left, y)));
        var read = pdf.Read(pdf.Filler(0, 550), new Tag("Table",
                new Tag("TR", Cell("Prueba", 66, 490, "TH"), Cell("Medidas", 230, 490, "TH") with { More = "/A<</O/Table/ColSpan 2>>" }),
                new Tag("TR", Cell("Primera", 66, 474), Cell("12.5", 200, 474), Cell("13.1", 320, 474)),

                // Una celda de dos renglones y otra vacía.
                new Tag("TR", new Tag("TD", new Tag("P", pdf.Text(0, "Segunda, con", 66, 458), pdf.Text(0, "otra bomba", 66, 444))), new Tag("TD"), Cell("14.0", 320, 458))),
            pdf.Filler(0, 410));

        var table = Assert.Single(read.Blocks.OfType<Table>());
        Assert.Equal([["Prueba", "Medidas"], ["Primera", "12.5", "13.1"], ["Segunda, con otra bomba", "", "14.0"]], table.Rows.Select(r => r.Cells.Select(c => c.PlainText.Replace('\n', ' ')).ToArray()));
        Assert.Equal(2, table.Rows[0].Cells[1].GridSpan);
        Assert.True(table.Rows[0].RepeatHeader);
    }

    [Fact]
    public void A_table_cut_between_two_pages_is_one_also_in_the_middle_of_a_row()
    {
        var pdf = new Pdf(2);
        Tag Row(params (string Text, double Left, int Page, double Y)[] cells) => new("TR", [.. cells.Select(c => (object)new Tag("TD", new Tag("P", pdf.Text(c.Page, c.Text, c.Left, c.Y))))]);
        Tag[] before = [pdf.Filler(0, 550, 30)];
        var header = new Tag("TR", new Tag("TH", pdf.Text(0, "Prueba", 66, 110, "F2")), new Tag("TH", pdf.Text(0, "Lo que se vio", 240, 110, "F2")));
        var first = Row(("Primera", 66, 0, 94), ("Nada raro", 240, 0, 94));
        var cut = new Tag("TR", new Tag("TD", pdf.Text(0, "Segunda", 66, 78)), new Tag("TD", new Tag("P", pdf.Text(0, "Una fuga de agua en", 240, 78), pdf.Text(1, "la junta de arriba", 240, 530))));

        // El encabezado se repite en la segunda página, sin etiqueta.
        pdf.Loose(1, "Prueba", 66, 550, "F2");
        pdf.Loose(1, "Lo que se vio", 240, 550, "F2");
        var last = Row(("Tercera", 66, 1, 512), ("Ninguna fuga", 240, 1, 512));
        var read = pdf.Read([.. before, new Tag("Table", header, first, cut, last), pdf.Filler(1, 470, 8)]);

        var table = Assert.Single(read.Blocks.OfType<Table>());
        Assert.Equal([["Prueba", "Lo que se vio"], ["Primera", "Nada raro"], ["Segunda", "Una fuga de agua en la junta de arriba"], ["Tercera", "Ninguna fuga"]], table.Rows.Select(r => r.Cells.Select(c => c.PlainText).ToArray()));
        Assert.Equal([true, false, false, false], table.Rows.Select(r => r.RepeatHeader));
    }

    [Theory]
    [InlineData("/Alt(\\\\\\(\\\\frac{a}{b}+1\\\\\\))", @"\frac{a}{b}+1")]
    [InlineData("/A<</O/MSFT_Office/MSFT_MathML(<math xmlns=\"http://www.w3.org/1998/Math/MathML\"><mfrac><mi>a</mi><mi>b</mi></mfrac><mo>+</mo><mn>1</mn></math>)>>", @"\frac{a}{b}+1")]
    public void A_formula_is_the_one_the_file_carries(string more, string latex)
    {
        var pdf = new Pdf(1);
        var read = pdf.Read(pdf.Filler(0, 550),
            new Tag("P", pdf.Text(0, "La suma es", 60, 490), new Tag("Formula", pdf.Text(0, "a", 125, 494, size: 8), pdf.Text(0, "b", 125, 485, size: 8), pdf.Text(0, "+1", 132, 490)) { More = more }, pdf.Text(0, "en este caso.", 150, 490)),
            pdf.Filler(0, 460));

        var formula = Assert.Single(read.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Equation>());
        Assert.Equal(latex, formula.Latex.Replace(" ", string.Empty, StringComparison.Ordinal));
        Assert.Contains(read.Blocks.OfType<Paragraph>(), p => p.PlainText.StartsWith("La suma es", StringComparison.Ordinal) && p.PlainText.EndsWith("en este caso.", StringComparison.Ordinal));
    }

    [Fact]
    public void A_pdf_made_with_latex_is_recognized_with_its_drawings()
    {
        static Document Made(string? maker, bool withDrawing)
        {
            var pdf = new Pdf(1) { Maker = maker };
            for (var i = 0; i < 4; i++)
            {
                pdf.Loose(0, Sentence, 60, 700 - (i * 13.6));
            }

            if (withDrawing)
            {
                // Dos cajas unidas por una flecha, como las dibuja TikZ: trazos en la propia página.
                pdf.Draw(0, "0.4 w 100 500 60 40 re S 260 500 60 40 re S 160 520 m 254 520 l S 260 520 m 252 524 l 254 520 l 252 516 l 251 515 l h f");
            }

            return pdf.Read();
        }

        Assert.Equal(new DocumentOrigin(true, 1), Made("pdfTeX-1.40.28", withDrawing: true).Origin);
        Assert.Equal(new DocumentOrigin(true), Made("LuaHBTeX, Version 1.18.0", withDrawing: false).Origin);
        Assert.Equal(new DocumentOrigin(false), Made("LibreOffice 24.2", withDrawing: true).Origin);
        Assert.Equal(new DocumentOrigin(false), Made("TeXSync 0.1", withDrawing: false).Origin);
        Assert.StartsWith("El PDF se hizo con LaTeX. Un dibujo suyo", App.MainWindow.AboutCopy(Made("pdfTeX-1.40.28", withDrawing: true)), StringComparison.Ordinal);
    }
}
