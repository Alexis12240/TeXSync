using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Columnas de texto: el texto llena una y pasa a la siguiente; se leen y se guardan en Word.</summary>
public sealed class ColumnTests
{
    public ColumnTests() => Headless.Start();

    private static readonly string Long = string.Join(' ', Enumerable.Repeat("Texto que llena varias líneas de la columna.", 400));

    private static Document Article(TextColumns? columns, params string[] paragraphs)
    {
        var document = DocxFile.New(PageSetup.ForRegion("MX"), "es-MX");
        return document with { Page = document.Page! with { Columns = columns }, Blocks = [.. paragraphs.Select(p => new Paragraph(null, [new TextRun(p)]))] };
    }

    private static List<double> Lefts(LaidOutPage page) =>
        [.. page.Items.OfType<TextPrimitive>().Select(l => Math.Round(l.Origin.X)).Distinct().Order()];

    [Fact]
    public void Text_fills_the_first_column_then_the_second_from_the_top()
    {
        var page = PageLayout.Paginate(Article(new TextColumns(2, TextColumns.DefaultSpacing), Long))[0];
        var lefts = Lefts(page);
        Assert.Equal(2, lefts.Count);

        // Cada columna mide la mitad del texto menos la mitad del espacio entre ellas: 3 in en Carta con márgenes de 1 in.
        Assert.Equal(96 * 3.5, lefts[1] - lefts[0], 1);
        var second = page.Items.OfType<TextPrimitive>().Where(l => Math.Round(l.Origin.X) == lefts[1]).ToList();
        var first = page.Items.OfType<TextPrimitive>().Where(l => Math.Round(l.Origin.X) == lefts[0]).ToList();
        Assert.Equal(first.Min(l => l.Origin.Y), second.Min(l => l.Origin.Y));
        Assert.True(first.Max(l => l.Bounds.Right) <= lefts[1] - 40);
        Assert.Empty(page.Items.OfType<LinePrimitive>());
    }

    [Fact]
    public void A_separator_line_and_a_column_break_work_like_in_Word()
    {
        var page = PageLayout.Paginate(Article(new TextColumns(3, TextColumns.DefaultSpacing, Separator: true), "Uno\vDos", "Tres"))[0];
        var lines = page.Items.OfType<TextPrimitive>().OrderBy(l => l.Origin.X).ToList();
        Assert.Equal(2, Lefts(page).Count); // «Dos» y «Tres» pasan a la segunda columna.
        Assert.Equal(2, page.Items.OfType<LinePrimitive>().Count());

        // En una sola columna, el salto de columna pasa a la página siguiente.
        Assert.Equal(2, PageLayout.Paginate(Article(null, "Uno\vDos")).Length);
    }

    [Fact]
    public void Columns_are_saved_to_Word_and_read_back()
    {
        var two = Save(Article(new TextColumns(2, Length.FromInches(0.3), Separator: true), "Texto"));
        Assert.Contains("<w:cols w:space=\"432\" w:num=\"2\" w:sep=\"1\"", DocumentXml(two), StringComparison.Ordinal);
        Assert.Empty(SchemaErrorList(two));
        Assert.Equal(new TextColumns(2, Length.FromInches(0.3), Separator: true), Load(two).Page!.Columns);

        var uneven = new TextColumns(2, TextColumns.DefaultSpacing) { Widths = [(Length.FromInches(2), Length.FromInches(0.5)), (Length.FromInches(4), Length.Zero)] };
        var saved = Save(Article(uneven, "Texto"));
        Assert.Contains("w:equalWidth=\"0\"", DocumentXml(saved), StringComparison.Ordinal);
        Assert.Empty(SchemaErrorList(saved));
        Assert.Equal(uneven, Load(saved).Page!.Columns);

        var page = PageLayout.Paginate(Article(uneven, Long))[0];
        Assert.Equal(96 * 2.5, Lefts(page)[1] - Lefts(page)[0], 1);

        // Volver a una columna quita el elemento.
        Assert.DoesNotContain("<w:cols", DocumentXml(Save(Load(two) with { Page = Load(two).Page! with { Columns = null } })), StringComparison.Ordinal);
    }

    [Fact]
    public void Columns_before_a_continuous_section_break_end_at_the_same_height()
    {
        // Seis párrafos en dos columnas y, tras un salto continuo, un párrafo a todo el ancho.
        var document = Article(null, [.. Enumerable.Range(1, 6).Select(i => $"Párrafo {i}: " + string.Join(' ', Enumerable.Repeat("texto de relleno", 12))), "Después"]);
        var columns = document.Page! with { Columns = new TextColumns(2, TextColumns.DefaultSpacing) };
        var closing = (Paragraph)document.Blocks[5];
        document = document.ReplaceBlock(5, closing with { Section = new Section(columns, HeaderSet.Empty) }) with { LastSectionStart = SectionStart.Continuous };

        var page = PageLayout.Paginate(document)[0];
        var lines = page.Items.OfType<TextPrimitive>().ToList();
        var after = lines.Single(l => l.Path[0] == 6);
        var lefts = lines.Where(l => l != after).Select(l => Math.Round(l.Origin.X)).Distinct().Order().ToList();
        Assert.Equal(2, lefts.Count);
        var first = lines.Where(l => l != after && Math.Round(l.Origin.X) == lefts[0]).ToList();
        var second = lines.Where(l => l != after && Math.Round(l.Origin.X) == lefts[1]).ToList();
        Assert.Equal(first.Min(l => l.Bounds.Top), second.Min(l => l.Bounds.Top), 1);

        // Las dos columnas acaban a menos de un párrafo de distancia y el texto siguiente va justo debajo de la más baja.
        var bottom = Math.Max(first.Max(l => l.Bounds.Bottom), second.Max(l => l.Bounds.Bottom));
        Assert.True(Math.Abs(first.Max(l => l.Bounds.Bottom) - second.Max(l => l.Bounds.Bottom)) < 80);
        Assert.True(after.Bounds.Top >= bottom && after.Bounds.Top < bottom + 40);
    }
}
