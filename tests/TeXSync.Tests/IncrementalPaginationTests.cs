using System.Text;
using TeXSync.Fidelity;
using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Al editar solo se rehacen las páginas que cambian, y quedan como si se hubiera paginado todo.</summary>
public sealed class IncrementalPaginationTests
{
    public IncrementalPaginationTests() => Headless.Start();

    private static string Thesis()
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "TeXSync.slnx")))
        {
            folder = Path.GetDirectoryName(folder)!;
        }

        return Path.Combine(folder, "tests", "paginacion", "tesis.docx");
    }

    private static Document Open(string name) => DocxFile.Load(new MemoryStream(name switch
    {
        "tesis" => File.ReadAllBytes(Thesis()),
        "features" => CorpusGenerator.Features(),
        "sections" => CorpusGenerator.Sections(),
        "equations" => CorpusGenerator.Equations(),
        "lists" => CorpusGenerator.Lists(),
        "shapes" => CorpusGenerator.Shapes(),
        _ => CorpusGenerator.LongDocument(12),
    }));

    /// <summary>Todo lo que se ve en unas páginas, con sus sitios.</summary>
    private static string[] Describe(IEnumerable<LaidOutPage> pages) => [.. pages.Select(page =>
    {
        var text = new StringBuilder().Append(page.Number).Append('|').Append(page.Section).Append('|').Append(page.Size).Append(page.Content).Append(page.Swapped).AppendLine();
        foreach (var item in page.Backdrop.Concat(page.Header.Items).Concat(page.Footer.Items).Concat(page.Items))
        {
            text.Append(item.GetType().Name).Append(' ').AppendJoin('.', item.Path).Append(' ').Append(item.Bounds);
            if (item is TextPrimitive line)
            {
                text.Append(' ').Append(line.Origin).Append(' ').AppendJoin(string.Empty, line.Line.TextRuns.Select(r => r.Text.ToString()));
            }

            text.AppendLine();
        }

        return text.ToString();
    })];

    [Theory]
    [InlineData("tesis", 1)]
    [InlineData("tesis", 2)]
    [InlineData("tesis", 3)]
    [InlineData("features", 1)]
    [InlineData("features", 2)]
    [InlineData("sections", 1)]
    [InlineData("sections", 2)]
    [InlineData("equations", 1)]
    [InlineData("lists", 1)]
    [InlineData("lists", 2)]
    [InlineData("shapes", 1)]
    [InlineData("shapes", 2)]
    [InlineData("long", 1)]
    [InlineData("long", 2)]
    [InlineData("long", 3)]
    public void Editing_leaves_the_pages_as_paginating_everything_again(string name, int seed)
    {
        var random = new Random(seed);
        var editor = new DocumentEditor(Open(name));
        for (var step = 0; step < 60; step++)
        {
            var action = random.Next(18);
            if (random.Next(3) == 0)
            {
                var page = random.Next(editor.Pages.Length);
                var size = editor.Pages[page].Size;
                editor.Press(page, new Avalonia.Point(random.NextDouble() * size.Width, random.NextDouble() * size.Height), extend: random.Next(4) == 0);
                editor.Release();
            }

            switch (action)
            {
                case 0 or 1: editor.Enter(); break;
                case 2 or 3: editor.Backspace(); break;
                case 4: editor.Undo(); break;
                case 5: editor.Redo(); break;
                case 6: editor.ToggleList(numbered: true); break;
                case 7: editor.InsertTable(3, 2); break;
                case 8: editor.InsertNote(atEnd: false); editor.Type("nota"); editor.CloseNote(); break;
                case 9: editor.PageBreak(); break;
                case 10: editor.Type(string.Concat(Enumerable.Repeat("unas palabras más para ocupar varias líneas ", 12))); break;
                case 11: editor.SectionBreak(random.Next(2) == 0 ? SectionStart.NextPage : SectionStart.Continuous); break;
                case 12: editor.SetStyle("Heading1"); break;
                default: editor.Type("a"); break;
            }

            var whole = Describe(PageLayout.Paginate(editor.Whole));
            var pages = Describe(editor.Pages);
            Assert.True(whole.SequenceEqual(pages), $"{name}, paso {step}, acción {action}: difiere la página {whole.Zip(pages).TakeWhile(p => p.First == p.Second).Count() + 1} de {whole.Length} ({pages.Length})");
        }
    }

    [Fact]
    public void A_letter_only_changes_its_page()
    {
        var editor = new DocumentEditor(Open("long"));
        var before = editor.Pages;
        editor.Type("a");
        Assert.Equal(before.Length, editor.Pages.Length);
        Assert.NotSame(before[0], editor.Pages[0]);
        Assert.All(Enumerable.Range(2, before.Length - 2), i => Assert.Same(before[i], editor.Pages[i]));
    }
}
