using System.IO.Compression;
using System.Text;
using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Insertar › Gráfico y Editar datos, como en Word: el gráfico y su hoja de datos se crean o se cambian.</summary>
public sealed class ChartEditTests
{
    public ChartEditTests() => Headless.Start();

    private static Document Blank() =>
        DocxFile.New(PageSetup.ForRegion("MX"), "es-MX") with { Blocks = [new Paragraph(null, [new TextRun("Ventas del año")])] };

    private static Chart OnlyChart(Document document) =>
        document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<PreservedInline>().Select(i => i.Shape?.Chart).OfType<Chart>().Single();

    private static Dictionary<string, byte[]> Entries(byte[] package)
    {
        using var zip = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
        return zip.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var stream = e.Open();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        });
    }

    /// <summary>Errores de esquema de todo el paquete, también los de las partes de los gráficos.</summary>
    private static List<string> PackageErrors(byte[] package)
    {
        using var doc = DocumentFormat.OpenXml.Packaging.WordprocessingDocument.Open(new MemoryStream(package), false);
        return [.. new DocumentFormat.OpenXml.Validation.OpenXmlValidator().Validate(doc).Select(e => $"{e.Part?.Uri}{e.Path?.XPath}: {e.Description}")];
    }

    /// <summary>El texto de la hoja de la hoja de datos incrustada del único gráfico.</summary>
    private static string Sheet(byte[] package)
    {
        var workbook = Entries(package).Single(e => e.Key.EndsWith(".xlsx", StringComparison.Ordinal)).Value;
        using var zip = new ZipArchive(new MemoryStream(workbook), ZipArchiveMode.Read);
        using var reader = new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>Selecciona el gráfico con un clic en su centro.</summary>
    private static void Select(DocumentEditor editor)
    {
        var box = editor.Pages[0].Items.OfType<ShapePrimitive>().Single().Box;
        editor.Press(0, box.Center, extend: false);
        editor.Release();
    }

    private static byte[] WithChart(Chart chart)
    {
        var (document, _) = Blank().InsertShape(new TextPosition(BlockPath.Top(0), 0), Editing.NewChart(chart.Kind) with { Chart = chart });
        return Save(document);
    }

    [Theory]
    [InlineData(ChartKind.Column)]
    [InlineData(ChartKind.Bar)]
    [InlineData(ChartKind.Line)]
    [InlineData(ChartKind.Area)]
    [InlineData(ChartKind.Pie)]
    [InlineData(ChartKind.Doughnut)]
    [InlineData(ChartKind.Scatter)]
    public void A_new_chart_is_saved_with_its_part_and_data_sheet_and_read_back(ChartKind kind)
    {
        var sample = Chart.Sample(kind);
        var package = WithChart(sample);
        var errors = PackageErrors(package);
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        var chart = OnlyChart(Load(package));
        Assert.Equal(kind, chart.Kind);
        Assert.Equal(sample.Title, chart.Title);
        Assert.Equal(sample.Series.Select(s => s.Name), chart.Series.Select(s => s.Name));
        Assert.Equal(sample.Series.SelectMany(s => s.Values), chart.Series.SelectMany(s => s.Values));
        if (kind != ChartKind.Scatter)
        {
            Assert.Equal(sample.Categories, chart.Categories);
        }

        Assert.Contains(sample.Series[0].Name, Sheet(package), StringComparison.Ordinal);
        Assert.Equal(package, Save(Load(package)));
    }

    [Fact]
    public void Editing_the_data_of_a_chart_from_a_file_rewrites_its_part_and_data_sheet_only()
    {
        var package = WithChart(Chart.Sample(ChartKind.Column));
        var loaded = Load(package);
        var editor = new DocumentEditor(loaded);
        var chart = OnlyChart(loaded);
        Select(editor);
        Assert.NotNull(editor.CurrentChart);
        editor.SetChart(chart.WithData(["Norte", "Sur", "Este", "Oeste"], [("Enero", ["1", "2,5", "3", "4"]), ("Febrero", ["5", "", "7", "8"])]) with { Title = "Por región" });

        var saved = Save(editor.Whole);
        var errors = PackageErrors(saved);
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        var edited = OnlyChart(Load(saved));
        Assert.Equal(["Enero", "Febrero"], edited.Categories);
        Assert.Equal(["Norte", "Sur", "Este", "Oeste"], edited.Series.Select(s => s.Name));
        Assert.Equal([1d, 5d], edited.Series[0].Values);
        Assert.Equal([2.5, null], edited.Series[1].Values);
        Assert.Equal("Por región", edited.Title);
        Assert.Contains("Oeste", Sheet(saved), StringComparison.Ordinal);

        // Solo cambian el documento (el texto del dibujo no), la parte del gráfico y su hoja de datos.
        var before = Entries(package);
        var after = Entries(saved);
        Assert.Equal(before.Keys.Order(), after.Keys.Order());
        var changed = after.Where(e => !e.Value.AsSpan().SequenceEqual(before[e.Key])).Select(e => e.Key).Order().ToList();
        Assert.All(changed, c => Assert.True(c == "word/document.xml" || c.StartsWith("word/charts/", StringComparison.Ordinal) || c.EndsWith(".xlsx", StringComparison.Ordinal), c));
        Assert.Contains(changed, c => c.StartsWith("word/charts/", StringComparison.Ordinal));
    }

    [Fact]
    public void A_series_added_to_an_xy_chart_from_a_file_keeps_its_points_without_a_line()
    {
        var loaded = Load(WithChart(Chart.Sample(ChartKind.Scatter)));
        var editor = new DocumentEditor(loaded);
        var chart = OnlyChart(loaded);
        Select(editor);
        editor.SetChart(chart.WithData(["A", "B", "C", "D"], [("1", ["1", "2", "3", "4"]), ("2", ["2", "3", "4", "5"])]));
        var saved = Save(editor.Whole);
        Assert.Empty(PackageErrors(saved));
        var part = Encoding.UTF8.GetString(Entries(saved).Single(e => e.Key.StartsWith("word/charts/chart", StringComparison.Ordinal)).Value);
        var added = System.Text.RegularExpressions.Regex.Matches(part, "<c:ser>.*?</c:ser>", System.Text.RegularExpressions.RegexOptions.Singleline)[3].Value;
        Assert.Contains("<a:noFill", added, StringComparison.Ordinal);
        Assert.DoesNotContain("srgbClr", added, StringComparison.Ordinal);
        Assert.DoesNotContain("schemeClr", added, StringComparison.Ordinal);
    }

    [Fact]
    public void Changing_the_kind_of_a_chart_from_a_file_redraws_it_as_the_new_kind()
    {
        var loaded = Load(WithChart(Chart.Sample(ChartKind.Column)));
        var editor = new DocumentEditor(loaded);
        Select(editor);
        editor.SetChart(editor.CurrentChart! with { Kind = ChartKind.Line, Stacked = false });
        var saved = Save(editor.Whole);
        Assert.Empty(PackageErrors(saved));
        Assert.Equal(ChartKind.Line, OnlyChart(Load(saved)).Kind);
    }

    [Fact]
    public void Numbers_are_read_with_a_point_or_a_decimal_comma()
    {
        Assert.Equal(2.5, Chart.Number("2,5"));
        Assert.Equal(1234.5, Chart.Number(" 1234.5 "));
        Assert.Null(Chart.Number("abc"));
        Assert.Null(Chart.Number(string.Empty));
    }
}
