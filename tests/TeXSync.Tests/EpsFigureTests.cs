using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Media.Imaging;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Las figuras EPS de LaTeX: su tamaño, su dibujo con el intérprete propio de PostScript y su paso a Word.</summary>
public sealed class EpsFigureTests
{
    public EpsFigureTests() => Headless.Start();

    /// <summary>Una figura de 200×100 puntos con <paramref name="body"/> como programa.</summary>
    private static byte[] Eps(string body, string box = "%%BoundingBox: 0 0 200 100") =>
        Encoding.Latin1.GetBytes("%!PS-Adobe-3.0 EPSF-3.0\n" + box + "\n%%EndComments\n" + body + "\nshowpage\n%%EOF\n");

    /// <summary>La mitad izquierda roja, con lo que usan los programas que las generan: procedimientos, diccionarios y bucles.</summary>
    private static readonly byte[] Red = Eps("""
        20 dict begin
        /box {newpath moveto dup 0 exch rlineto exch 0 rlineto 0 exch neg rlineto closepath} bind def
        /n 0 def 1 1 10 {n add /n exch def} for
        n 55 eq {1 0 0 setrgbcolor} {0 0 1 setrgbcolor} ifelse
        100 100 0 0 box fill
        end
        """);

    private static (int Red, int Green, int Blue, int Alpha) Pixel(Bitmap bitmap, int x, int y = 500)
    {
        var pixel = new byte[4];
        var handle = GCHandle.Alloc(pixel, GCHandleType.Pinned);
        bitmap.CopyPixels(new Avalonia.PixelRect(x, y, 1, 1), handle.AddrOfPinnedObject(), 4, 4);
        handle.Free();
        return (pixel[2], pixel[1], pixel[0], pixel[3]);
    }

    private static void WithFigure(byte[] eps, string command, Action<string, Document> test)
    {
        var folder = Directory.CreateTempSubdirectory("texsync").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "curva.eps"), eps);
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

    private static (double, double) SizeOf(byte[] eps)
    {
        (double, double) size = default;
        WithFigure(eps, "\\includegraphics{curva}", (_, document) => size = Figure(document) is { } image ? (Math.Round(image.Width.Points), Math.Round(image.Height.Points)) : default);
        return size;
    }

    [Fact]
    public void An_eps_figure_has_the_size_of_its_box()
    {
        Assert.Equal((200, 100), SizeOf(Red));
        Assert.Equal((150, 50), SizeOf(Eps(string.Empty, "%%BoundingBox: 0 0 200 100\n%%HiResBoundingBox: 10 20 160.2 70")));
        Assert.Equal((80, 40), SizeOf(Eps("%%BoundingBox: 20 10 100 50", "%%BoundingBox: (atend)")));
        Assert.Equal(default, SizeOf(Eps(string.Empty, string.Empty)));
    }

    [Fact]
    public void An_eps_is_drawn_with_a_transparent_background() => Headless.Run(() =>
    {
        using var bitmap = Pictures.Decode(Red)!;
        Assert.Equal((2000, 1000), (bitmap.PixelSize.Width, bitmap.PixelSize.Height));
        Assert.Equal((255, 0, 0, 255), Pixel(bitmap, 500));
        Assert.Equal(0, Pixel(bitmap, 1500).Alpha);
    });

    [Fact]
    public void Text_images_and_curves_are_drawn() => Headless.Run(() =>
    {
        // Un texto en Helvetica, una imagen de 2×1 (negro y blanco) y un círculo azul en la mitad derecha.
        using var bitmap = Pictures.Decode(Eps("""
            /Helvetica findfont 40 scalefont setfont 10 60 moveto (Hi) show
            (Hi) stringwidth pop 0 gt { gsave 0 0 translate 100 50 scale 2 1 8 [2 0 0 1 0 0] {<00FF>} image grestore } if
            0 0 1 setrgbcolor 150 50 40 0 360 arc fill
            """))!;
        Assert.Equal((0, 0, 0, 255), Pixel(bitmap, 100, 900));
        Assert.Equal((255, 255, 255, 255), Pixel(bitmap, 800, 900));
        Assert.Equal((0, 0, 255, 255), Pixel(bitmap, 1500));
        var text = Enumerable.Range(100, 400).SelectMany(x => Enumerable.Range(250, 150).Where(y => y % 10 == 0).Select(y => Pixel(bitmap, x, y))).Count(p => p.Alpha > 200);
        Assert.True(text > 20, "El texto se dibuja.");
    });

    [Fact]
    public void A_program_that_never_ends_or_reads_files_draws_nothing_and_stops() => Headless.Run(() =>
    {
        var watch = Stopwatch.StartNew();
        Assert.Null(Pictures.Decode(Eps("{} loop")));
        Assert.Null(Pictures.Decode(Eps("/f {f} def f")));
        Assert.Null(Pictures.Decode(Eps("(C:/Windows/win.ini) (r) file 0 0 moveto 100 100 lineto stroke")));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30));

        // Lo dibujado antes de un error se queda.
        using var partial = Pictures.Decode(Eps("1 0 0 setrgbcolor 0 0 100 100 rectfill nosuchoperator"))!;
        Assert.Equal(255, Pixel(partial, 500).Red);
    });

    [Fact]
    public void An_eps_figure_goes_to_word_as_pixels_and_stays_an_eps_in_latex() => WithFigure(Red, "Antes \\includegraphics[width=100bp]{curva} y después.", (folder, document) => Headless.Run(() =>
    {
        Assert.Equal(File.ReadAllText(Path.Combine(folder, "a.tex")), LatexFile.Export(document with { Blocks = [.. document.Blocks] }).Tex);
        Assert.Equal("application/postscript", document.Resources.Find(Figure(document)!.ResourceId)!.ContentType);

        using var stream = new MemoryStream();
        DocxFile.Save(Pictures.WithPixels(document), stream);
        Assert.Equal(0, SchemaErrors(stream.ToArray()));
        var word = DocxFile.Load(new MemoryStream(stream.ToArray()));
        var image = Figure(word)!;
        Assert.Equal((100, 50), (Math.Round(image.Width.Points), Math.Round(image.Height.Points)));
        Assert.Equal("image/png", word.Resources.Find(image.ResourceId)!.ContentType);

        // Pegada en otro documento sigue siendo el EPS si se guarda en LaTeX.
        var editor = new DocumentEditor(DocxFile.New(PageSetup.Default, "es-ES"));
        editor.Paste(document.Copy(new TextPosition(BlockPath.Top(0), 0), new TextPosition(BlockPath.Top(0), document.Blocks[0].PlainText.Length)));
        Assert.EndsWith(".eps", Assert.Single(LatexFile.Export(editor.Document).Figures).Path, StringComparison.Ordinal);
    }));
}
