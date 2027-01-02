using System.Globalization;
using System.Text;
using TeXSync.Pdfium;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Seleccionar y copiar de un PDF por el orden en que se lee, no por el que tiene el archivo.</summary>
public sealed class PdfReadingTests
{
    private const double Width = 600;
    private const double Height = 800;

    /// <summary>Una página con cada texto en su sitio, medido desde arriba, en Courier: cada letra avanza 0.6 de su tamaño.</summary>
    private static PdfReading Read(params (double X, double Y, double Size, string Text)[] texts)
    {
        var content = string.Concat(texts.Select(t => string.Create(CultureInfo.InvariantCulture, $"BT /F {t.Size} Tf {t.X} {Height - t.Y} Td ({t.Text.Replace("(", "\\(", StringComparison.Ordinal).Replace(")", "\\)", StringComparison.Ordinal)}) Tj ET\n")));
        using var file = PdfEditor.Open(Encoding.Latin1.GetBytes($"""
            %PDF-1.7
            1 0 obj <</Type/Catalog/Pages 2 0 R>> endobj
            2 0 obj <</Type/Pages/Kids[3 0 R]/Count 1/MediaBox[0 0 {Width} {Height}]/Resources<</Font<</F 4 0 R>>>>>> endobj
            3 0 obj <</Type/Page/Parent 2 0 R/Contents 5 0 R>> endobj
            4 0 obj <</Type/Font/Subtype/Type1/BaseFont/Courier/Encoding/WinAnsiEncoding>> endobj
            5 0 obj <</Length {content.Length}>> stream
            {content}
            endstream endobj
            trailer <</Root 1 0 R>>
            %%EOF
            """), out _);
        return new PdfReading(Assert.IsType<PdfEditor>(file).Letters(0), Width, Height);
    }

    private static string All(PdfReading page, Func<string, bool>? knows = null) => PdfReading.TextOf([(page, 0, page.Count)], knows);

    private static (double, double, double, string)[] Lines(double x, double y, params string[] lines) => [.. lines.Select((l, i) => (x, y + (i * 12), 10.0, l))];

    [Fact]
    public void Lines_come_back_as_paragraphs_with_their_words_whole()
    {
        var page = Read([(50, 60, 16, "Objetivo"), .. Lines(50, 100, "Medir la altura del agua en cada pun-", "to, con un enfoque teórico-práctico y", "otro teórico-", "práctico, sin prisa y dentro del agu-", "jero."), .. Lines(62, 160, "Otro párrafo empieza con sangría y si-"), .. Lines(50, 172, "gue abajo.")]);
        Assert.Equal("Objetivo\nMedir la altura del agua en cada punto, con un enfoque teórico-práctico y otro teórico-práctico, sin prisa y dentro del agujero.\nOtro párrafo empieza con sangría y sigue abajo.", All(page));
    }

    [Fact]
    public void A_hyphen_that_belongs_to_the_word_stays_when_both_halves_are_words()
    {
        var page = Read(Lines(50, 100, "Se firmó un acuerdo franco-", "alemán sobre el uso del bien-", "estar."));
        Assert.Equal("Se firmó un acuerdo franco-alemán sobre el uso del bienestar.", All(page, w => w is "franco" or "alemán" or "bien" or "estar" or "bienestar"));
    }

    [Fact]
    public void A_bibliography_goes_on_in_the_other_column()
    {
        string[] left = ["[8] A. Ruiz, Agua y suelo, Revista", "de Hidrología 12 (2011).", "[9] B. Soto and C. Vega, Presas de", "Sonora, Editorial Norte (2014)."];
        string[] right = ["[10] D. Luna et al., Riego en zonas", "Áridas, Anales 7 (2016).", "[11] E. Mora, Canales abiertos y", "Compuertas, Tesis (2018)."];
        var page = Read([.. left.Zip(right).SelectMany((l, i) => new[] { (50.0, 100 + (i * 12.0), 10.0, l.First), (300.0, 100 + (i * 12.0), 10.0, l.Second) })]);
        var text = All(page);
        Assert.DoesNotContain("\t", text, StringComparison.Ordinal);
        Assert.True(text.IndexOf("Editorial Norte", StringComparison.Ordinal) < text.IndexOf("[10]", StringComparison.Ordinal), text);
    }

    [Fact]
    public void Labels_of_a_figure_do_not_turn_two_columns_into_a_table()
    {
        string[] left = ["Esta columna tiene texto seguido de", "arriba abajo y no lleva figuras, así", "que sus renglones son todos largos y", "casi siempre siguen la frase anterior", "sin que nada los corte por en medio", "ni los mueva de su sitio. Además de", "eso, continúa bastante más abajo para", "que quede claro que es una columna de", "verdad y no las celdas de una tabla", "con varias filas, aunque las alturas", "coincidan con las de la otra columna", "de la misma página del artículo."];
        string[] right = ["La otra columna empieza después de la", "figura y tiene también texto seguido", "con renglones largos que continúan la", "frase del anterior, como en cualquier", "artículo impreso a dos columnas con", "una figura arriba y su texto debajo", "hasta llegar al final de la página", "donde termina este ejemplo."];
        var labels = Enumerable.Range(0, 24).Select(i => (300.0 + (i * 53 % 150), 40 + (i * 4.5), 4.0, "car:0." + (70 + i)));
        var page = Read([.. Lines(50, 100, left), .. labels, .. Lines(300, 148, right)]);
        var text = All(page);
        Assert.Contains("frase anterior sin que nada los corte por en medio ni los mueva", text, StringComparison.Ordinal);
        Assert.Contains("texto seguido con renglones largos que continúan la frase del anterior", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Each_column_is_read_whole_and_the_blank_beside_it_is_its_own()
    {
        string[] left = ["Esta columna es la de la izquier-", "da y se lee entera antes de pasar", "a la otra, aunque el archivo las", "escriba renglón por renglón y las", "dos queden a la misma altura."];
        string[] right = ["La segunda columna sigue después", "con sus propios renglones, que son", "casi igual de largos que los de la", "primera para que no parezcan las", "celdas de una tabla cualquiera."];
        var page = Read([.. left.Zip(right).SelectMany((l, i) => new[] { (50.0, 100 + (i * 12.0), 10.0, l.First), (300.0, 100 + (i * 12.0), 10.0, l.Second) }), (298, 760, 10, "7")]);
        Assert.Equal("Esta columna es la de la izquierda y se lee entera antes de pasar a la otra, aunque el archivo las escriba renglón por renglón y las dos queden a la misma altura.\nLa segunda columna sigue después con sus propios renglones, que son casi igual de largos que los de la primera para que no parezcan las celdas de una tabla cualquiera.\n7", All(page));

        // Al bajar arrastrando por la izquierda hasta el margen, la selección acaba con esa columna.
        var end = string.Concat(left).Count(c => c != ' ');
        Assert.Equal(end, page.PlaceAt(270, 148));
        Assert.Equal(end, page.PlaceAt(250, 780));
    }

    [Fact]
    public void Rows_of_a_table_keep_their_cells_apart()
    {
        var page = Read((50, 100, 10, "Modelo"), (200, 100, 10, "Error"), (300, 100, 10, "Tiempo"), (50, 114, 10, "Muy grande"), (200, 114, 10, "0.12"), (300, 114, 10, "14.9"));
        Assert.Equal("Modelo\tError\tTiempo\nMuy grande\t0.12\t14.9", All(page));
    }

    [Fact]
    public void A_cell_of_two_lines_is_read_whole_beside_the_ones_of_one()
    {
        var page = Read((50, 100, 10, "Trama"), (150, 100, 10, "Contenido"), (50, 120, 10, "g, r, s"), (150, 114, 10, "Ciclo de prueba, regreso a"), (150, 126, 10, "cero y modo de espera"), (50, 140, 10, "A"), (150, 140, 10, "Pinza"));
        Assert.Equal("Trama\tContenido\ng, r, s\tCiclo de prueba, regreso a cero y modo de espera\nA\tPinza", All(page));
    }

    /// <summary>Lo seleccionado de una fracción con texto antes y después: el archivo la escribe por pisos.</summary>
    [Fact]
    public void A_formula_is_one_box_and_nothing_is_painted_twice()
    {
        var page = Read([.. Lines(50, 100, "El valor medio de la muestra es el siguiente:"), (150, 130, 10, "x ="), (180, 123, 10, "a + b"), (186, 137, 10, "n"), (400, 130, 10, "(1)"), .. Lines(50, 160, "donde el tamaño de la muestra es conocido.")]);
        Assert.Equal("El valor medio de la muestra es el siguiente:\nx = a + b n (1)\ndonde el tamaño de la muestra es conocido.", All(page));
        Assert.Equal(3, page.Boxes(0, page.Count).Count);
        for (var first = 0; first < page.Count; first++)
        {
            for (var end = first + 1; end <= page.Count; end++)
            {
                var boxes = page.Boxes(first, end, filled: true);
                Assert.DoesNotContain(boxes.SelectMany((a, i) => boxes.Skip(i + 1).Select(b => (A: a, B: b))), p => p.A.Touches(p.B, -0.01));
            }
        }
    }

    [Fact]
    public void Two_pages_are_copied_without_the_number_between_them()
    {
        var (one, two) = (Read([.. Lines(50, 100, "El párrafo sigue en la página que vie-"), (298, 760, 10, "1")]), Read(Lines(50, 60, "ne después, sin su número en medio.")));
        Assert.Equal("El párrafo sigue en la página que viene después, sin su número en medio.", PdfReading.TextOf([(one, 0, one.Count), (two, 0, two.Count)]));
    }

    [Fact]
    public void An_accent_drawn_apart_goes_with_its_letter()
    {
        var page = Read((50, 100, 10, "funci"), (80, 100, 10, "´"), (80, 100, 10, "on"));
        Assert.Equal("función", All(page));
    }
}
