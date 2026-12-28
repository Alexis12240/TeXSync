using System.Text;
using TeXSync.App;
using TeXSync.Pdfium;

namespace TeXSync.Tests;

/// <summary>Cómo cae cada página en el papel de la impresora. Hablar con una de verdad se prueba a mano; véase <c>docs/publicar.md</c>.</summary>
public class PrintTests
{
    private const short LetterId = 1, A4Id = 9;

    // Como las dan los controladores, que redondean cada uno a su manera.
    private static readonly (short, int, int)[] Papers = [(LetterId, 2159, 2794), (A4Id, 2100, 2970), (11, 1480, 2100)];

    [Fact]
    public void Each_page_asks_for_its_own_paper_and_orientation()
    {
        Assert.Equal(LetterId, PrintPaper.Choose(612, 792, Papers).Id);
        Assert.False(PrintPaper.Choose(612, 792, Papers).Landscape);

        var wide = PrintPaper.Choose(841.89, 595.28, Papers);
        Assert.Equal((A4Id, true), (wide.Id!.Value, wide.Landscape));

        // Una diapositiva: ningún papel de la impresora mide eso, así que se pide a medida, de pie y girado.
        var slide = PrintPaper.Choose(960, 540, Papers);
        Assert.Null(slide.Id);
        Assert.Equal((1905, 3387, true), ((int)slide.Width, (int)slide.Length, slide.Landscape));
    }

    [Fact]
    public void A_page_keeps_its_size_and_only_shrinks_when_the_paper_is_smaller()
    {
        // Carta en carta a 600 puntos por pulgada, con márgenes que la impresora no alcanza: la página empieza en el borde del papel.
        Assert.Equal(new PrintPaper.Place(-100, -120, 5100, 6600, false), PrintPaper.Fit(612, 792, (600, 600), (5100, 6600), (100, 120)));

        // Un A5 en carta: a su tamaño y centrado.
        var small = PrintPaper.Fit(420, 595, (600, 600), (5100, 6600), (0, 0));
        Assert.Equal((3500, 800), (small.Width, small.X));

        // Un A4 en carta: no cabe de alto.
        var tall = PrintPaper.Fit(595.28, 841.89, (600, 600), (5100, 6600), (0, 0));
        Assert.InRange(tall.Height, 6500, 6650);
        Assert.Equal(595.28 / 841.89, (double)tall.Width / tall.Height, 3);

        // La impresora no aceptó el papel apaisado: la página va girada.
        var turned = PrintPaper.Fit(792, 612, (600, 600), (5100, 6600), (0, 0));
        Assert.Equal((true, 5100, 6600), (turned.Turned, turned.Width, turned.Height));
    }

    [Fact]
    public void A_page_that_blends_colours_is_known_and_painted_in_bands_over_white()
    {
        static byte[] Pdf(string content) => Encoding.Latin1.GetBytes($"""
            %PDF-1.4
            1 0 obj <</Type/Catalog/Pages 2 0 R>> endobj
            2 0 obj <</Type/Pages/Kids[3 0 R]/Count 1>> endobj
            3 0 obj <</Type/Page/Parent 2 0 R/MediaBox[0 0 100 100]/Contents 4 0 R/Resources<</ExtGState<</G <</ca 0.5>>>>>>>> endobj
            4 0 obj <</Length {content.Length}>> stream
            {content}
            endstream endobj
            trailer <</Root 1 0 R>>
            """);

        using (var plain = PdfFile.Open(Pdf("1 0 0 rg 0 0 100 50 re f"), out _)!)
        using (var page = plain.Page(1)!)
        {
            Assert.False(page.Blends());
        }

        using var file = PdfFile.Open(Pdf("/G gs 1 0 0 rg 0 0 100 50 re f"), out _)!;
        using var mixed = file.Page(1)!;
        Assert.True(mixed.Blends());

        // Las filas 40 a 59: arriba, blanco; abajo, rojo a medias, en azul, verde y rojo.
        var band = new byte[300 * 20];
        Assert.True(mixed.Paint(band, 100, 100, 40, 20, turned: false));
        Assert.Equal([255, 255, 255], band[(300 * 5)..((300 * 5) + 3)]);
        var half = band[(300 * 15)..((300 * 15) + 3)];
        Assert.InRange(half[0], 126, 129);
        Assert.Equal(255, half[2]);
    }
}
