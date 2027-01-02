using System.Text;
using Avalonia.Threading;
using TeXSync.App;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>Insertar leyenda: su sitio, su número y cómo queda en Word y en LaTeX.</summary>
public sealed class CaptionTests
{
    public CaptionTests() => Headless.Start();

    private static Document Word(params Block[] blocks) => DocxFile.New(PageSetup.ForRegion("MX"), "es-MX") with { Blocks = [.. blocks] };

    private static Paragraph Text(string text) => new(null, [new TextRun(text)]);

    [Fact]
    public void Captions_are_counted_and_the_ones_after_change_with_their_references()
    {
        var document = Word(Text("a"), Text("b"), Text("c"));
        (document, _) = document.InsertCaption(BlockPath.Top(2), "Figura", "Última", above: false);
        var choice = document.ReferenceChoices().Single(c => c.Kind == "Figura");
        (document, _) = document.InsertCrossReference(new TextPosition(BlockPath.Top(1), 1), choice, ReferenceShows.Text);
        Assert.Equal("bFigura 1", document.Blocks[1].PlainText);

        Assert.Equal(1, document.NextCaption(0, "Figura"));
        (document, var after) = document.InsertCaption(BlockPath.Top(0), "Figura", "Primera", above: false);
        Assert.Equal(["a", "Figura 1: Primera", "bFigura 2", "c", "Figura 2: Última"], document.Blocks.Take(5).Select(b => b.PlainText));
        Assert.Equal(new TextPosition(BlockPath.Top(1), "Figura 1: Primera".Length), after);

        // Otra clase lleva su cuenta.
        (document, _) = document.InsertCaption(BlockPath.Top(3), "Tabla", "", above: true);
        Assert.Equal("Tabla 1", document.Blocks[3].PlainText);
    }

    [Fact]
    public void A_caption_goes_to_Word_and_LaTeX_as_a_caption()
    {
        var table = Packages.Load(Packages.Save(Word(Text("x")).InsertTable(new TextPosition(BlockPath.Top(0), 1), 2, 2, Length.FromPoints(400)).Document));
        var at = table.Blocks.ToList().FindIndex(b => b is Table);
        var (document, _) = table.InsertCaption(new BlockPath([at, 1, 0, 0]), "Tabla", "Medidas", above: true);
        Assert.Equal("Tabla 1: Medidas", document.Blocks[at].PlainText);
        var saved = Packages.Save(document);
        Assert.Empty(Packages.SchemaErrorList(saved));
        var xml = Packages.DocumentXml(saved);
        Assert.Contains("SEQ Tabla", xml, StringComparison.Ordinal);
        Assert.Contains("<w:keepNext", xml, StringComparison.Ordinal);
        Assert.Equal("caption", Packages.Load(saved).Styles.Resolve(((Paragraph)Packages.Load(saved).Blocks[at]).StyleId).Name);
        Assert.Contains("\\captionof{table}{Medidas}", LatexFile.Export(document with { Source = null }).Tex, StringComparison.Ordinal);
    }

    [Fact]
    public void A_document_without_the_style_gets_it_once()
    {
        var document = Word(Text("a"));
        document = document with { Styles = document.Styles with { Paragraphs = document.Styles.Paragraphs.Remove("Caption") } };
        (document, _) = document.InsertCaption(BlockPath.Top(0), "Figura", "Una", above: false);
        (document, _) = document.InsertCaption(BlockPath.Top(1), "Figura", "Dos", above: false);
        Assert.Single(document.Styles.Paragraphs.Values, s => s.Name == "caption");
    }

    [Theory]
    [InlineData("\\begin{figure}\n  \\centering\n  \\includegraphics{a|}\n\\end{figure}", false, false, "\\begin{figure}\n  \\centering\n  \\includegraphics{a}\n  \\caption{Montaje al 5\\%}\n  \\label{fig:montaje-5}\n\\end{figure}")]
    [InlineData("\\begin{table}[ht]\n  \\centering\n  \\begin{tabular}{l}|a\\end{tabular}\n\\end{table}", true, true, "\\begin{table}[ht]\n  \\centering\n  \\caption{Montaje al 5\\%}\n  \\label{tab:montaje-5}\n  \\begin{tabular}{l}a\\end{tabular}\n\\end{table}")]
    [InlineData("Uno.\n\n\\includegraphics{a|}\n\nDos.", false, false, "Uno.\n\n\\includegraphics{a}\n\\captionof{figure}{Montaje al 5\\%}\\label{fig:montaje-5}\n\nDos.")]
    [InlineData("Uno.\n\n\\begin{tabular}{l}\na|\n\n\\end{tabular}\n\nDos.", true, true, "Uno.\n\n\\captionof{table}{Montaje al 5\\%}\\label{tab:montaje-5}\n\\begin{tabular}{l}\na\n\n\\end{tabular}\n\nDos.")]
    public void In_code_it_goes_inside_its_figure_or_table(string marked, bool table, bool above, string expected)
    {
        var at = marked.IndexOf('|', StringComparison.Ordinal);
        var code = marked.Remove(at, 1);
        Assert.Equal(table, LatexCaptions.IsTable(code, at));
        var caption = LatexCaptions.For(code, at, table, "Montaje al 5%", above)!;
        Assert.Equal(expected, code.Insert(caption.Start, caption.Text));
        Assert.Equal(marked.Contains("{figure}", StringComparison.Ordinal) || marked.Contains("{table}", StringComparison.Ordinal) ? null : "caption", caption.Package);
    }

    [Fact]
    public void A_figure_with_a_caption_does_not_get_another() =>
        Assert.Null(LatexCaptions.For("\\begin{figure}\n\\includegraphics{a}\n\\caption{b}\n\\end{figure}", 20, false, "c", false));

    [Fact]
    public void The_code_gets_the_caption_and_its_package() => Headless.Run(() =>
    {
        const string Source = "\\documentclass{article}\n\\usepackage{graphicx}\n\\begin{document}\nTexto.\n\\end{document}\n";
        var window = new MainWindow();
        window.Show();
        window.Show(LatexFile.Load(Encoding.UTF8.GetBytes(Source)), null, "Prueba.tex");
        Dispatcher.UIThread.RunJobs();
        window.WriteCodeCaption(Source.IndexOf("Texto", StringComparison.Ordinal), new CaptionChoice("Figura", "Uno", Above: false));
        Assert.Contains("\\usepackage{graphicx}\n\\usepackage{caption}\n", window.CodePane.Text, StringComparison.Ordinal);
        Assert.Contains("Texto.\n\\captionof{figure}{Uno}\\label{fig:1}\n", window.CodePane.Text, StringComparison.Ordinal);
        Assert.Contains(window.Pages.Document!.Blocks, b => b.PlainText.EndsWith("1: Uno", StringComparison.Ordinal));
        window.CloseWithoutAsking();
    });

    [Fact]
    public void The_dialog_proposes_the_usual_place() => Headless.Run(() =>
    {
        var dialog = new CaptionDialog(["Figura", "Tabla"], "Tabla", (_, above) => above ? "2" : "3");
        Assert.Equal(new CaptionChoice("Tabla", string.Empty, Above: true), dialog.Choice);
    });
}
