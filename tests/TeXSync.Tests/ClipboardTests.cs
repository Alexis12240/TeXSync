using TeXSync.Fidelity;
using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Copiar y pegar con formato: dentro del mismo documento, entre documentos y en el editor.</summary>
public sealed class ClipboardTests
{
    public ClipboardTests() => Headless.Start();

    private static TextPosition At(int paragraph, int offset) => new(BlockPath.Top(paragraph), offset);

    [Fact]
    public void Text_copied_inside_a_paragraph_keeps_its_runs_and_takes_the_target_paragraph_format()
    {
        var document = new Document(
        [
            new Paragraph("Heading1", [new TextRun("uno "), new TextRun("dos", new RunFormat(Bold: true, Size: 20)), new TextRun(" tres")]),
            new Paragraph(null, [new TextRun("AB")]) { Alignment = ParagraphAlignment.Center },
        ]);

        var clipping = document.Copy(At(0, 2), At(0, 7));
        Assert.Equal("o dos", clipping.PlainText);

        var (pasted, caret) = document.Paste(At(1, 1), clipping);

        var target = (Paragraph)pasted.Blocks[1];
        Assert.Equal("Ao dosB", target.PlainText);
        Assert.Null(target.StyleId);
        Assert.Equal(ParagraphAlignment.Center, target.Alignment);
        Assert.Contains(target.Inlines, i => i is TextRun { Text: "dos", Format: { Bold: true, Size: 20 } });
        Assert.Equal(At(1, 6), caret);
        Assert.Equal(2, pasted.Blocks.Length);
    }

    [Fact]
    public void Several_paragraphs_split_the_target_and_keep_their_styles()
    {
        var document = new Document(
        [
            new Paragraph("Heading1", [new TextRun("Título")]),
            new Paragraph(null, [new TextRun("cuerpo")]),
            new Paragraph(null, [new TextRun("XY")]),
        ]);

        var clipping = document.Copy(At(0, 0), At(1, 3));
        var (pasted, caret) = document.Paste(At(2, 1), clipping);

        Assert.Equal(["Título", "cuerpo", "XTítulo", "cueY"], pasted.Blocks.Select(b => b.PlainText));
        Assert.Null(((Paragraph)pasted.Blocks[2]).StyleId); // Se une a lo que había a la izquierda.
        Assert.Equal(At(3, 3), caret);

        // Al principio de un párrafo, el primero pegado conserva su estilo.
        var (atStart, _) = document.Paste(At(2, 0), clipping);
        Assert.Equal("Heading1", ((Paragraph)atStart.Blocks[2]).StyleId);
        Assert.Equal(["Título", "cuerpo", "Título", "cueXY"], atStart.Blocks.Select(b => b.PlainText));
    }

    [Fact]
    public void Pasting_into_another_document_brings_lists_images_and_missing_styles()
    {
        var source = Load(CorpusGenerator.Features());
        var lists = Load(CorpusGenerator.Lists());
        var target = DocxFile.New(PageSetup.ForRegion("ES"), "es-ES");

        // Todo el documento de funciones: título, tablas, imágenes, vínculo, cambios controlados y ecuación.
        var all = source.Copy(At(0, 0), new TextPosition(BlockPath.Top(source.Blocks.Length - 1), 0));
        var (pasted, _) = target.Paste(target.Start()!.Value, all);

        Assert.Contains(pasted.Blocks, b => b is Table);
        Assert.Equal(source.Resources.Count, pasted.Resources.Count - target.Resources.Count);
        Assert.All(pasted.Paragraphs().SelectMany(p => pasted.ParagraphAt(p).Inlines), i => Assert.Null(i.Origin));
        Assert.DoesNotContain("Texto borrado", pasted.PlainText, StringComparison.Ordinal);
        Assert.Contains("Introducción", pasted.PlainText, StringComparison.Ordinal);

        // Las listas llegan con números nuevos, sin mezclarse con las del documento.
        var items = lists.Copy(At(1, 0), At(4, 5));
        var (listed, _) = pasted.Paste(new TextPosition(BlockPath.Top(pasted.Blocks.Length - 1), 0), items);
        var added = listed.Styles.Lists.Keys.Except(pasted.Styles.Lists.Keys).ToList();
        Assert.NotEmpty(added);
        Assert.Contains(listed.Blocks.OfType<Paragraph>(), p => p.List is { } item && added.Contains(item.List));

        var saved = Save(listed);
        Assert.Equal(0, SchemaErrors(saved));
        var reopened = Load(saved);
        Assert.Contains("Motor de corriente continua", reopened.PlainText, StringComparison.Ordinal);
        Assert.Contains(reopened.Paragraphs().Select(reopened.ParagraphAt), p => reopened.Styles.ListOf(p) is not null);
    }

    [Fact]
    public void A_style_the_target_lacks_becomes_direct_formatting()
    {
        var style = ParagraphStyle.Default with { Id = "Fancy", FontFamily = "Georgia", FontSize = 18, Bold = true, Alignment = ParagraphAlignment.Center, SpaceAfter = 12 };
        var source = new Document([new Paragraph("Fancy", [new TextRun("Hola")])])
        {
            Styles = StyleSheet.Empty with { Paragraphs = StyleSheet.Empty.Paragraphs.Add("Fancy", style) },
        };
        var target = new Document([new Paragraph(null, [new TextRun(string.Empty)]), new Paragraph(null, [new TextRun("fin")])]);

        var clipping = source.Copy(At(0, 0), At(0, 4)) with { Blocks = [.. source.Blocks, new Paragraph(null, [])] };
        var (pasted, _) = target.Paste(At(0, 0), clipping);

        var paragraph = (Paragraph)pasted.Blocks[0];
        Assert.Null(paragraph.StyleId);
        Assert.Equal(ParagraphAlignment.Center, paragraph.Alignment);
        Assert.Equal(12, paragraph.Format.SpaceAfter);
        Assert.Equal(new RunFormat(Bold: true, Font: "Georgia", Size: 18), Assert.IsType<TextRun>(Assert.Single(paragraph.Inlines)).Format);
    }

    [Fact]
    public void Copy_and_paste_in_the_same_file_saves_valid_and_lossless()
    {
        var editor = new DocumentEditor(Load(CorpusGenerator.Features()));
        editor.SelectAll();
        var clipping = editor.SelectedClipping()!;
        editor.MoveToDocumentEdge(end: true, extend: false);

        editor.Paste(clipping);

        var saved = Save(editor.Document);
        Assert.True(SchemaErrorList(saved).Count == 0, string.Join("\n", SchemaErrorList(saved)));
        var reopened = Load(saved);
        Assert.Equal(4, reopened.Blocks.OfType<Table>().Count());
        Assert.Equal(2, CountOf(reopened.PlainText, "Frase comentada."));

        editor.Undo();
        Assert.Equal(1, CountOf(editor.Document.PlainText, "Frase comentada."));
    }

    [Fact]
    public void Copying_from_a_header_into_the_body_drops_the_header_origins()
    {
        var editor = new DocumentEditor(Load(CorpusGenerator.Features()));
        var header = editor.Pages[0].AreaOf(footer: false);
        Assert.True(editor.DoubleClick(0, header.Center));
        editor.SelectAll();
        var clipping = editor.SelectedClipping()!;
        editor.CloseHeaderFooter();

        editor.MoveToDocumentEdge(end: true, extend: false);
        editor.Paste(clipping);

        var last = (Paragraph)editor.Document.Blocks[^1];
        Assert.Equal("Encabezado TeXSync", last.PlainText);
        Assert.All(last.Inlines, i => Assert.Null(i.Origin));
        var saved = Save(editor.Document);
        Assert.Equal(0, SchemaErrors(saved));
        Assert.Contains("Encabezado TeXSync", Load(saved).PlainText, StringComparison.Ordinal);
    }

    [Fact]
    public void Shapes_and_text_boxes_are_pasted_as_new_drawings_in_the_same_file_and_in_another()
    {
        var source = Load(CorpusGenerator.Shapes());
        var all = source.Copy(At(0, 0), new TextPosition(BlockPath.Top(source.Blocks.Length - 1), int.MaxValue));
        Assert.Equal(5, Drawings(all.Blocks).Count);

        // En el mismo archivo: las copias son dibujos nuevos, con su texto reescrito y sus propios identificadores.
        var (same, _) = source.Paste(new TextPosition(BlockPath.Top(source.Blocks.Length - 1), source.Blocks[^1].PlainText.Length), all);
        var copies = Drawings(same.Blocks).Skip(5).ToList();
        Assert.Equal(5, copies.Count);
        Assert.All(copies, c => Assert.Null(c.Origin));
        Assert.All(copies.SelectMany(c => c.Shape!.Leaves()).SelectMany(l => l.Blocks), b => Assert.Null(b.Origin));
        var saved = Save(same);
        Assert.True(SchemaErrorList(saved).Count == 0, string.Join("\n", SchemaErrorList(saved)));
        var reopened = Load(saved);
        Assert.Equal(10, Drawings(reopened.Blocks).Count);
        Assert.Equal(2, CountOf(string.Concat(Drawings(reopened.Blocks).SelectMany(d => d.Shape!.Leaves()).Select(l => string.Concat(l.Blocks.Select(b => b.PlainText)))), "Cuadro flotante"));
        Assert.Equal(DocumentXml(saved).Split("<wp:docPr ").Length - 1, System.Text.RegularExpressions.Regex.Matches(DocumentXml(saved), "<wp:docPr id=\"(\\d+)\"").Select(m => m.Groups[1].Value).Distinct().Count());

        // En otro documento: llegan igual, con su grupo y su texto.
        var target = DocxFile.New(PageSetup.ForRegion("ES"), "es-ES");
        var (other, _) = target.Paste(target.Start()!.Value, all);
        saved = Save(other);
        Assert.True(SchemaErrorList(saved).Count == 0, string.Join("\n", SchemaErrorList(saved)));
        var shapes = Drawings(Load(saved).Blocks).Select(d => d.Shape!).ToList();
        Assert.Equal(5, shapes.Count);
        Assert.Contains(shapes, s => s.Children.Length == 2);
        Assert.Contains(shapes, s => s.Geometry == ShapeGeometry.Ellipse && s.Blocks.Single().PlainText == "Elipse" && s.Floating is not null);
    }

    [Fact]
    public void A_group_with_a_picture_pasted_into_another_document_points_to_its_own_copy_of_the_image()
    {
        // Un grupo de conector e imagen, guardado y vuelto a abrir: la imagen del grupo apunta a su relación.
        var features = Load(CorpusGenerator.Features());
        var png = features.Resources.Find(features.Resources.Ids.First())!;
        var document = Load(CorpusGenerator.Shapes());
        var (resources, id) = document.Resources.Add(new Resource("image/png", png.Bytes.ToArray()), "png");
        var first = (Paragraph)document.Blocks[0];
        document = (document with { Resources = resources }).ReplaceAt(BlockPath.Top(0), first with { Inlines = first.Inlines.Add(new Image(id, Length.FromInches(0.5), Length.FromInches(0.5))) });
        var editor = new DocumentEditor(document);
        var image = editor.Pages[0].Items.OfType<ImagePrimitive>().Single();
        var connector = editor.Pages[0].Items.OfType<ShapePrimitive>().ToList()[3];
        editor.Press(0, connector.Box.Center, extend: false);
        editor.Press(0, image.Box.Center, extend: true);
        editor.Group();
        var grouped = Load(Save(editor.Document));

        var all = grouped.Copy(At(0, 0), new TextPosition(BlockPath.Top(grouped.Blocks.Length - 1), int.MaxValue));
        var target = DocxFile.New(PageSetup.ForRegion("ES"), "es-ES");
        var (pasted, _) = target.Paste(target.Start()!.Value, all);
        var saved = Save(pasted);

        Assert.True(SchemaErrorList(saved).Count == 0, string.Join("\n", SchemaErrorList(saved)));
        var reopened = Load(saved);
        var picture = Drawings(reopened.Blocks).SelectMany(d => d.Shape!.Leaves()).Single(l => l.Picture is not null);
        Assert.Equal(png.Bytes.ToArray(), reopened.Resources.Find(picture.Picture!)!.Bytes.ToArray());
    }

    [Fact]
    public void A_block_of_cells_overwrites_the_cells_of_another_table_and_adds_the_rows_it_needs()
    {
        var document = new Document([new Paragraph(null, [new TextRun("Antes")]), Grid(3, 3, "a"), Grid(2, 2, "b"), new Paragraph(null, [new TextRun("fin")])]);
        var source = BlockPath.Top(1);
        var cells = document.CopyCells(new CellRange(source, 1, 2, 1, 2));
        Assert.Equal("a11\ta12\na21\ta22", cells.PlainText);
        var copied = Assert.IsType<Table>(Assert.Single(cells.Blocks));
        Assert.Equal(2, copied.Grid.Length);

        // Sobre la segunda tabla, desde su celda (1, 1): sobrescribe una celda, añade una fila y lo que sobra a la derecha no entra.
        var (pasted, caret) = document.Paste(new TextPosition(new BlockPath([2, 1, 1, 0]), 1), cells);
        var target = (Table)pasted.Blocks[2];
        Assert.Equal("b00\tb01\nb10\ta11\n\ta21", target.PlainText);
        Assert.Equal(new TextPosition(new BlockPath([2, 2, 1, 0]), 3), caret);
        Assert.Equal(4, pasted.Blocks.Length);

        // Fuera de una tabla, el bloque entra como tabla nueva.
        var (outside, _) = document.Paste(new TextPosition(BlockPath.Top(3), 3), cells);
        Assert.Equal("a11\ta12\na21\ta22", Assert.IsType<Table>(outside.Blocks[4]).PlainText);
        Assert.Equal(0, SchemaErrors(Save(DocxFile.New(PageSetup.ForRegion("ES"), "es-ES") with { Blocks = outside.Blocks })));
    }

    [Fact]
    public void A_block_of_cells_can_also_be_nested_or_inserted_as_new_rows()
    {
        var document = new Document([Grid(2, 2, "a"), Grid(2, 2, "b"), new Paragraph(null, [new TextRun("fin")])]);
        var cells = document.CopyCells(new CellRange(BlockPath.Top(0), 0, 0, 0, 1));
        var at = new TextPosition(new BlockPath([1, 1, 1, 0]), 3);

        // Anidar: la tabla entra entera en la celda, tras su texto.
        var (nested, _) = document.Paste(at, cells, TablePaste.Nest);
        var host = ((Table)nested.Blocks[1]).Rows[1].Cells[1];
        Assert.Equal("b11", host.Blocks[0].PlainText);
        Assert.Equal("a00\ta01", Assert.IsType<Table>(host.Blocks[1]).PlainText);
        Assert.Equal(0, SchemaErrors(Save(DocxFile.New(PageSetup.ForRegion("ES"), "es-ES") with { Blocks = nested.Blocks })));

        // Como filas nuevas: encima de la del cursor, desde la primera columna.
        var (inserted, caret) = document.Paste(at, cells, TablePaste.InsertRows);
        Assert.Equal("b00\tb01\na00\ta01\nb10\tb11", ((Table)inserted.Blocks[1]).PlainText);
        Assert.Equal(new TextPosition(new BlockPath([1, 1, 1, 0]), 3), caret);
    }

    [Fact]
    public void The_editor_copies_clears_and_pastes_a_block_of_selected_cells()
    {
        var target = DocxFile.New(PageSetup.ForRegion("ES"), "es-ES");
        var editor = new DocumentEditor(target with { Blocks = [new Paragraph(null, [new TextRun("Antes")]), Grid(3, 3, "a"), new Paragraph(null, [new TextRun("fin")])] });
        editor.MoveToDocumentEdge(end: false, extend: false);
        editor.MoveToLineEdge(end: true, extend: false);
        editor.MoveHorizontal(1, extend: false); // Celda (0, 0).
        Move(editor, 16, extend: true); // Hasta la celda (1, 1).
        Assert.Equal((0, 1, 0, 1), (editor.SelectedCellBlock!.Value.FirstRow, editor.SelectedCellBlock.Value.LastRow, editor.SelectedCellBlock.Value.FirstColumn, editor.SelectedCellBlock.Value.LastColumn));

        Assert.Equal("a00\ta01\na10\ta11", editor.SelectedText());
        var clipping = editor.SelectedClipping()!;
        Assert.IsType<Table>(Assert.Single(clipping.Blocks));

        // Suprimir vacía las celdas y deja la tabla.
        editor.DeleteForward();
        var table = (Table)editor.Document.Blocks[1];
        Assert.Equal("\t\ta02\n\t\ta12\na20\ta21\ta22", table.PlainText);
        Assert.Null(editor.SelectedCellBlock);

        // Pegado en la celda (1, 1): sobrescribe desde allí.
        Move(editor, 7, extend: false);
        editor.Paste(clipping);
        Assert.Equal("\t\ta02\n\ta00\ta01\na20\ta10\ta11", ((Table)editor.Document.Blocks[1]).PlainText);
        Assert.Equal(0, SchemaErrors(Save(editor.Document)));

        editor.Undo();
        Assert.Equal("\t\ta02\n\t\ta12\na20\ta21\ta22", ((Table)editor.Document.Blocks[1]).PlainText);
    }

    private static void Move(DocumentEditor editor, int steps, bool extend)
    {
        for (var i = 0; i < steps; i++)
        {
            editor.MoveHorizontal(1, extend);
        }
    }

    private static Table Grid(int rows, int columns, string prefix) => new(
        null,
        [.. Enumerable.Repeat(Length.FromInches(1), columns)],
        default,
        [.. Enumerable.Range(0, rows).Select(r => new TableRow([.. Enumerable.Range(0, columns).Select(c => new TableCell([new Paragraph(null, [new TextRun($"{prefix}{r}{c}")])]))]))]);

    private static List<PreservedInline> Drawings(IEnumerable<Block> blocks) =>
        [.. blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<PreservedInline>().Where(i => i.Shape is not null)];

    private static int CountOf(string text, string part) => (text.Length - text.Replace(part, string.Empty, StringComparison.Ordinal).Length) / part.Length;

    [Fact]
    public void A_picture_can_be_cut_and_pasted_into_the_header()
    {
        var editor = new DocumentEditor(Load(CorpusGenerator.Features()));
        var (page, picture) = editor.Pages.Index().SelectMany(p => p.Item.Items.OfType<ImagePrimitive>().Select(i => (p.Index, i))).First();
        editor.Press(page, picture.Box.Center, extend: false);
        editor.Release();
        Assert.True(editor.CanCopy);
        var pictures = PicturesOf(editor.Whole.Blocks);

        var clipping = editor.SelectedClipping()!;
        editor.DeleteForward();
        Assert.Equal(pictures - 1, PicturesOf(editor.Whole.Blocks));

        editor.EditHeaderFooter(0, footer: false);
        editor.Paste(clipping);

        var saved = Save(editor.Whole);
        Assert.Empty(SchemaErrorList(saved));
        var header = Assert.Single(Load(saved).Headers.Header!.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Image>());
        Assert.Equal(picture.Box.Width, header.Width.Inches * 96, 0.5);

        static int PicturesOf(IEnumerable<Block> blocks) => blocks.OfType<Paragraph>().Sum(p => p.Inlines.OfType<Image>().Count());
    }
}
