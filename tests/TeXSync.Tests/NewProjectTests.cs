using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TeXSync.App;
using TeXSync.Formats.Docx;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>La pantalla de inicio, las plantillas y Proyecto nuevo.</summary>
public sealed partial class NewProjectTests
{
    public static TheoryData<string, string> AllTemplates => [.. Templates.All.Select(t => (t.Format, t.Name))];

    /// <summary>Cada plantilla da un archivo válido que, al volver a abrirlo, tiene el nombre del proyecto y lo mismo escrito.</summary>
    [Theory]
    [MemberData(nameof(AllTemplates))]
    public void A_template_becomes_a_valid_file(string format, string name) => Headless.Run(() =>
    {
        const string Title = "Costos & 50 % de avance";
        var template = Templates.For(format).Single(t => t.Name == name);
        using var stream = new MemoryStream();
        DocumentFile.Save(template.Create(Title), stream, "Proyecto" + format);

        var reopened = DocumentFile.Load(stream.ToArray(), "Proyecto" + format, null);
        if (format != DocumentFile.Latex)
        {
            Assert.Empty(format == DocumentFile.Word ? Packages.SchemaErrorList(stream.ToArray()) : PptxTests.Errors(stream.ToArray()));
        }

        if (!template.IsBlank)
        {
            // Una presentación guarda el texto en cuadros: convertida en artículo se lee seguido.
            var article = format == DocumentFile.PowerPoint ? DocumentFile.Converted(reopened) : reopened;
            Assert.Equal(Title, reopened.Info.Title);
            Assert.Contains(name == "Currículum" ? "Nombre del autor" : Title, string.Join('\n', article.Blocks.Select(b => b.PlainText)), StringComparison.Ordinal);
        }
    });

    /// <summary>El documento de otra persona sirve de plantilla: se conserva entero, y cada proyecto lleva sus datos donde haya marcas.</summary>
    [Fact]
    public void A_template_of_ones_own_fills_its_marks_and_can_be_renamed_and_removed() => Headless.Run(() =>
    {
        var before = MyTemplates.Folder;
        MyTemplates.Folder = Directory.CreateTempSubdirectory("texsync-").FullName;
        try
        {
            var theirs = DocxFile.New(PageSetup.Default, "es-MX") with
            {
                Info = new DocumentInfo("Formato 2024", "Profesor Ruiz"),
                Blocks = [new Paragraph("Title", [new TextRun("[Título]")]), new Paragraph(null, [new TextRun("Lo demás sigue igual.")])],
            };
            MyTemplates.Add(theirs, "Formato", DocumentFile.Word);
            Assert.False(MyTemplates.IsFree("formato") && OperatingSystem.IsWindows());
            Assert.False(MyTemplates.IsFree("a/b"));
            Assert.Equal("Formato 2", MyTemplates.Suggest("Formato"));

            MyTemplates.Rename("Formato", "Reporte de Ruiz");
            var mine = Assert.Single(Templates.For(DocumentFile.Word), t => t.IsMine);
            Assert.Equal("Reporte de Ruiz", mine.Name);
            Assert.DoesNotContain(Templates.For(DocumentFile.Latex), t => t.IsMine);
            var document = mine.Create("Hornos & <control>");
            Assert.Equal(["Hornos & <control>", "Lo demás sigue igual."], document.Blocks.Select(b => b.PlainText));
            Assert.Equal("Hornos & <control>", document.Info.Title);
            Assert.NotEqual("Profesor Ruiz", document.Info.Author);

            MyTemplates.Remove("Reporte de Ruiz");
            Assert.Empty(MyTemplates.All());
        }
        finally
        {
            Directory.Delete(MyTemplates.Folder, recursive: true);
            MyTemplates.Folder = before;
        }
    });

    /// <summary>Una de LaTeX lleva sus imágenes, y ninguna marca queda sin llenar.</summary>
    [Theory]
    [MemberData(nameof(AllTemplates))]
    public void Every_mark_is_filled_and_the_files_go_along(string format, string name) => Headless.Run(() =>
    {
        var folder = Directory.CreateTempSubdirectory("texsync-").FullName;
        try
        {
            var path = Path.Combine(folder, "a" + format);
            DocumentFile.Save(Templates.For(format).Single(t => t.Name == name).Create("Título"), path);
            var document = DocumentFile.Load(path);
            var text = document.PlainText + string.Join('\n', document.AllParagraphs().Select(p => document.ParagraphAt(p).PlainText));
            Assert.DoesNotContain("[Título]", text, StringComparison.Ordinal);
            Assert.DoesNotContain("[Autor]", text, StringComparison.Ordinal);
            Assert.DoesNotContain("[Fecha]", text, StringComparison.Ordinal);
            if (format == DocumentFile.Latex)
            {
                Assert.All(LatexImages().Matches(File.ReadAllText(path)), m => Assert.True(File.Exists(Path.Combine(folder, m.Groups[1].Value)), m.Value));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    [GeneratedRegex(@"\\includegraphics(?:\[[^\]]*\])?\{([^}]+)\}")]
    private static partial Regex LatexImages();

    [Fact]
    public void A_new_project_is_written_where_it_says_and_never_over_another_file() => Headless.Run(() =>
    {
        var folder = Directory.CreateTempSubdirectory("texsync-").FullName;
        try
        {
            List<string> created = [];
            var view = new NewProjectView { Folder = Path.Combine(folder, "TeXSync"), Created = created.Add };
            var window = new Window { Width = 1000, Height = 700, Content = view };
            window.Show();
            view.Start();
            Dispatcher.UIThread.RunJobs();

            view.NameBox.Text = "Práctica 1";
            Click(view.CreateButton);
            var path = Path.Combine(folder, "TeXSync", "Práctica 1.tsync");
            Assert.Equal([path], created);
            var before = File.ReadAllBytes(path);

            Click(view.CreateButton);
            Assert.Single(created);
            Assert.True(view.Problem.IsVisible);
            Assert.Equal(before, File.ReadAllBytes(path));

            // Un archivo suelto termina distinto que el proyecto, así que el nombre vuelve a estar libre; con una barra no saldría de la carpeta.
            Click(view.KindButton);
            Click(view.Formats.Children.OfType<RadioButton>().Single(b => Equals(b.Tag, DocumentFile.Latex)));
            Assert.True(view.CreateButton.IsEnabled);
            view.NameBox.Text = "../Práctica 1";
            Dispatcher.UIThread.RunJobs();
            Assert.False(view.CreateButton.IsEnabled);
            window.Close();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    [Fact]
    public void The_start_screen_gives_way_to_the_document_and_back() => Headless.Run(() =>
    {
        var window = new MainWindow();
        window.Show();
        window.ShowHome();
        Assert.True(window.Home.IsVisible);
        Assert.False(window.Main.IsVisible);
        Assert.False(window.Home.ReturnButton.IsVisible);

        Click(window.Home.WordStart);
        Assert.False(window.Home.IsVisible);
        Assert.True(window.Main.IsVisible);

        Click(window.HomeButton);
        Assert.True(window.Home.ReturnButton.IsVisible);
        Click(window.Home.ReturnButton);
        Assert.True(window.Main.IsVisible);
        window.Close();
    });

    /// <summary>Un paso más de letra conserva la diferencia entre un título y su texto, como en Word.</summary>
    [Fact]
    public void Growing_the_font_moves_each_text_from_its_own_size()
    {
        var document = DocxFile.New(PageSetup.Default, "es-ES") with
        {
            Blocks =
            [
                new Paragraph("Normal", [new TextRun("Grande", new RunFormat { Size = 28 })]),
                new Paragraph("Normal", [new TextRun("chico", new RunFormat { Size = 10.5 })]),
            ],
        };
        var grown = document.StepFontSize(new TextPosition(BlockPath.Top(0), 0), new TextPosition(BlockPath.Top(1), 5), larger: true);
        Assert.Equal([36, 11], grown.Blocks.Cast<Paragraph>().Select(p => p.Inlines.OfType<TextRun>().Single().Format.Size!.Value));
        Assert.Equal([80, 72, 7], [Editing.NextFontSize(72, true), Editing.NextFontSize(80, false), Editing.NextFontSize(8, false)]);
    }

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }
}
