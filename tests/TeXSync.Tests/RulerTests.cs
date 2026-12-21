using System.Collections.Immutable;
using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;
using Marker = TeXSync.Rendering.DocumentEditor.IndentMarker;

namespace TeXSync.Tests;

/// <summary>La regla: qué muestra del párrafo del cursor y qué cambia arrastrar sus marcas.</summary>
public sealed class RulerTests
{
    public RulerTests() => Headless.Start();

    private const double Inch = 96;

    private static DocumentEditor Editor(params ImmutableArray<TabStop> styleTabs)
    {
        var document = DocxFile.New(PageSetup.ForRegion("MX"), "es-MX");
        document = document with
        {
            Styles = document.Styles with { DefaultParagraph = document.Styles.DefaultParagraph with { Tabs = styleTabs } },
            Blocks = [new Paragraph(null, [new TextRun("Primera línea de un párrafo que ocupa varias líneas. " + string.Join(' ', Enumerable.Repeat("relleno", 40)))])],
        };
        return new DocumentEditor(document);
    }

    private static ParagraphFormat Format(DocumentEditor editor) => ((Paragraph)editor.Document.Blocks[0]).Format;

    [Fact]
    public void The_ruler_shows_the_margins_and_the_indents_of_the_paragraph()
    {
        var editor = Editor();
        var ruler = editor.Ruler()!.Value;
        Assert.Equal(8.5 * Inch, ruler.PageWidth, 1);
        Assert.Equal(1 * Inch, ruler.Left, 1); // Carta con márgenes de una pulgada.
        Assert.Equal(6.5 * Inch, ruler.Width, 1);
        Assert.True(ruler.Margins);
        Assert.Equal(ruler.Left, ruler.X(Marker.FirstLine), 1);
        Assert.Equal(ruler.Left + ruler.Width, ruler.X(Marker.Right), 1);
    }

    [Fact]
    public void Dragging_the_indent_markers_changes_the_paragraph_like_in_Word()
    {
        var editor = Editor();
        var left = editor.Ruler()!.Value.Left;

        // El cuadro mueve todo el párrafo; el triángulo de arriba, solo la primera línea.
        editor.MoveIndent(Marker.Left, left + Inch);
        Assert.Equal(72, Format(editor).LeftIndent);
        editor.MoveIndent(Marker.FirstLine, left + (1.5 * Inch));
        Assert.Equal(36, Format(editor).FirstLineIndent);

        // El triángulo de abajo hace sangría francesa sin mover la primera línea.
        editor.MoveIndent(Marker.Hanging, left + (2 * Inch));
        Assert.Equal((144d, -36d), (Format(editor).LeftIndent!.Value, Format(editor).FirstLineIndent!.Value));
        Assert.Equal(left + (1.5 * Inch), editor.Ruler()!.Value.X(Marker.FirstLine), 1);

        editor.MoveIndent(Marker.Right, left + (6 * Inch));
        Assert.Equal(36, Format(editor).RightIndent);

        // Y la maquetación lo respeta: la segunda línea empieza en la sangría izquierda.
        var lines = editor.Pages[0].Items.OfType<TextPrimitive>().OrderBy(l => l.Origin.Y).ToList();
        Assert.Equal(left + (1.5 * Inch), lines[0].Origin.X, 1);
        Assert.Equal(left + (2 * Inch), lines[1].Origin.X, 1);
    }

    [Fact]
    public void Tabs_are_added_moved_and_removed_and_the_style_ones_are_cleared()
    {
        var editor = Editor(new TabStop(108));
        var left = editor.Ruler()!.Value.Left;
        Assert.Equal([108d], editor.Ruler()!.Value.Tabs.Select(t => t.Position));

        editor.AddTab(left + Inch, TabAlignment.Center);
        Assert.Equal([new TabStop(72, TabAlignment.Center)], Format(editor).Tabs);

        editor.MoveTab(Format(editor).Tabs[0], left + (2 * Inch));
        Assert.Equal([new TabStop(144, TabAlignment.Center)], Format(editor).Tabs);

        // La del estilo no se puede borrar del párrafo: se anula, como en Word.
        editor.MoveTab(new TabStop(108), null);
        Assert.Equal([new TabStop(108, TabAlignment.Clear), new TabStop(144, TabAlignment.Center)], Format(editor).Tabs.OrderBy(t => t.Position));
        Assert.Equal([144d], editor.Ruler()!.Value.Tabs.Select(t => t.Position));

        // Y Word lo lee igual.
        var bytes = Packages.Save(editor.Document);
        Assert.Empty(Packages.SchemaErrorList(bytes));
        Assert.Equal(Format(editor).Tabs, ((Paragraph)Packages.Load(bytes).Blocks[0]).Format.Tabs);
    }

    [Fact]
    public void Dragging_a_margin_changes_the_page_and_columns_show_their_own_edges()
    {
        var editor = Editor();
        editor.MoveMargin(right: false, 1.5 * Inch);
        editor.MoveMargin(right: true, 7.5 * Inch);
        Assert.Equal((108d, 72d), (editor.CurrentPage.Margins.Left.Points, editor.CurrentPage.Margins.Right.Points));
        Assert.Equal(1.5 * Inch, editor.Ruler()!.Value.Left, 1);

        // En columnas, la regla va de borde a borde de la columna y los márgenes no se arrastran.
        editor.SetPage(page => page with { Columns = new TextColumns(2, TextColumns.DefaultSpacing) });
        var ruler = editor.Ruler()!.Value;
        Assert.False(ruler.Margins);
        Assert.Equal(1.5 * Inch, ruler.Left, 1);
        Assert.Equal(((6 * Inch) - (0.5 * Inch)) / 2, ruler.Width, 1);
    }
}
