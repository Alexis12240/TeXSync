using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using TeXSync.App;
using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Lo que se completó de funciones que ya había: buscar, autocorregir, letras, tablas, columnas, cambios por autor y regla.</summary>
public sealed class PolishedToolsTests
{
    public PolishedToolsTests() => Headless.Start();

    private static Document Blank(params string[] texts) =>
        DocxFile.New(PageSetup.ForRegion("MX"), "es-MX") with { Blocks = [.. texts.Select(t => new Paragraph(null, [new TextRun(t)]))] };

    private static Document Reload(Document document)
    {
        var saved = Packages.Save(document);
        Assert.Empty(Packages.SchemaErrorList(saved));
        return Packages.Load(saved);
    }

    private static string[] Found(string text, string query, SearchOptions options) =>
        [.. (TextSearch.Create(query, options)?.In(text) ?? []).Select(m => text.Substring(m.Start, m.Length))];

    // Buscar y reemplazar.

    [Fact]
    public void Accents_can_be_ignored_but_the_ene_is_another_letter()
    {
        var loose = new SearchOptions(IgnoreAccents: true);
        Assert.Equal(["fórmula", "Formula", "FÓRMULA"], Found("La fórmula, Formula y FÓRMULA", "formula", loose));
        Assert.Equal(["formula"], Found("formula", "fórmula", loose));
        Assert.Empty(Found("La fórmula", "formula", default));
        Assert.Empty(Found("año", "ano", loose));
    }

    [Fact]
    public void A_regular_expression_finds_and_replaces_with_its_groups()
    {
        var regex = new SearchOptions(Regex: true);
        Assert.Equal(["12", "345"], Found("de 12 a 345", @"\d+", regex));
        Assert.Equal(["uno"], Found("uno unos", "un.", regex with { WholeWord = true }));
        Assert.Empty(Found("aaa", "b*", regex));
        Assert.Null(TextSearch.Create("(sin cerrar", regex));

        var document = Blank("Fig. 3 y Fig. 12", "Ángel Pérez");
        var (replaced, count) = document.ReplaceAll(@"Fig\. (\d+)", "Figura $1 ($&, $$, $9)", regex);
        Assert.Equal(2, count);
        Assert.Equal("Figura 3 (Fig. 3, $, $9) y Figura 12 (Fig. 12, $, $9)", replaced.Blocks[0].PlainText);

        // Los grupos salen del texto de verdad, con sus acentos.
        Assert.Equal("Pérez, Ángel", document.ReplaceAll(@"(\w+) (perez)", "$2, $1", regex with { IgnoreAccents = true }).Document.Blocks[1].PlainText);

        // Sin expresión regular, el dólar es un dólar y la barra, una barra.
        Assert.Equal(@"$1\n y Fig. 12", document.ReplaceAll("Fig. 3", @"$1\n").Document.Blocks[0].PlainText);
    }

    [Fact]
    public void A_regular_expression_that_gets_tangled_gives_up()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Empty(Found(new string('a', 60) + "!", "^(a+)+$", new SearchOptions(Regex: true)));
        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 10);
    }

    [Fact]
    public void Replacing_with_track_changes_leaves_the_old_and_the_new()
    {
        var editor = new DocumentEditor(Blank("uno dos uno")) { Author = "Ana", TrackChanges = true };
        editor.SetSearch("uno");
        Assert.Equal(2, editor.ReplaceAll("tres"));

        var paragraph = (Paragraph)editor.Document.Blocks[0];
        Assert.Equal("unotres dos unotres", paragraph.PlainText);
        Assert.Equal(4, editor.AllRevisions().Count);

        // Otra vez no vuelve a tocar lo que ya está tachado.
        Assert.Equal(0, editor.ReplaceAll("tres"));
        Assert.Equal("tres dos tres", editor.Document.ResolveAllRevisions(accept: true).Blocks[0].PlainText);
        Assert.Equal("uno dos uno", editor.Document.ResolveAllRevisions(accept: false).Blocks[0].PlainText);

        editor.Undo();
        Assert.Equal("uno dos uno", editor.Document.Blocks[0].PlainText);
        Assert.True(editor.FindNext());
        Assert.True(editor.ReplaceCurrent("tres"));
        Assert.Equal("unotres dos uno", editor.Document.Blocks[0].PlainText);
        Reload(editor.Document);
    }

    // Autocorrección.

    private static string Typed(string keys, AutoCorrectRules rules)
    {
        var editor = new DocumentEditor(DocxFile.New(PageSetup.ForRegion("MX"), "es-MX")) { Corrections = rules };
        editor.MoveToDocumentEdge(end: false, extend: false);
        foreach (var c in keys)
        {
            editor.Type(c.ToString());
        }

        return editor.Document.Blocks[0].PlainText;
    }

    [Fact]
    public void Each_correction_can_be_turned_off_on_its_own()
    {
        const string Keys = "hola \"x\" (c) uno--dos ";
        Assert.Equal("Hola “x” © uno—dos ", Typed(Keys, AutoCorrectRules.Default));
        Assert.Equal("hola “x” © uno—dos ", Typed(Keys, new(Capitals: false)));
        Assert.Equal("Hola \"x\" © uno—dos ", Typed(Keys, new(Quotes: false)));
        Assert.Equal("Hola “x” (c) uno—dos ", Typed(Keys, new(Symbols: false)));
        Assert.Equal("Hola “x” © uno--dos ", Typed(Keys, new(Dashes: false)));
        Assert.Equal("1. ", Typed("1. ", new(Lists: false)));
    }

    [Fact]
    public void Own_words_are_replaced_when_they_end()
    {
        var rules = new AutoCorrectRules { Own = [("qeu", "que"), ("dpto", "departamento"), ("PID", "control PID")] };
        Assert.Equal("Que lo que (que) ", Typed("qeu lo qeu (qeu) ", rules));
        Assert.Equal("El departamento, qeus ", Typed("el dpto, qeus ", rules));
        Assert.Equal("Un control PID y pid ", Typed("un PID y pid ", rules));
    }

    [Fact]
    public void Own_words_are_kept_in_the_settings()
    {
        var before = Settings.CorrectWords;
        try
        {
            Settings.CorrectWords = string.Empty;
            Corrections.Add(" qeu ", "que");
            Corrections.Add("dpto", "departamento de\tventas");
            Corrections.Add("qeu", "qué");
            Assert.Equal([("dpto", "departamento de ventas"), ("qeu", "qué")], Corrections.Words);
            Corrections.Remove("dpto");
            Assert.Equal([("qeu", "qué")], Corrections.Rules.Own);
            Assert.False(Corrections.IsWord("dos palabras"));
            Assert.False(Corrections.IsWord("  "));
        }
        finally
        {
            Settings.CorrectWords = before;
        }
    }

    // Fuente.

    [Fact]
    public void The_font_dialog_changes_the_space_the_width_and_the_height_of_the_letters()
    {
        Func<RunFormat, RunFormat>? change = null;
        Headless.Run(() =>
        {
            var dialog = new FontDialog(["Arial"], ParagraphStyle.Default, default, LetterControls.All, null);
            Assert.Null(dialog.FindControl<CheckBox>("HiddenBox")!.IsChecked);
            dialog.FindControl<NumericUpDown>("SpacingBox")!.Value = 1.5m;
            dialog.FindControl<NumericUpDown>("ScaleBox")!.Value = 80;
            dialog.FindControl<NumericUpDown>("RaiseBox")!.Value = -3;
            change = dialog.Change;
        });

        // Lo que no se tocó se queda: la parte oculta sigue oculta.
        var changed = change!(new RunFormat { Hidden = true, Bold = true });
        Assert.Equal((1.5, 0.8, -3d, true, true), (changed.LetterSpacing, changed.LetterScale, changed.Raise, changed.Hidden, changed.Bold));

        var document = Reload(Blank("uno dos").ChangeFormat(new(BlockPath.Top(0), 0), new(BlockPath.Top(0), 3), _ => changed with { Bold = false }));
        var run = ((Paragraph)document.Blocks[0]).Inlines.OfType<TextRun>().First();
        Assert.Equal((1.5, 0.8, -3d, true), (run.Format.LetterSpacing, run.Format.LetterScale, run.Format.Raise, run.Format.Hidden));
    }

    [Fact]
    public void The_editor_knows_whether_the_selection_is_hidden()
    {
        var editor = new DocumentEditor(Blank("uno dos"));
        editor.MoveToDocumentEdge(end: false, extend: false);
        editor.MoveHorizontal(3, extend: true);
        editor.ChangeFormat(f => f with { Hidden = true });
        Assert.True(editor.SelectionIsHidden);
        editor.SelectAll();
        Assert.Null(editor.SelectionIsHidden);
        editor.ChangeFormat(f => f with { Hidden = false });
        Assert.False(editor.SelectionIsHidden);
    }

    // Tablas.

    private static Document TableOf(string properties, int[] grid, params string[][] rows) => OfficeLayoutTests.Load(
        $"<w:tbl><w:tblPr>{properties}</w:tblPr><w:tblGrid>{string.Concat(grid.Select(g => $"<w:gridCol w:w=\"{g}\"/>"))}</w:tblGrid>"
        + string.Concat(rows.Select(r => "<w:tr>" + string.Concat(r.Select((c, i) => $"<w:tc><w:tcPr><w:tcW w:w=\"{grid[i]}\" w:type=\"dxa\"/></w:tcPr>{OfficeLayoutTests.P(c)}</w:tc>")) + "</w:tr>"))
        + "</w:tbl>" + OfficeLayoutTests.P("fin"));

    private static DocumentEditor InCell(Document document)
    {
        var editor = new DocumentEditor(document);
        editor.MoveToDocumentEdge(end: false, extend: false);
        return editor;
    }

    private static double[] Widths(Document document) => [.. ((Table)document.Blocks[0]).Grid.Select(g => g.Points)];

    private static double[] Seen(Document document, Func<Rect, double> measure) => [.. PageLayout.Paginate(document)[0].Items.OfType<CellPrimitive>().Select(c => measure(c.Box))];

    [Theory]
    [InlineData("<w:tblW w:w=\"5000\" w:type=\"pct\"/>")]
    [InlineData("<w:tblW w:w=\"9000\" w:type=\"dxa\"/>")]
    [InlineData("<w:tblW w:w=\"0\" w:type=\"auto\"/>")]
    public void A_table_fits_its_content_and_then_the_page_also_in_word(string width)
    {
        var editor = InCell(TableOf(width, [3000, 3000, 3000], ["a", "una celda con texto", "b"]));
        editor.FitColumnsToContent();
        var fitted = Widths(editor.Document);
        Assert.InRange(fitted[0], 5, 40);
        Assert.InRange(fitted[1], 2 * fitted[0], 200);

        var reloaded = Reload(editor.Document);
        Assert.All(Seen(reloaded, b => b.Width * 0.75).Zip(fitted), p => Assert.Equal(p.Second, p.First, 0.5));
        Assert.Single(PageLayout.Paginate(reloaded)[0].Items.OfType<TextPrimitive>(), t => t.Path is [0, 0, 1, 0]);

        editor.FitColumnsToPage();
        Assert.Equal(editor.CurrentPage.TextWidth().Points, Widths(editor.Document).Sum(), 0.5);
        Assert.Equal(editor.CurrentPage.TextWidth().Points, Seen(Reload(editor.Document), b => b.Width * 0.75).Sum(), 1.0);
        Assert.Equal(fitted[1] / fitted[0], Widths(editor.Document)[1] / Widths(editor.Document)[0], 0.05);

        editor.Undo();
        Assert.Equal(fitted, Widths(editor.Document));
    }

    [Fact]
    public void Long_texts_share_the_page_when_a_table_fits_its_content()
    {
        var editor = InCell(TableOf(string.Empty, [2000, 2000], ["a", string.Join(' ', Enumerable.Repeat("palabra", 60))]));
        editor.FitColumnsToContent();
        Assert.Equal(editor.CurrentPage.TextWidth().Points, Widths(editor.Document).Sum(), 1.0);
    }

    [Fact]
    public void Rows_get_the_same_height()
    {
        var editor = InCell(TableOf(string.Empty, [1500, 3000], ["a", "b"], ["c", string.Join(' ', Enumerable.Repeat("palabra", 30))], ["d", "e"]));
        editor.DistributeRows();
        var heights = Seen(editor.Document, b => b.Height);
        Assert.All(heights, h => Assert.Equal(heights[0], h, 1.0));

        // Repetirlo no las hace crecer, y en Word siguen iguales.
        editor.DistributeRows();
        Assert.Equal(heights[0], Seen(editor.Document, b => b.Height)[0], 0.5);
        Assert.All(Seen(Reload(editor.Document), b => b.Height), h => Assert.Equal(heights[0], h, 1.0));
    }

    // Columnas.

    [Fact]
    public void Columns_by_hand_always_fill_the_text()
    {
        TextColumns? uneven = null, equal = null;
        var page = PageSetup.ForRegion("MX");
        var text = page.TextWidth().Inches * 2.54;
        Headless.Run(() =>
        {
            var dialog = new ColumnsDialog(page, default);
            Assert.Null(dialog.Columns);
            dialog.FindControl<NumericUpDown>("CountBox")!.Value = 3;
            equal = dialog.Columns;
            dialog.FindControl<CheckBox>("EqualBox")!.IsChecked = false;
            dialog.Boxes[0].Width.Value = 3;
            dialog.Boxes[1].Width.Value = 40; // No cabe: se queda con lo que hay.
            uneven = dialog.Columns;
        });

        Assert.Equal((3, 0), (equal!.Count, equal.Widths.Length));
        Assert.Equal(3, uneven!.Widths[0].Width.Inches * 2.54, 0.01);
        Assert.Equal(text, uneven.Widths.Sum(w => (w.Width + w.Space).Inches * 2.54), 0.05);
        Assert.Equal(1, uneven.Widths[2].Width.Inches * 2.54, 0.02);

        var document = Blank("uno");
        var editor = new DocumentEditor(document);
        editor.SetPage(p => p with { Columns = uneven });
        var saved = new DocumentEditor(Reload(editor.Document)).CurrentPage.Columns!;
        Assert.Equal(uneven.Widths.Select(w => w.Width.Points), saved.Widths.Select(w => w.Width.Points), (a, b) => Math.Abs(a - b) < 0.1);
    }

    // Control de cambios.

    private static IBrush? Ink(Document document, int paragraph) =>
        PageLayout.Paginate(document)[0].Items.OfType<TextPrimitive>().First(t => t.Path is [var p] && p == paragraph).Line.TextRuns[0].Properties!.ForegroundBrush;

    [Fact]
    public void Each_author_has_a_color()
    {
        static Paragraph By(string author, string kind) => new(null, [new TextRun("texto") { Wrapper = Editing.Revision(kind, author, DateTimeOffset.UnixEpoch) }]);
        var document = Blank() with { Blocks = [By("Ana", Wrapper.Insertion), By("Luis", Wrapper.Insertion), By("Luis", Wrapper.Deletion), By("Eva", Wrapper.Insertion), By("Ana", Wrapper.Deletion)] };
        var inks = Enumerable.Range(0, 5).Select(p => Ink(document, p)).ToList();

        Assert.Equal(Color.Parse("#1D6F42"), ((ISolidColorBrush)inks[0]!).Color); // El primero, como siempre.
        Assert.Equal(Color.Parse("#C00000"), ((ISolidColorBrush)inks[4]!).Color);
        Assert.Same(inks[1], inks[2]);
        Assert.Equal(4, inks.Distinct().Count());
    }
}
