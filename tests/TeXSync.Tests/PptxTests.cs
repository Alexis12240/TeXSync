using System.Collections.Immutable;
using System.IO.Compression;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using TeXSync.Formats.Pptx;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>PowerPoint: lo que no se edita queda byte a byte, y lo editado se vuelve a leer igual y es válido.</summary>
public sealed class PptxTests
{
    private static Document New() => PptxFile.New("es-MX");

    private static byte[] Save(Document document)
    {
        using var output = new MemoryStream();
        PptxFile.Save(document, output);
        return output.ToArray();
    }

    private static Document Reload(Document document, bool valid = true)
    {
        var bytes = Save(document);
        if (valid)
        {
            Assert.Empty(Errors(bytes));
        }

        return PptxFile.Load(new MemoryStream(bytes));
    }

    /// <summary>Errores de esquema de toda la presentación, según el validador del SDK oficial de OpenXML.</summary>
    internal static List<string> Errors(byte[] package)
    {
        using var opened = PresentationDocument.Open(new MemoryStream(package), isEditable: false);
        return [.. new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Office2019).Validate(opened).Select(e => $"{e.Part?.Uri} {e.Path?.XPath}: {e.Description}")];
    }

    private static string Part(byte[] package, string name)
    {
        using var zip = new ZipArchive(new MemoryStream(package));
        using var reader = new StreamReader(zip.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    private static List<string> Parts(byte[] package)
    {
        using var zip = new ZipArchive(new MemoryStream(package));
        return [.. zip.Entries.Select(e => e.FullName)];
    }

    /// <summary>Cambia el objeto <paramref name="number"/> de una diapositiva.</summary>
    private static Document Edit(Document document, int slide, int number, Func<Shape, Shape> change)
    {
        var anchor = (Paragraph)document.Blocks[slide];
        var (index, _) = document.ObjectsOf(slide).ElementAt(number);
        var inline = (PreservedInline)anchor.Inlines[index];
        return document.ReplaceBlock(slide, anchor.ReplaceInline(index, inline with { Shape = change(inline.Shape!) }));
    }

    private static Document Add(Document document, int slide, Shape shape)
    {
        var anchor = (Paragraph)document.Blocks[slide];
        return document.ReplaceBlock(slide, anchor with { Inlines = anchor.Inlines.Add(Slides.Place(shape)) });
    }

    private static Shape Type(Shape shape, params string[] lines) =>
        shape with { Blocks = [.. lines.Select(l => (Block)((Paragraph)shape.Blocks[0] with { Inlines = [new TextRun(l)] }))] };

    private static Shape At(Document document, int slide, int number) => document.ObjectsOf(slide).ElementAt(number).Shape;

    [Fact]
    public void Speaker_notes_are_saved_in_their_page_and_the_rest_stays_the_same()
    {
        var document = New();
        document = document.AddSlide(0, document.SlideLayouts[1]);
        var plain = PptxFile.Load(new MemoryStream(Save(document)));
        var noted = Reload(plain.WithNotes(0, "Saludar\n\nPreguntar <algo> & seguir").WithNotes(1, "Segunda"));
        Assert.Equal("Saludar\n\nPreguntar <algo> & seguir", noted.NotesOf(0));
        Assert.Equal("Segunda", noted.NotesOf(1));

        // Sin cambios, el archivo es el mismo; al cambiar una nota, solo cambia su página.
        var before = Save(noted);
        Assert.Equal(before, Save(PptxFile.Load(new MemoryStream(before))));
        var after = Save(PptxFile.Load(new MemoryStream(before)).WithNotes(1, "Otra"));
        Assert.Empty(Errors(after));
        Assert.Equal(Parts(before), Parts(after));
        Assert.Equal(["ppt/notesSlides/notesSlide2.xml"], Parts(before).Where(p => Part(before, p) != Part(after, p)));

        // La copia se lleva las suyas, una nueva empieza sin ellas y al quitar una diapositiva se va su página.
        var copied = Reload(noted.DuplicateSlide(0).AddSlide(1, noted.SlideLayouts[0]).RemoveSlide(3));
        Assert.Equal(["Saludar\n\nPreguntar <algo> & seguir", "Saludar\n\nPreguntar <algo> & seguir", ""], Enumerable.Range(0, 3).Select(copied.NotesOf));
        Assert.Equal("", Reload(copied.WithNotes(0, "")).NotesOf(0));
    }

    [Fact]
    public void Editing_notes_keeps_the_format_of_the_paragraphs_that_stay()
    {
        const string bold = "<a:p><a:pPr algn=\"ctr\"/><a:r><a:rPr lang=\"es-MX\" b=\"1\"/><a:t>Importante</a:t></a:r></a:p>";
        var package = Save(New().WithNotes(0, "Uno\nDos\nTres"));
        using var stream = new MemoryStream();
        stream.Write(package);
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            var xml = Part(package, "ppt/notesSlides/notesSlide1.xml").Replace("<a:p><a:r><a:t>Uno</a:t></a:r></a:p>", bold, StringComparison.Ordinal);
            zip.GetEntry("ppt/notesSlides/notesSlide1.xml")!.Delete();
            using var writer = new StreamWriter(zip.CreateEntry("ppt/notesSlides/notesSlide1.xml").Open());
            writer.Write(xml);
        }

        var saved = Save(PptxFile.Load(new MemoryStream(stream.ToArray())).WithNotes(0, "Importante\nDos y medio\nCuatro\nTres"));
        Assert.Empty(Errors(saved));
        Assert.Contains(bold, Part(saved, "ppt/notesSlides/notesSlide1.xml"), StringComparison.Ordinal);
        Assert.Equal("Importante\nDos y medio\nCuatro\nTres", PptxFile.Load(new MemoryStream(saved)).NotesOf(0));
    }

    [Fact]
    public void New_presentation_is_valid_and_is_a_presentation()
    {
        var document = New();

        Assert.Equal(DocumentKind.Presentation, document.Kind);
        Assert.True(document.ArePlaced());
        Assert.Equal(6, document.SlideLayouts.Length);
        Assert.Equal([SlideRole.Title, SlideRole.Subtitle], document.ObjectsOf(0).Select(o => o.Shape.Role));
        Assert.Empty(Errors(Save(document)));
    }

    [Fact]
    public void Untouched_presentation_is_saved_byte_for_byte()
    {
        var first = Save(New());

        Assert.Equal(first, Save(PptxFile.Load(new MemoryStream(first))));
    }

    [Fact]
    public void Placeholders_inherit_position_and_text_from_their_layout_and_master()
    {
        var document = New();
        var title = At(document, 0, 0);
        var style = document.Styles.Resolve((Paragraph)title.Blocks[0]);

        Assert.Equal(new Length(9_144_000), title.Width);
        Assert.Equal(ShapeTextAnchor.Bottom, title.TextAnchor);
        Assert.Equal(60, style.FontSize);
        Assert.Equal("Calibri Light", style.FontFamily);
        Assert.Equal(ParagraphAlignment.Center, style.Alignment);
        Assert.Equal(1, style.HeadingLevel);
    }

    [Fact]
    public void Editing_the_text_of_a_slide_changes_only_that_slide()
    {
        var document = New().AddSlide(0, New().SlideLayouts[1]);
        var before = Save(document);
        document = PptxFile.Load(new MemoryStream(before));

        var after = Save(Edit(document, 1, 0, s => Type(s, "Resultados & más")));

        Assert.Empty(Errors(after));
        Assert.Contains("<a:t>Resultados &amp; más</a:t>", Part(after, "ppt/slides/slide.xml"), StringComparison.Ordinal);
        foreach (var part in Parts(before).Where(p => p != "ppt/slides/slide.xml"))
        {
            Assert.Equal(Part(before, part), Part(after, part));
        }
    }

    [Fact]
    public void Run_and_paragraph_format_survive_the_round_trip()
    {
        var document = New();
        document = document.AddSlide(0, document.SlideLayouts[1]);
        var format = new RunFormat(Bold: true, Italic: true, Underline: true, Font: "Arial", Size: 40, Color: "FF0000", Highlight: "FFFF00", Script: ScriptPosition.Superscript);
        document = Edit(document, 1, 1, s => s with
        {
            Blocks =
            [
                (Paragraph)s.Blocks[0] with { Inlines = [new TextRun("uno "), new TextRun("dos", format)], Alignment = ParagraphAlignment.Right, Format = new ParagraphFormat(SpaceAfter: 12, LineSpacing: 1.5) },
            ],
        });

        var read = (Paragraph)At(Reload(document), 1, 1).Blocks[0];

        Assert.Equal("uno dos", read.PlainText);
        Assert.Equal(format, ((TextRun)read.Inlines[1]).Format);
        Assert.Equal(ParagraphAlignment.Right, read.Alignment);
        Assert.Equal(12, read.Format.SpaceAfter);
        Assert.Equal(1.5, read.Format.LineSpacing);
        Assert.Equal(default, ((TextRun)read.Inlines[0]).Format);
    }

    [Fact]
    public void List_level_is_the_level_of_PowerPoint_and_not_direct_format()
    {
        var document = New();
        document = document.AddSlide(0, document.SlideLayouts[1]);
        document = Edit(document, 1, 1, s =>
        {
            var paragraph = (Paragraph)s.Blocks[0] with { Inlines = [new TextRun("dentro")] };
            var list = document.Styles.ListOf(paragraph)!.Value;
            return s with { Blocks = [paragraph with { List = list with { Level = 1 } }] };
        });

        var saved = Save(document);

        Assert.Equal("<a:p><a:pPr lvl=\"1\" /><a:r><a:t>dentro</a:t></a:r></a:p>", System.Text.RegularExpressions.Regex.Match(Part(saved, "ppt/slides/slide.xml"), "<a:p><a:pPr.*?</a:p>").Value);
        var read = PptxFile.Load(new MemoryStream(saved));
        Assert.Equal(24, read.Styles.Resolve((Paragraph)At(read, 1, 1).Blocks[0]).FontSize);
    }

    [Fact]
    public void Numbered_list_and_removed_bullet_survive()
    {
        var document = New();
        document = document.AddSlide(0, document.SlideLayouts[1]);
        document = document with { Styles = document.Styles with { Lists = document.Styles.Lists.Add(99, ListDefinition.Default(numbered: true, 99)) } };
        document = Edit(document, 1, 1, s => s with
        {
            Blocks = [(Paragraph)s.Blocks[0] with { Inlines = [new TextRun("a")], List = new ListItem(99, 0) }, (Paragraph)s.Blocks[0] with { Inlines = [new TextRun("b")], List = ListItem.None }],
        });

        var read = Reload(document);
        var blocks = At(read, 1, 1).Blocks;

        Assert.Equal(NumberFormat.Arabic, read.Styles.Lists[read.Styles.ListOf((Paragraph)blocks[0])!.Value.List].Level(0)!.Format);
        Assert.Null(read.Styles.ListOf((Paragraph)blocks[1]));
    }

    [Fact]
    public void Moving_and_resizing_writes_only_the_box()
    {
        var document = Reload(Edit(New(), 0, 0, s => Type(s, "Título")));
        var box = new Length(1_000_000);

        var read = Reload(Edit(document, 0, 0, s => s with { Width = box, Floating = Slides.At(box, box, 1) }));

        Assert.Equal((box, box, box), (At(read, 0, 0).Width, At(read, 0, 0).Floating!.OffsetX, At(read, 0, 0).Floating!.OffsetY));
        Assert.Equal("Título", At(read, 0, 0).Blocks[0].PlainText);
        Assert.Equal(SlideRole.Title, At(read, 0, 0).Role);
    }

    [Fact]
    public void New_shapes_tables_charts_groups_and_equations_are_valid()
    {
        var document = New();
        document = document.AddSlide(0, document.SlideLayouts[5]);
        Shape Placed(Shape shape, double x) => shape with { Floating = Slides.At(Length.FromInches(x), Length.FromInches(1), (long)(x * 10)) };
        var rectangle = new Shape(Length.FromInches(2), Length.FromInches(1), [new Paragraph(null, [new TextRun("caja")])]) { Fill = "4472C4", Line = "000000", Rotation = 30, TextAnchor = ShapeTextAnchor.Center };
        var table = new Table(null, [Length.FromInches(1), Length.FromInches(2)], default,
        [
            new TableRow([new TableCell([new Paragraph(null, [new TextRun("total")])], 2)]),
            new TableRow([new TableCell([new Paragraph(null, [new TextRun("1")])]), new TableCell([new Paragraph(null, [new TextRun("2")])])]),
        ]);
        document = Add(document, 1, Placed(rectangle, 0));
        document = Add(document, 1, Placed(new Shape(Length.FromInches(3), Length.FromInches(1), [table]) { Line = null }, 1));
        document = Add(document, 1, Placed(Editing.NewChart(ChartKind.Column), 2));
        document = Add(document, 1, Placed(new Shape(Length.FromInches(4), Length.FromInches(2), []) { Children = [rectangle, rectangle with { X = Length.FromInches(2) }], Line = null }, 3));
        document = Add(document, 1, Placed(Editing.NewShape(ShapeGeometry.Line), 4));
        document = Add(document, 1, Placed(Editing.NewTextBox() with { Blocks = [new Paragraph(null, [new Equation("\\frac{a}{b}")])] }, 5));

        var read = Reload(document);

        Assert.Equal(6, read.ObjectsOf(1).Count());
        Assert.Equal(("caja", 30.0, "4472C4"), (At(read, 1, 0).Blocks[0].PlainText, At(read, 1, 0).Rotation, At(read, 1, 0).Fill));
        var cells = Assert.IsType<Table>(At(read, 1, 1).Blocks[0]).Rows;
        Assert.Equal((2, "total", "2"), (cells[0].Cells[0].GridSpan, cells[0].PlainText, cells[1].Cells[1].PlainText));
        Assert.Equal(Editing.NewChart(ChartKind.Column).Chart!.Fingerprint, At(read, 1, 2).Chart!.Fingerprint);
        Assert.Equal(["caja", "caja"], At(read, 1, 3).Children.Select(c => c.Blocks[0].PlainText));
        Assert.Equal(ShapeGeometry.Line, At(read, 1, 4).Geometry);
        Assert.Equal("\\frac{a}{b}", Assert.IsType<Equation>(((Paragraph)At(read, 1, 5).Blocks[0]).Inlines[0]).Latex);
    }

    [Fact]
    public void Repainting_a_shape_of_a_slide_is_saved()
    {
        var document = Reload(Add(New(), 0, Editing.NewShape(ShapeGeometry.Ellipse) with { Floating = Slides.At(default, default, 9) }));
        var read = At(Reload(Edit(document, 0, 2, s => ShapePaint.Dash(ShapePaint.Line(ShapePaint.Fill(s, "FFC000", fade: true), "C00000"), LineDash.Dot))), 0, 2);
        Assert.Equal(("FFC000", "C00000", LineDash.Dot), (read.Gradient!.Stops[^1].Color, read.Line, read.Dash));
    }

    [Fact]
    public void Table_rows_and_cells_are_edited_in_place()
    {
        var document = New();
        var table = new Table(null, [Length.FromInches(1), Length.FromInches(1)], default,
            [.. Enumerable.Range(0, 3).Select(r => new TableRow([.. Enumerable.Range(0, 2).Select(c => new TableCell([new Paragraph(null, [new TextRun($"{r}{c}")])]))]))]);
        document = Reload(Add(document, 0, new Shape(Length.FromInches(2), Length.FromInches(1), [table]) { Line = null, Floating = Slides.At(default, default, 9) }));

        document = Edit(document, 0, 2, s =>
        {
            var own = (Table)s.Blocks[0];
            var cell = own.Rows[1].Cells[0];
            own = own.ReplaceCell(1, 0, cell with { Shading = "FF0000", Blocks = [new Paragraph(null, [new TextRun("nuevo")])] });
            return s with { Blocks = [own with { Rows = own.Rows.RemoveAt(2).Add(own.Rows[0]) }] };
        });
        var read = (Table)At(Reload(document), 0, 2).Blocks[0];

        Assert.Equal(["00\t01", "nuevo\t11", "00\t01"], read.Rows.Select(r => r.PlainText));
        Assert.Equal("FF0000", read.Rows[1].Cells[0].Shading);
    }

    [Fact]
    public void Slides_are_added_duplicated_moved_and_removed()
    {
        var document = Edit(New(), 0, 0, s => Type(s, "A"));
        document = Edit(document.AddSlide(0, document.SlideLayouts[1]), 1, 0, s => Type(s, "B"));
        document = Reload(Add(document, 1, Editing.NewChart(ChartKind.Pie) with { Floating = Slides.At(default, default, 9) }));

        document = document.DuplicateSlide(1);
        document = Reload(Edit(document, 2, 0, s => Type(s, "C")).MoveSlide(2, 0));
        Assert.Equal(["C", "A", "B"], Enumerable.Range(0, 3).Select(i => At(document, i, 0).Blocks[0].PlainText));
        Assert.NotNull(At(document, 0, 2).Chart);

        var saved = Save(document.RemoveSlide(2));
        Assert.Empty(Errors(saved));
        var read = PptxFile.Load(new MemoryStream(saved));
        Assert.Equal(["C", "A"], Enumerable.Range(0, 2).Select(i => At(read, i, 0).Blocks[0].PlainText));
        Assert.Equal(2, Parts(saved).Count(p => p.StartsWith("ppt/slides/slide", StringComparison.Ordinal)));
    }

    [Fact]
    public void Object_moved_to_another_slide_keeps_its_relationships()
    {
        var document = New();
        document = document.AddSlide(0, document.SlideLayouts[5]);
        var (resources, id) = document.Resources.Add(new Resource("image/png", Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==")), "png");
        document = document with { Resources = resources };
        document = Reload(Add(document, 0, new Shape(Length.FromInches(1), Length.FromInches(1), []) { Picture = id, Rotation = 10, Line = null, Floating = Slides.At(default, default, 9) }));
        var moved = At(document, 0, 2);

        var first = (Paragraph)document.Blocks[0];
        document = Add(document.ReplaceBlock(0, first with { Inlines = first.Inlines.RemoveAt(2) }), 1, moved);
        var read = Reload(document);

        Assert.Equal(2, read.ObjectsOf(0).Count());
        Assert.NotNull(read.Resources.Find(At(read, 1, 0).Picture!));
    }

    [Fact]
    public void Slide_size_is_saved_and_the_kind_does_not_change()
    {
        var document = New();
        document = document with { Page = document.Page! with { Width = Length.FromInches(10) } };

        var read = Reload(document);

        Assert.Equal(Length.FromInches(10), read.Page!.Width);
        Assert.Equal(DocumentKind.Presentation, read.Kind);
    }

    [Fact]
    public void Real_presentations_are_saved_without_losses()
    {
        var folder = Path.Combine(FindRoot(), "corpus", "pptx");
        foreach (var file in Directory.Exists(folder) ? Directory.GetFiles(folder, "*.p?tx") : [])
        {
            var bytes = File.ReadAllBytes(file);
            var document = PptxFile.Load(new MemoryStream(bytes));
            Assert.Equal(bytes, Save(document));

            // Con un cambio en la última diapositiva, las demás partes no cambian.
            var errors = Errors(bytes).Count;
            var last = document.Blocks.Length - 1;
            var edited = Save(Add(document, last, Editing.NewTextBox() with { Floating = Slides.At(default, default, 9999) }));
            Assert.True(Errors(edited).Count <= errors, $"{Path.GetFileName(file)}: {string.Join('\n', Errors(edited).Except(Errors(bytes)))}");
            Assert.Equal(1, Parts(bytes).Count(p => Part(bytes, p) != Part(edited, p)));
            Assert.Equal(document.ObjectsOf(last).Count() + 1, PptxFile.Load(new MemoryStream(edited)).ObjectsOf(last).Count());

            // Quitar y duplicar cualquier diapositiva da un archivo válido.
            var shuffled = Save(document.DuplicateSlide(0).MoveSlide(1, last).RemoveSlide(1));
            Assert.True(Errors(shuffled).Count <= errors * 2, $"{Path.GetFileName(file)}: {string.Join('\n', Errors(shuffled).Except(Errors(bytes)))}");
        }
    }

    private static string FindRoot()
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "TeXSync.slnx")))
        {
            folder = Path.GetDirectoryName(folder)!;
        }

        return folder;
    }
}
