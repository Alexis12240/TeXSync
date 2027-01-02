using System.Globalization;
using System.Text;
using Avalonia;
using TeXSync.App;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Html;
using TeXSync.Formats.Latex;
using TeXSync.Formats.Pptx;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Recortar una imagen, ponerle marco e insertar páginas de un PDF, y que se conserve en Word, PowerPoint y LaTeX.</summary>
public sealed class PictureEditingTests
{
    public PictureEditingTests() => Headless.Start();

    private static readonly PictureFrame Gray = PictureFrame.All[0];
    private static readonly PictureFrame Sheet = PictureFrame.All.Single(f => f.HasShadow);

    /// <summary>Una imagen de 200×100 píxeles.</summary>
    private static readonly byte[] Photo = Png.Encode(200, 100, [.. Enumerable.Range(0, 200 * 100).SelectMany(i => new byte[] { (byte)(i % 200), (byte)(i / 200), 90, 255 })]);

    /// <summary>Un PDF con una página de 300×400 por cada texto.</summary>
    private static byte[] Pdf(params string[] pages)
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Count {pages.Length} /Kids [{string.Join(' ', pages.Select((_, i) => $"{4 + (i * 2)} 0 R"))}] >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        };
        foreach (var text in pages)
        {
            var content = $"BT /F1 24 Tf 40 340 Td ({text}) Tj ET";
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] /Resources << /Font << /F1 3 0 R >> >> /Contents {objects.Count + 2} 0 R >>");
            objects.Add($"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
        }

        return Encoding.Latin1.GetBytes("%PDF-1.4\n" + string.Concat(objects.Select((o, i) => $"{i + 1} 0 obj\n{o}\nendobj\n")) + $"trailer\n<< /Root 1 0 R /Size {objects.Count + 1} >>\n%%EOF\n");
    }

    private static DocumentEditor WithPhoto()
    {
        var editor = new DocumentEditor(DocxFile.New(PageSetup.Default, "es-ES"));
        Assert.True(editor.InsertImage(Photo, "image/png", "png"));
        editor.Press(0, Drawn(editor).Box.Center, extend: false);
        editor.Release();
        return editor;
    }

    private static ImagePrimitive Drawn(DocumentEditor editor) => editor.Pages.SelectMany(p => p.Items).OfType<ImagePrimitive>().First();

    private static Image Picture(Document document) => document.Paragraphs().SelectMany(p => document.ParagraphAt(p).Inlines).OfType<Image>().First();

    /// <summary>Agarra el recorte en un punto y lo arrastra.</summary>
    private static void Pull(DocumentEditor editor, Point from, double x, double y)
    {
        editor.Press(0, from, extend: false);
        editor.Drag(0, from + new Vector(x / 2, y / 2));
        editor.Drag(0, from + new Vector(x, y));
        editor.Release();
    }

    private static void Same(ImageCrop expected, ImageCrop? crop)
    {
        Assert.NotNull(crop);
        Assert.Equal(expected.Left, crop.Value.Left, 3);
        Assert.Equal(expected.Top, crop.Value.Top, 3);
        Assert.Equal(expected.Right, crop.Value.Right, 3);
        Assert.Equal(expected.Bottom, crop.Value.Bottom, 3);
    }

    [Fact]
    public void Dragging_an_edge_or_a_corner_crops_and_each_drag_is_undone_apart() => Headless.Run(() =>
    {
        var editor = WithPhoto();
        editor.StartCrop();
        var box = Drawn(editor).Box;
        Pull(editor, new Point(box.Right, box.Center.Y), -50, 30);
        Same(new ImageCrop(0, 0, 0.25, 0), Picture(editor.Document).Crop);
        Assert.Equal((150, 100), (Drawn(editor).Box.Width, Drawn(editor).Box.Height));

        box = Drawn(editor).Box;
        Pull(editor, box.TopLeft, 20, 10);
        Same(new ImageCrop(0.1, 0.1, 0.25, 0), Picture(editor.Document).Crop);
        Assert.True(editor.IsCropping);

        // Hacia fuera se recupera lo recortado, sin pasar de la imagen.
        Pull(editor, new Point(Drawn(editor).Box.Right, Drawn(editor).Box.Center.Y), 400, 0);
        Same(new ImageCrop(0.1, 0.1, 0, 0), Picture(editor.Document).Crop);

        editor.Undo();
        Same(new ImageCrop(0.1, 0.1, 0.25, 0), Picture(editor.Document).Crop);
        editor.Undo();
        editor.Undo();
        Assert.Null(Picture(editor.Document).Crop);

        // Un clic fuera acaba, y arrastrar vuelve a ser cambiar el tamaño.
        editor.Press(0, new Point(box.X, box.Bottom + 200), extend: false);
        editor.Release();
        Assert.False(editor.IsCropping);
    });

    [Fact]
    public void The_picture_moves_under_its_crop_and_can_be_shown_whole_again() => Headless.Run(() =>
    {
        var editor = WithPhoto();
        editor.WrapDrawing(TextWrap.Square);
        var at = Drawn(editor).Box;
        editor.StartCrop();
        Pull(editor, at.TopLeft, 40, 20);
        var kept = Drawn(editor).Box;
        // Lo que queda no se mueve. Dónde cae la línea depende de las letras instaladas.
        Assert.Equal(at.X + 40, kept.X, 0.1);
        Assert.Equal(at.Y + 20, kept.Y, 0.1);

        Pull(editor, kept.Center, 10, -500);
        Same(new ImageCrop(0.15, 0.2, 0.05, 0), Picture(editor.Document).Crop);
        Assert.Equal(kept.Width, Drawn(editor).Box.Width, 1);

        editor.ClearCrop();
        Assert.Null(Picture(editor.Document).Crop);
        Assert.Equal((200, 100), (Math.Round(Drawn(editor).Box.Width), Math.Round(Drawn(editor).Box.Height)));
        Assert.True(editor.EndCrop());
    });

    /// <summary>HTML no sabe recortar: sin esto, otro programa pegaría la imagen entera y aplastada.</summary>
    [Fact]
    public void Another_program_gets_the_picture_already_cropped() => Headless.Run(() =>
    {
        var editor = WithPhoto();
        editor.StartCrop();
        Pull(editor, new Point(Drawn(editor).Box.Left, Drawn(editor).Box.Center.Y), 50, 0);
        var html = HtmlClipboard.Write(editor.SelectedClipping()!, windowsHeader: false, Pictures.ToPng, null, Pictures.ToPng);
        var png = Convert.FromBase64String(html.Split("base64,")[1].Split('"')[0]);
        using var pasted = Pictures.Decode(png)!;
        Assert.Equal(new PixelSize(150, 100), pasted.PixelSize);
        Assert.Contains("<img width=\"150\" height=\"100\"", html, StringComparison.Ordinal);
    });

    /// <summary>Recortado, en LaTeX quedaría una foto en lugar de su código.</summary>
    [Fact]
    public void A_drawing_made_with_latex_code_is_not_cropped_but_can_be_shown_whole() => Headless.Run(() =>
    {
        var plain = WithPhoto().Document;
        var (resources, id) = plain.Resources.Add(new Resource("image/png", Photo) { Drawing = new LatexDrawing("\\begin{tikzpicture}\\draw (0,0) circle (1);\\end{tikzpicture}", ["\\usepackage{tikz}"], 150, 75) }, "png");
        DocumentEditor Chosen(ImageCrop? crop)
        {
            var picture = Picture(plain) with { ResourceId = id, Crop = crop };
            var editor = new DocumentEditor(plain with { Resources = resources, Blocks = [new Paragraph(null, [picture])] });
            editor.Press(0, Drawn(editor).Box.Center, extend: false);
            editor.Release();
            return editor;
        }

        var drawing = Chosen(null);
        drawing.StartCrop();
        Assert.False(drawing.CanCrop);
        Assert.False(drawing.IsCropping);
        Assert.True(drawing.CanFrame);

        var cropped = Chosen(new ImageCrop(0, 0, 0.5, 0));
        cropped.ClearCrop();
        Assert.Contains("\\draw (0,0) circle (1);", LatexFile.Export(cropped.Document).Tex, StringComparison.Ordinal);
    });

    [Fact]
    public void A_crop_and_a_frame_of_a_word_picture_change_nothing_else_and_come_back() => Headless.Run(() =>
    {
        var saved = Save(WithPhoto().Document);
        var editor = new DocumentEditor(Load(saved));
        editor.Press(0, Drawn(editor).Box.Center, extend: false);
        editor.Release();
        editor.StartCrop();
        Pull(editor, new Point(Drawn(editor).Box.Center.X, Drawn(editor).Box.Bottom), 0, -25);
        editor.SetFrame(Sheet);
        Assert.True(editor.IsCropping); // El marco no la suelta.

        var edited = Save(editor.Document);
        Assert.Empty(SchemaErrorList(edited));
        var xml = DocumentXml(edited);
        Assert.Contains("srcRect", xml, StringComparison.Ordinal);
        Assert.Contains("outerShdw", xml, StringComparison.Ordinal);
        var back = Load(edited);
        Same(new ImageCrop(0, 0, 0, 0.25), Picture(back).Crop);
        Assert.Equal(Sheet, PictureFrame.Of(Picture(back)));

        // Quitarlo todo deja la imagen como al principio.
        editor.SetFrame(PictureFrame.None);
        editor.ClearCrop();
        var plain = Load(Save(editor.Document));
        Assert.Null(Picture(plain).Crop);
        Assert.Equal(PictureFrame.None, PictureFrame.Of(Picture(plain)));
    });

    [Fact]
    public void A_crop_and_a_frame_are_kept_in_powerpoint() => Headless.Run(() =>
    {
        var editor = new DocumentEditor(PptxFile.New("es-ES"));
        Assert.True(editor.InsertImage(Photo, "image/png", "png"));
        editor.SetFrame(Gray);
        var shape = Again(editor.Document);
        Assert.Equal(("808080", 0.75), (shape.Line, shape.LineWidth));

        // Ya en el archivo, con contorno: también se recorta, y se le cambia el marco.
        var opened = new DocumentEditor(PptxFile.Load(new MemoryStream(Bytes(editor.Document))));
        var box = opened.Pages[0].Items.OfType<IDrawn>().Last(d => opened.Document.ParagraphAt(new BlockPath(d.Path)).Inlines[d.Inline].IsPicture()).Box;
        opened.Press(0, box.Center, extend: false);
        opened.Release();
        opened.StartCrop();
        Pull(opened, new Point(box.Left, box.Center.Y), box.Width / 4, 0);
        Assert.True(opened.IsCropping); // Está encima del hueco para el texto, que no se la queda.
        opened.SetFrame(Sheet);
        shape = Again(opened.Document);
        Same(new ImageCrop(0.25, 0, 0, 0), shape.Crop);
        Assert.NotNull(shape.Effects?.Shadow);
        Assert.Equal("BFBFBF", shape.Line);

        static byte[] Bytes(Document document)
        {
            using var stream = new MemoryStream();
            PptxFile.Save(document, stream);
            return stream.ToArray();
        }

        static Shape Again(Document document) => PptxFile.Load(new MemoryStream(Bytes(document))).ObjectsOf(0).Single(o => o.Shape.Picture is not null).Shape;
    });

    [Fact]
    public void Pages_of_a_pdf_go_framed_with_their_source_and_stay_a_pdf_through_word() => Headless.Run(() =>
    {
        var editor = new DocumentEditor(DocxFile.New(PageSetup.Default, "es-ES"));
        editor.Type("Antes después");
        editor.MoveHorizontal(-1, extend: false, word: true);
        var name = "Tomado de informe.pdf";
        using var sheets = PdfSheets.Open(Pdf("Uno", "Dos"), out _)!;
        var choice = new PdfPagesChoice([1, 2], Gray, name);
        Assert.True(editor.InsertPages([.. choice.Pages.Select(p => (sheets.Extract(p)!, choice.CaptionOf(p, sheets.Count)))], choice.Frame));
        string[] texts = ["Antes ", string.Empty, name + ", página 1", string.Empty, name + ", página 2", "después"];
        Assert.Equal(texts, editor.Document.Blocks.Select(b => b.PlainText));

        // Cabe entera en la hoja, con su leyenda al pie en la misma página.
        foreach (var page in editor.Pages)
        {
            Assert.All(page.Items.OfType<ImagePrimitive>(), i => Assert.True(i.Box.Bottom < page.Content.Bottom));
        }

        var word = Load(Save(editor.Document));
        Assert.Equal(texts, word.Blocks.Select(b => b.PlainText));
        Assert.Equal(Gray, PictureFrame.Of(Picture(word)));
        Assert.Equal("image/png", word.Resources.Find(Picture(word).ResourceId)!.ContentType);

        // Recortada en Word, a LaTeX va el PDF con el recorte en sus propias medidas.
        var cropped = new DocumentEditor(word with { Blocks = word.Blocks.SetItem(1, ((Paragraph)word.Blocks[1]) with { Inlines = [Picture(word).WithCrop(new ImageCrop(0, 0.5, 0, 0), Length.FromPoints(150), Length.FromPoints(100))] }) });
        var latex = LatexFile.Export(cropped.Document);
        Assert.Equal(2, latex.Figures.Count(f => f.Path.EndsWith(".pdf", StringComparison.Ordinal)));
        Assert.Contains("\\ConMarco{808080}{0.75bp}{\\includegraphics[trim=0 0 0 200,clip,width=150bp,height=100bp]{figuras/imagen1.pdf}}", latex.Tex, StringComparison.Ordinal);
        Assert.Contains("\\newcommand{\\ConMarco}", latex.Tex, StringComparison.Ordinal);

        editor.Undo();
        Assert.Equal("Antes después", editor.Document.Blocks.Single().PlainText);
    });

    /// <summary>La copia lleva el PDF dentro, y no por eso se dibuja como una figura de LaTeX, que no tiene fondo.</summary>
    [Fact]
    public void An_inserted_page_is_a_white_sheet() => Headless.Run(() =>
    {
        var editor = new DocumentEditor(DocxFile.New(PageSetup.Default, "es-ES"));
        Assert.True(editor.InsertPages([(Pdf("Uno"), null)], Sheet));
        var page = editor.Document.Resources.Find(Picture(editor.Document).ResourceId)!;
        Assert.NotNull(PagePdf.Of(page));
        using var drawn = Pictures.Decode(page.Bytes.ToArray())!;
        var corner = new byte[4];
        unsafe
        {
            fixed (byte* first = corner)
            {
                drawn.CopyPixels(new PixelRect(5, 5, 1, 1), (nint)first, 4, 4);
            }
        }

        Assert.Equal([255, 255, 255, 255], corner);
    });

    [Fact]
    public void Pages_of_a_pdf_go_side_by_side_on_a_slide() => Headless.Run(() =>
    {
        var editor = new DocumentEditor(PptxFile.New("es-ES"));
        var before = editor.Document.ObjectsOf(0).Count();
        Assert.True(editor.InsertPages([(Pdf("Uno"), "A"), (Pdf("Dos"), "B")], Gray));
        using var stream = new MemoryStream();
        PptxFile.Save(editor.Document, stream);
        var slide = PptxFile.Load(new MemoryStream(stream.ToArray()));
        var objects = slide.ObjectsOf(0).Select(o => o.Shape).ToList();
        Assert.Equal(before + 4, objects.Count);
        var pages = objects.Where(o => o.Picture is not null).ToList();
        Assert.True(pages[0].Floating!.OffsetX!.Value + pages[0].Width < pages[1].Floating!.OffsetX!.Value);
        Assert.All(pages, p => Assert.Equal("application/pdf", PagePdf.Of(slide.Resources.Find(p.Picture!)!)!.ContentType));
        Assert.False(editor.InsertPages([("nada"u8.ToArray(), null)], Gray));
    });

    [Theory]
    [InlineData("\\fbox{\\includegraphics[width=100bp]{foto}}", "000000", 0.4)]
    [InlineData("\\fcolorbox{gray}{white}{\\includegraphics[width=100bp]{foto}}", "808080", 0.4)]
    [InlineData("\\frame{ \\includegraphics[width=100bp]{foto} }", "000000", 0.4)]
    [InlineData("\\ConMarco{404040}{2.25bp}{\\includegraphics[width=100bp]{foto}}", "404040", 2.25)]
    public void A_box_around_a_picture_is_its_frame(string command, string color, double width) => InLatex(command, (path, document) =>
    {
        var image = Picture(document);
        Assert.Equal((color, width), (image.Frame!.Line, Math.Round(image.Frame.LineWidth, 2)));
        Assert.Equal(File.ReadAllText(path), LatexFile.Export(document).Tex);

        // Al recortar cambia la imagen; el marco queda como se escribió, y al quitarlo se va la caja.
        var at = document.Paragraphs().First(p => document.ParagraphAt(p).Inlines.Contains(image));
        Document With(Inline changed) => document.ReplaceAt(at, document.ParagraphAt(at).ReplaceInline(document.ParagraphAt(at).Inlines.IndexOf(image), changed));
        var cropped = LatexFile.Export(With(image.WithCrop(new ImageCrop(0.5, 0, 0, 0), image.Width * 0.5, image.Height))).Tex;
        Assert.Contains(command[..command.IndexOf("\\incl", StringComparison.Ordinal)] + "\\includegraphics[trim=", cropped, StringComparison.Ordinal);
        Assert.Contains("Antes \\includegraphics[width=100bp]{foto} y", LatexFile.Export(With(image.WithFrame(PictureFrame.None))).Tex, StringComparison.Ordinal);
    });

    [Fact]
    public void Cropping_a_latex_picture_keeps_its_other_options() => InLatex("\\includegraphics[angle=5,width=100bp]{foto}", (path, document) =>
    {
        var image = Picture(document);
        var paragraph = (Paragraph)document.Blocks[0];
        Document With(Inline changed) => document.ReplaceBlock(0, paragraph.ReplaceInline(paragraph.Inlines.IndexOf(image), changed));
        var edited = With(image.WithCrop(new ImageCrop(0, 0, 0.5, 0), image.Width * 0.5, image.Height).WithFrame(Gray));
        LatexFile.Save(edited, path);
        var tex = File.ReadAllText(path);
        Assert.Contains("\\ConMarco{808080}{0.75bp}{\\includegraphics[trim=0 0 100 0,clip,width=50bp,height=50bp,angle=5]{foto}}", tex, StringComparison.Ordinal);
        Assert.Single(tex.Split("\\newcommand{\\ConMarco}").Skip(1)); // Un archivo que ya existía también la define.
        var back = Picture(LatexFile.Load(path));
        Same(new ImageCrop(0, 0, 0.5, 0), back.Crop);
        Assert.Equal(Gray, PictureFrame.Of(back));
    });

    [Fact]
    public void Chosen_pages_are_written_as_ranges() => Assert.Equal("1-3, 5, 8-9", PdfPagesDialog.Ranges([1, 2, 3, 5, 8, 9]));

    private static void InLatex(string command, Action<string, Document> test)
    {
        var folder = Directory.CreateTempSubdirectory("texsync").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "foto.png"), Photo);
            var path = Path.Combine(folder, "a.tex");
            File.WriteAllText(path, string.Create(CultureInfo.InvariantCulture, $"\\documentclass{{article}}\n\\usepackage{{graphicx,xcolor}}\n\\begin{{document}}\nAntes {command} y después.\n\\end{{document}}\n"));
            test(path, LatexFile.Load(path));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
