using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Media.Imaging;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Las figuras en PDF de LaTeX: su tamaño, su dibujo y su paso a Word.</summary>
public sealed class PdfFigureTests
{
    public PdfFigureTests() => Headless.Start();

    /// <summary>Una página de 200×100 con la mitad izquierda roja y la derecha sin pintar.</summary>
    private static string Simple(string page = "/MediaBox [0 0 200 100]", string group = "") =>
        "%PDF-1.4\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n" +
        $"2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 {group} >>\nendobj\n" +
        $"3 0 obj\n<< /Type /Page /Parent 2 0 R {page} /Contents 4 0 R /Note /BitstreamVera >>\nendobj\n" +
        "4 0 obj\n<< /Length 29 >>\nstream\n1 0 0 rg 0 0 100 100 re f    \nendstream\nendobj\n" +
        "trailer\n<< /Root 1 0 R /Size 5 >>\n%%EOF\n";

    /// <summary>El mismo con sus objetos comprimidos juntos, como los escriben los programas actuales.</summary>
    private static byte[] Compressed()
    {
        string[] objects = ["<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>", "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] >>"];
        var index = string.Empty;
        var at = 0;
        for (var i = 0; i < objects.Length; i++)
        {
            index += string.Create(CultureInfo.InvariantCulture, $"{i + 1} {at} ");
            at += objects[i].Length + 1;
        }

        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(Encoding.Latin1.GetBytes(index + string.Join(' ', objects)));
        }

        return [.. Encoding.Latin1.GetBytes($"%PDF-1.5\n5 0 obj\n<< /Type /ObjStm /N 3 /First {index.Length} /Filter /FlateDecode /Length {packed.Length} >>\nstream\r\n"),
            .. packed.ToArray(), .. "\nendstream\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF\n"u8];
    }

    private static byte[] Bytes(string pdf) => Encoding.Latin1.GetBytes(pdf);

    private static void WithFigure(byte[] pdf, string command, Action<string, Document> test)
    {
        var folder = Directory.CreateTempSubdirectory("texsync").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "curva.pdf"), pdf);
            var path = Path.Combine(folder, "a.tex");
            File.WriteAllText(path, "\\documentclass{article}\n\\usepackage{graphicx}\n\\begin{document}\n" + command + "\n\\end{document}\n");
            test(folder, LatexFile.Load(path));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static Image? Figure(Document document) => document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Image>().SingleOrDefault();

    private static (double, double) SizeOf(byte[] pdf)
    {
        (double, double) size = default;
        WithFigure(pdf, "\\includegraphics{curva}", (_, document) => size = Figure(document) is { } image ? (Math.Round(image.Width.Points), Math.Round(image.Height.Points)) : default);
        return size;
    }

    [Fact]
    public void A_pdf_figure_has_the_size_of_its_first_page()
    {
        Assert.Equal((200, 100), SizeOf(Bytes(Simple())));
        Assert.Equal((200, 100), SizeOf(Compressed()));
        Assert.Equal((100, 200), SizeOf(Bytes(Simple("/MediaBox [0 0 200 100] /Rotate 90"))));
        Assert.Equal((200, 100), SizeOf(Bytes(Simple(string.Empty, "/MediaBox [10 10 210 110]")))); // Heredada del grupo.
        Assert.Equal((150, 50), SizeOf(Bytes(Simple("/MediaBox [0 0 200 100] /CropBox [50 -20 300 50]"))));
        Assert.Equal(default, SizeOf(Bytes("%PDF-1.4\nnada")));
    }

    [Fact]
    public void A_pdf_is_drawn_with_a_transparent_background_and_a_broken_one_is_not() => Headless.Run(() =>
    {
        using var bitmap = Pictures.Decode(Bytes(Simple()))!;
        Assert.Equal((2000, 1000), (bitmap.PixelSize.Width, bitmap.PixelSize.Height));
        Assert.Equal((255, 255), (Pixel(bitmap, 500).Red, Pixel(bitmap, 500).Alpha));
        Assert.Equal(0, Pixel(bitmap, 1500).Alpha);
        Assert.Null(Pictures.Decode(Bytes("%PDF-1.4\nnada")));
    });

    private static (int Red, int Alpha) Pixel(Bitmap bitmap, int x)
    {
        var pixel = new byte[4];
        var handle = GCHandle.Alloc(pixel, GCHandleType.Pinned);
        bitmap.CopyPixels(new Avalonia.PixelRect(x, 500, 1, 1), handle.AddrOfPinnedObject(), 4, 4);
        handle.Free();

        return (pixel[2], pixel[3]);
    }

    [Fact]
    public void A_pdf_figure_goes_to_word_as_pixels_and_stays_a_pdf_in_latex() => WithFigure(Bytes(Simple()), "Antes \\includegraphics[width=100bp]{curva} y después.", (folder, document) => Headless.Run(() =>
    {
        Assert.Equal(File.ReadAllText(Path.Combine(folder, "a.tex")), LatexFile.Export(document with { Blocks = [.. document.Blocks] }).Tex);

        using var stream = new MemoryStream();
        DocxFile.Save(Pictures.WithPixels(document), stream);
        Assert.Equal(0, SchemaErrors(stream.ToArray()));
        var word = DocxFile.Load(new MemoryStream(stream.ToArray()));
        var image = Figure(word)!;
        Assert.Equal((100, 50), (Math.Round(image.Width.Points), Math.Round(image.Height.Points)));
        Assert.Equal("image/png", word.Resources.Find(image.ResourceId)!.ContentType);

        // Pegada en otro documento sigue siendo el dibujo si se guarda en LaTeX.
        var editor = new DocumentEditor(DocxFile.New(PageSetup.Default, "es-ES"));
        editor.Paste(document.Copy(new TextPosition(BlockPath.Top(0), 0), new TextPosition(BlockPath.Top(0), document.Blocks[0].PlainText.Length)));
        Assert.EndsWith(".pdf", Assert.Single(LatexFile.Export(editor.Document).Figures).Path, StringComparison.Ordinal);
    }));

    [Fact]
    public void A_figure_taller_than_the_page_is_shown_whole() => WithFigure(Bytes(Simple("/MediaBox [0 0 100 400]")), "\\includegraphics[width=\\textwidth]{curva}", (_, document) =>
    {
        var page = Assert.Single(PageLayout.Paginate(document));
        var drawn = page.Items.OfType<ImagePrimitive>().Single().Box;
        Assert.True(drawn.Bottom <= page.Content.Bottom);
        Assert.Equal(4, drawn.Height / drawn.Width, 2);
    });

    /// <summary>
    /// Tres páginas en un árbol de dos niveles, como los de los programas de dibujo: 200×100, 100×300 pintada de rojo, y
    /// 50×50. Las dos primeras van en un grupo propio.
    /// </summary>
    private static string ThreePages() =>
        "%PDF-1.4\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n" +
        "2 0 obj\n<< /Type /Pages /Kids [3 0 R 6 0 R] /Count 3 >>\nendobj\n" +
        "3 0 obj\n<< /Type /Pages /Parent 2 0 R /Kids [4 0 R 5 0 R] /Count 2 >>\nendobj\n" +
        "4 0 obj\n<< /Type /Page /Parent 3 0 R /MediaBox [0 0 200 100] >>\nendobj\n" +
        "5 0 obj\n<< /Type /Page /Parent 3 0 R /MediaBox [0 0 100 300] /Contents 7 0 R >>\nendobj\n" +
        "6 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 50 50] >>\nendobj\n" +
        "7 0 obj\n<< /Length 29 >>\nstream\n1 0 0 rg 0 0 100 300 re f    \nendstream\nendobj\n" +
        "trailer\n<< /Root 1 0 R /Size 8 >>\n%%EOF\n";

    [Fact]
    public void Another_page_of_a_pdf_is_shown_with_its_own_size_and_drawing() =>
        WithFigure(Bytes(ThreePages()), "\\includegraphics[page=2]{curva}\n\\includegraphics[page=3]{curva}\n\\includegraphics{curva}", (_, document) =>
        {
            var images = document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Image>().ToList();
            Assert.Equal([(100d, 300d), (50d, 50d), (200d, 100d)], images.Select(i => (Math.Round(i.Width.Points), Math.Round(i.Height.Points))));
            Assert.Equal([2, 3, 1], images.Select(i => document.Resources.Find(i.ResourceId)!.Page));

            // Se dibuja esa página: alta y roja.
            using var picture = Pictures.Decode(Bytes(ThreePages()), 2)!;
            Assert.True(picture.Size.Height > picture.Size.Width);

            // Y al exportar a LaTeX un documento que no viene de este archivo sigue siendo esa página.
            var tex = LatexFile.Export(document with { Source = null }).Tex;
            Assert.Contains("page=2,", tex, StringComparison.Ordinal);
            Assert.Contains("page=3,", tex, StringComparison.Ordinal);
        });

    [Fact]
    public void A_page_the_pdf_does_not_have_is_kept_as_written() =>
        WithFigure(Bytes(Simple()), "\\includegraphics[page=2]{curva}", (_, document) => Assert.Null(Figure(document)));

    [Fact]
    public void Pictures_are_not_decoded_until_their_page_is_drawn() => WithFigure(Bytes(Simple()), "\\includegraphics{curva}", (_, document) =>
        Assert.False(PageLayout.Paginate(document)[0].Items.OfType<ImagePrimitive>().Single().Picture!.IsValueCreated));
}
