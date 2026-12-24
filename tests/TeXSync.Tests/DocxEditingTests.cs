using TeXSync.Fidelity;
using TeXSync.Model;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Ediciones de tablas, imágenes y página: cambian solo su fragmento y el resultado es válido.</summary>
public sealed class DocxEditingTests
{
    private static readonly byte[] Features = CorpusGenerator.Features();

    [Fact]
    public void Editing_a_cell_rewrites_only_its_text()
    {
        var document = Load(Features);
        var (index, table) = FirstTable(document);
        var cell = table.Rows[1].Cells[1];
        var paragraph = (Paragraph)cell.Blocks[0];
        var edited = document.ReplaceBlock(index, table.ReplaceCell(1, 1,
            cell.ReplaceBlock(0, paragraph.ReplaceInline(0, new TextRun("Celda editada")))));

        var bytes = Save(edited);

        Assert.Equal(("2,2", "editada"), Difference(DocumentXml(Features), DocumentXml(bytes)));
        var reloaded = (Table)Load(bytes).Blocks[index];
        Assert.Equal("Celda editada", reloaded.Rows[1].Cells[1].PlainText);
        Assert.Equal(table.Rows[0].Fingerprint, reloaded.Rows[0].Fingerprint);
        Assert.Equal(0, SchemaErrors(bytes));
    }

    [Fact]
    public void Editing_a_nested_cell_and_cell_borders_round_trips()
    {
        var document = Load(Features);
        var index = document.Blocks.Select((b, i) => (b, i)).Last(x => x.b is Table).i;
        var table = (Table)document.Blocks[index];
        var outer = table.Rows[1].Cells[2];
        var nested = (Table)outer.Blocks[0];
        var red = new Border(BorderStyle.Dashed, 1.5, "FF0000");
        var newNested = nested.ReplaceCell(0, 1, nested.Rows[0].Cells[1] with
        {
            Blocks = [new Paragraph(null, [new TextRun("b editada")])],
            Borders = new BorderSet(Top: red),
        });
        var edited = document.ReplaceBlock(index, table.ReplaceCell(1, 2, outer.ReplaceBlock(0, newNested)));

        var bytes = Save(edited);
        var reloaded = (Table)Load(bytes).Blocks[index];
        var cell = ((Table)reloaded.Rows[1].Cells[2].Blocks[0]).Rows[0].Cells[1];

        Assert.Equal("b editada", cell.PlainText);
        Assert.Equal(red, cell.Borders.Top);
        Assert.Equal(2, reloaded.Rows[0].Cells[0].GridSpan);
        Assert.Equal(VerticalMerge.Continue, reloaded.Rows[2].Cells[0].Merge);
        Assert.Equal(0, SchemaErrors(bytes));
    }

    [Fact]
    public void Text_color_round_trips_and_can_be_removed()
    {
        var document = Load(Features);
        var at = Find(document, "Celda");
        var paragraph = document.ParagraphAt(at.Paragraph);
        var run = (TextRun)paragraph.Inlines[0];
        var path = at.Paragraph;
        var blue = document.ReplaceAt(path, paragraph.ReplaceInline(0, run with { Format = run.Format with { Color = "1F4E79" } }));

        var bytes = Save(blue);
        var reloaded = Load(bytes);
        var colored = (TextRun)reloaded.ParagraphAt(path).Inlines[0];

        Assert.Equal("1F4E79", colored.Format.Color);
        Assert.Contains("<w:color w:val=\"1F4E79\"", DocumentXml(bytes), StringComparison.Ordinal);
        Assert.Equal(0, SchemaErrors(bytes));

        var plain = reloaded.ReplaceAt(path, reloaded.ParagraphAt(path).ReplaceInline(0, colored with { Format = colored.Format with { Color = null } }));
        Assert.Null(((TextRun)Load(Save(plain)).ParagraphAt(path).Inlines[0]).Format.Color);
    }

    [Fact]
    public void Resizing_an_inline_image_changes_only_its_drawing()
    {
        var document = Load(Features);
        var (index, paragraph, position, image) = FirstImage(document, floating: false);
        var resized = image with { Width = image.Width * 2, Height = image.Height * 0.5 };
        var edited = document.ReplaceBlock(index, paragraph.ReplaceInline(position, resized));

        var bytes = Save(edited);
        var (before, after) = (DocumentXml(Features), DocumentXml(bytes));

        var start = before.IndexOf("<w:drawing", StringComparison.Ordinal);
        Assert.Equal(before[..start], after[..start]);
        Assert.Equal(before[before.IndexOf("</w:drawing>", StringComparison.Ordinal)..], after[after.IndexOf("</w:drawing>", StringComparison.Ordinal)..]);
        var reloaded = FirstImage(Load(bytes), floating: false).Image;
        Assert.Equal(resized.Width, reloaded.Width);
        Assert.Equal(resized.Height, reloaded.Height);
        Assert.Equal(0, SchemaErrors(bytes));
    }

    [Fact]
    public void Moving_a_floating_image_keeps_its_wrap_and_alternative_text()
    {
        var document = Load(Features);
        var (index, paragraph, position, image) = FirstImage(document, floating: true);
        var placement = image.Floating! with
        {
            OffsetX = Length.FromInches(1),
            OffsetY = Length.FromPoints(36),
            AlignY = PositionAlignment.None,
        };
        var edited = document.ReplaceBlock(index, paragraph.ReplaceInline(position, image with { Floating = placement }));

        var bytes = Save(edited);
        var reloaded = FirstImage(Load(bytes), floating: true).Image.Floating!;

        Assert.Equal(Length.FromInches(1), reloaded.OffsetX);
        Assert.Equal(Length.FromPoints(36), reloaded.OffsetY);
        Assert.Equal(AnchorFrame.Column, reloaded.HorizontalFrame);
        Assert.Equal(AnchorFrame.Paragraph, reloaded.VerticalFrame);
        Assert.Equal(TextWrap.Square, reloaded.Wrap);
        Assert.Contains("descr=\"Texto alternativo\"", DocumentXml(bytes), StringComparison.Ordinal);
        Assert.Equal(0, SchemaErrors(bytes));
    }

    [Fact]
    public void Page_setup_reads_letter_size_and_one_inch_margins()
    {
        var page = Load(Features).Page!;

        Assert.Equal(Length.FromInches(8.5), page.Width);
        Assert.Equal(Length.FromInches(11), page.Height);
        Assert.Equal(PageOrientation.Portrait, page.Orientation);
        Assert.Equal(Length.FromInches(1), page.Margins.Left);
        Assert.Equal(Length.FromInches(0.5), page.Margins.Header);
    }

    [Fact]
    public void Changing_the_page_to_landscape_A4_edits_only_the_section_properties()
    {
        var document = Load(Features);
        var page = document.Page!;
        // A4 apaisado en twips exactos (16 838 × 11 906) y márgenes de 0,75 in.
        var margin = Length.FromInches(0.75);
        var a4 = page with
        {
            Width = Length.FromPoints(841.9),
            Height = Length.FromPoints(595.3),
            Orientation = PageOrientation.Landscape,
            Margins = page.Margins with { Top = margin, Right = margin, Bottom = margin, Left = margin },
        };

        var bytes = Save(document with { Page = a4 });
        var (before, after) = (DocumentXml(Features), DocumentXml(bytes));

        var sectPr = before.LastIndexOf("<w:sectPr", StringComparison.Ordinal);
        Assert.Equal(before[..sectPr], after[..sectPr]);
        Assert.Contains("<w:headerReference", after[sectPr..], StringComparison.Ordinal);
        var reloaded = Load(bytes).Page!;
        Assert.Equal(a4.Fingerprint, reloaded.Fingerprint);
        Assert.Equal(PageOrientation.Landscape, reloaded.Orientation);
        Assert.Equal(0, SchemaErrors(bytes));
    }

    [Fact]
    public void Styles_and_images_are_resolved_for_display()
    {
        var document = Load(Features);

        var heading = document.Styles.Resolve("Heading1");
        Assert.True(heading.Bold);
        Assert.Equal(16, heading.FontSize);
        Assert.Equal(28, document.Styles.Resolve("Title").FontSize);
        Assert.True(document.Styles.TableBorders.ContainsKey("TableGrid"));

        var image = FirstImage(document, floating: false).Image;
        var resource = document.Resources.Find(image.ResourceId)!;
        Assert.Equal("image/png", resource.ContentType);
        Assert.Equal(0x89, resource.Bytes.Span[0]);
    }

    [Fact]
    public void Tabs_and_breaks_are_editable_text()
    {
        var document = Load(Features);
        var index = document.Blocks.IndexOf(document.Blocks.First(b => b.PlainText.Contains("tabulador", StringComparison.Ordinal)));
        var paragraph = (Paragraph)document.Blocks[index];
        Assert.Contains(paragraph.Inlines, i => i is TextRun { Text: " y un tabulador:\tfin" });
        Assert.Contains("tabulador:\tfin", paragraph.PlainText, StringComparison.Ordinal);
        Assert.Contains(document.Blocks, b => b.PlainText == "Línea uno\nLínea dos");

        var edited = document.ReplaceBlock(index, new Paragraph(paragraph.StyleId,
            [new TextRun("a\tb\nc\fd\ve\u00ADf\u2011g")]));
        var bytes = Save(edited);
        var xml = DocumentXml(bytes);

        Assert.Contains("<w:tab/>", xml, StringComparison.Ordinal);
        Assert.Contains("<w:br w:type=\"page\"/>", xml, StringComparison.Ordinal);
        Assert.Contains("<w:br w:type=\"column\"/>", xml, StringComparison.Ordinal);
        Assert.Contains("<w:softHyphen/>", xml, StringComparison.Ordinal);
        Assert.Contains("<w:noBreakHyphen/>", xml, StringComparison.Ordinal);
        Assert.Equal("a\tb\nc\fd\ve\u00ADf\u2011g", Load(bytes).Blocks[index].PlainText);
        Assert.Equal(0, SchemaErrors(bytes));
    }

    [Fact]
    public void Editing_a_hyperlink_keeps_its_target_and_changes_only_its_text()
    {
        var document = Load(Features);
        var at = Find(document, "un enlace");

        var bytes = Save(document.InsertText(at with { Offset = at.Offset + 3 }, "nuevo ").Document);
        var (before, after) = Difference(DocumentXml(Features), DocumentXml(bytes));

        Assert.Equal(string.Empty, before);
        Assert.Equal("nuevo ", after);
        var reloaded = Load(bytes);
        var link = reloaded.Paragraphs().Select(reloaded.ParagraphAt).SelectMany(p => p.Inlines)
            .OfType<TextRun>().Single(r => r.Wrapper?.Kind == Wrapper.Link);
        Assert.Equal("un nuevo enlace", link.Text);
        Assert.Equal(0, SchemaErrors(bytes));
    }

    [Fact]
    public void Splitting_a_paragraph_inside_a_hyperlink_and_a_deletion_stays_valid()
    {
        var document = Load(Features);
        var link = Find(document, "un enlace");
        var deleted = Find(document, "Texto borrado.");

        var edited = document
            .InsertText(deleted with { Offset = deleted.Offset + 6 }, "\n").Document
            .InsertText(link with { Offset = link.Offset + 3 }, "\n").Document;
        var bytes = Save(edited);
        var xml = DocumentXml(bytes);

        Assert.Equal(2, Count(xml, "<w:hyperlink "));
        Assert.Equal(2, Count(xml, "<w:del "));
        Assert.Contains("<w:delText>borrado.</w:delText>", xml, StringComparison.Ordinal);
        Assert.Contains(Load(bytes).Blocks, b => b.PlainText == "enlace, una nota y un tabulador:\tfin");
        Assert.Equal(0, SchemaErrors(bytes));
    }

    [Fact]
    public void Text_in_content_controls_around_paragraphs_rows_and_cells_is_editable()
    {
        var original = CorpusGenerator.Controls();
        var document = Load(original);
        Assert.DoesNotContain(document.Blocks, b => b is PreservedBlock);
        var table = Assert.Single(document.Blocks.OfType<Table>());
        Assert.Equal(Wrapper.Control, table.Rows[0].Cells[1].Wrapper?.Kind);
        Assert.Equal(Wrapper.Control, table.Rows[1].Wrapper?.Kind);
        Assert.Equal(2, document.Blocks.Count(b => b.Wrapper?.Kind == Wrapper.Control));
        Assert.Equal(original, Save(document));

        var edited = document;
        foreach (var (text, insert) in new[] { ("b2", "X"), ("b1", "Y"), ("Párrafo en", "Z") })
        {
            edited = edited.InsertText(Find(edited, text), insert).Document;
        }

        var bytes = Save(edited);
        var reloaded = Load(bytes);
        Assert.Equal(edited.PlainText, reloaded.PlainText);
        Assert.Contains("ZPárrafo en un control.", reloaded.PlainText, StringComparison.Ordinal);
        Assert.Equal(3, Count(DocumentXml(bytes), "<w:sdt>"));
        Assert.Equal(0, SchemaErrors(bytes));

        // Partir el párrafo del control deja los dos dentro del mismo control.
        var split = Save(edited.InsertText(Find(edited, "en un control"), "\n").Document);
        Assert.Equal(3, Count(DocumentXml(split), "<w:sdt>"));
        Assert.Equal(3, Load(split).Blocks.Count(b => b.Wrapper?.Kind == Wrapper.Control));
        Assert.Equal(0, SchemaErrors(split));
    }

    [Fact]
    public void Inserted_images_get_their_own_part_relationship_and_drawing()
    {
        var document = Load(Features);
        var png = document.Resources.Find(document.Resources.Ids.First())!;
        var (resources, id) = document.Resources.Add(new Model.Resource("image/png", png.Bytes.ToArray()), "png");
        document = document with { Resources = resources };
        var inline = new Image(id, Length.FromInches(1), Length.FromInches(0.5));
        var floating = new Image(id, Length.FromInches(2), Length.FromInches(1),
            new FloatingPlacement(AnchorFrame.Margin, null, PositionAlignment.End, AnchorFrame.Paragraph, Length.FromInches(0.25), PositionAlignment.None, TextWrap.Square));

        document = document.InsertInline(Find(document, "Texto normal"), inline).Document;
        document = document.InsertInline(Find(document, "negritas") with { Offset = Find(document, "negritas").Offset + 3 }, floating).Document;
        var bytes = Save(document);
        var reloaded = Load(bytes);

        var images = reloaded.Paragraphs().Select(reloaded.ParagraphAt).SelectMany(p => p.Inlines).OfType<Image>().ToList();
        var inserted = images.Where(i => i.ResourceId.Contains("texsync", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, inserted.Count);
        Assert.Equal(inline.Width, inserted[0].Width);
        Assert.Equal(floating.Floating, inserted[1].Floating! with { Order = 0 }); // El orden lo da el guardado.
        Assert.Equal(png.Bytes.ToArray(), reloaded.Resources.Find(inserted[0].ResourceId)!.Bytes.ToArray());
        Assert.Equal(document.PlainText, reloaded.PlainText);
        Assert.Contains("negritas", reloaded.PlainText, StringComparison.Ordinal);
        Assert.Equal(0, SchemaErrors(bytes));
        using var package = DocumentFormat.OpenXml.Packaging.WordprocessingDocument.Open(new MemoryStream(bytes), false);
        Assert.Empty(new DocumentFormat.OpenXml.Validation.OpenXmlValidator().Validate(package, TestContext.Current.CancellationToken));

        // Al volver a guardar sin cambios, el archivo queda igual.
        Assert.Equal(bytes, Save(reloaded));
    }

    private static TextPosition Find(Document document, string text)
    {
        foreach (var path in document.Paragraphs())
        {
            var offset = document.ParagraphAt(path).PlainText.IndexOf(text, StringComparison.Ordinal);
            if (offset >= 0)
            {
                return new TextPosition(path, offset);
            }
        }

        throw new InvalidOperationException($"No se encontró «{text}».");
    }

    private static int Count(string text, string value)
    {
        var count = 0;
        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + 1, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private static (int Index, Table Table) FirstTable(Document document)
    {
        var index = document.Blocks.IndexOf(document.Blocks.First(b => b is Table));
        return (index, (Table)document.Blocks[index]);
    }

    private static (int Index, Paragraph Paragraph, int Position, Image Image) FirstImage(Document document, bool floating)
    {
        for (var i = 0; i < document.Blocks.Length; i++)
        {
            if (document.Blocks[i] is Paragraph paragraph)
            {
                for (var j = 0; j < paragraph.Inlines.Length; j++)
                {
                    if (paragraph.Inlines[j] is Image image && image.Floating is not null == floating)
                    {
                        return (i, paragraph, j, image);
                    }
                }
            }
        }

        throw new InvalidOperationException("El documento no tiene la imagen buscada.");
    }
}
