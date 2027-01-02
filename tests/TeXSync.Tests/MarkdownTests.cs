using System.Text;
using TeXSync.App;
using TeXSync.Conversion;
using TeXSync.Formats.Markdown;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>Markdown y los demás formatos sin páginas (ADR-0053).</summary>
public sealed class MarkdownTests
{
    public MarkdownTests() => Headless.Start();

    private static Clipping Read(string markdown) => MarkdownFile.Read(markdown);

    private static string Again(string markdown) => MarkdownFile.Write(Read(markdown), "figuras").Text;

    private static Paragraph Only(string markdown) => Assert.IsType<Paragraph>(Assert.Single(Read(markdown).Blocks));

    /// <summary>Lo que se lee y se vuelve a escribir queda igual.</summary>
    [Theory]
    [InlineData("# Uno\n\n## Dos\n\nTexto con **negrita**, *cursiva*, ***las dos***, ~~tachado~~ y `código`.\n")]
    [InlineData("- a\n  - b\n    - c\n- d\n")]
    [InlineData("3. tres\n4. cuatro\n   - dentro\n5. cinco\n")]
    [InlineData("> Una cita.\n")]
    [InlineData("```\nfor (;;) { *p++; }\n\n  fin\n```\n")]
    [InlineData("| a | b |\n| --- | --- |\n| 1 \\| 2 | x<br>y |\n")]
    [InlineData("Un [vínculo](https://example.org/a_b) y <https://example.org>.\n")]
    [InlineData("Con nota[^1] al pie.\n\n[^1]: Lo que dice.\n")]
    [InlineData("Sea $x^2$ el área.\n\n$$\\int_0^1 x\\,dx$$\n")]
    [InlineData("Cuesta \\$5 y \\*no\\* es cursiva, ni \\[Título] un vínculo, pero nombre_de_archivo sí.\n")]
    [InlineData("1\\. No es una lista\n\n\\# Ni esto un título\n")]
    [InlineData("Una línea\\\ny otra.\n")]
    public void What_is_read_is_written_the_same(string markdown) => Assert.Equal(markdown, Again(markdown));

    [Theory]
    [InlineData("Título\n===", "Heading1", "Título")]
    [InlineData("Título\n---", "Heading2", "Título")]
    [InlineData("### Con cierre ###", "Heading3", "Con cierre")]
    [InlineData("#sin espacio", null, "#sin espacio")]
    [InlineData("---\ntitle: x\n---\n\nHola", null, "Hola")]
    [InlineData("una\nlínea", null, "una línea")]
    [InlineData("2 * 3 * 4 y snake_case_aquí", null, "2 * 3 * 4 y snake_case_aquí")]
    [InlineData("Vale $5 o $10", null, "Vale $5 o $10")]
    [InlineData("**sin cerrar", null, "**sin cerrar")]
    [InlineData("\\[Nombre\\]", null, "[Nombre]")]
    [InlineData("[ ] y [x] sueltos", null, "[ ] y [x] sueltos")]
    public void A_paragraph_is_read_as_people_expect(string markdown, string? style, string text)
    {
        var paragraph = Only(markdown);

        Assert.Equal(style, paragraph.StyleId);
        Assert.Equal(text, paragraph.PlainText);
    }

    [Fact]
    public void Formulas_are_read_in_every_usual_way()
    {
        Assert.Equal("x^2", Assert.Single(Only("\\(x^2\\)").Inlines.OfType<Equation>()).Latex);
        Assert.True(Assert.Single(Only("\\[x^2\\]").Inlines.OfType<Equation>()).Display);
        Assert.Equal("a\nb", Assert.Single(Only("$$\na\nb\n$$").Inlines.OfType<Equation>()).Latex);
    }

    /// <summary>Un archivo hecho a propósito no agota la pila ni tarda una eternidad.</summary>
    [Theory]
    [InlineData("> ", 20000)]
    [InlineData("- ", 3000)]
    [InlineData("*a ", 20000)]
    [InlineData("**a _b ", 8000)]
    [InlineData("[", 20000)]
    [InlineData("[a](", 5000)]
    [InlineData("$a", 20000)]
    [InlineData("`a``", 5000)]
    [InlineData("<", 20000)]
    [InlineData("&a", 20000)]
    public void A_hostile_file_is_read_in_a_moment(string piece, int times)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        _ = Read(string.Concat(Enumerable.Repeat(piece, times)));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{watch.Elapsed}");
    }

    [Fact]
    public void A_picture_is_only_taken_from_the_folder_of_the_file()
    {
        var folder = Directory.CreateTempSubdirectory("texsync-").FullName;
        try
        {
            var inside = Directory.CreateDirectory(Path.Combine(folder, "notas")).FullName;
            File.WriteAllBytes(Path.Combine(inside, "a b.png"), Convert.FromBase64String(Dot));
            File.WriteAllBytes(Path.Combine(folder, "fuera.png"), Convert.FromBase64String(Dot));
            var path = Path.Combine(inside, "x.md");
            File.WriteAllText(path, $"![uno](a%20b.png) ![dos](../fuera.png) ![tres](https://example.org/x.png) ![cuatro]({folder}/fuera.png)");

            var inlines = DocumentFile.Load(path).Blocks.OfType<Paragraph>().First().Inlines;

            Assert.Single(inlines.OfType<Image>());
            Assert.Contains("dos tres cuatro", string.Concat(inlines.Select(i => i.PlainText)), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private const string Dot = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";

    [Fact]
    public void Exporting_to_Markdown_leaves_the_pictures_beside_it()
    {
        var folder = Directory.CreateTempSubdirectory("texsync-").FullName;
        try
        {
            var path = Path.Combine(folder, "informe.md");
            var notices = DocumentFile.Save(DocumentFile.Load(Fidelity.CorpusGenerator.Features(), "features.docx", null), path);

            Assert.Contains("el comentario no pasó", notices);
            Assert.Contains("](informe_imagenes/imagen1.png)", File.ReadAllText(path), StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(folder, "informe_imagenes", "imagen1.png")));
            Assert.Contains(DocumentFile.Load(path).AllParagraphs().ToList(), _ => true);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Theory]
    [InlineData("a.md", "# Hola\n\n- uno\n")]
    [InlineData("a.html", "<h1>Hola</h1><ul><li>uno</li></ul>")]
    [InlineData("a.rtf", "{\\rtf1\\ansi Hola\\par uno\\par}")]
    [InlineData("a.txt", "Hola\nuno\n")]
    public void A_light_file_opens_as_a_new_Word_document(string name, string content)
    {
        var document = DocumentFile.Load(Encoding.UTF8.GetBytes(content), name, null);

        Assert.True(DocumentFile.OpensAsNew(name));
        Assert.Equal(["Hola", "uno"], document.Blocks.Select(b => b.PlainText).Where(t => t.Length > 0));
        Assert.Empty(Packages.SchemaErrorList(Packages.Save(document)));
    }

    [Fact]
    public void Old_text_keeps_its_accents_and_a_false_RTF_is_refused()
    {
        Assert.Equal("Año", DocumentFile.Load([0x41, 0xF1, 0x6F], "a.txt", null).Blocks[0].PlainText);
        Assert.Throws<InvalidDataException>(() => DocumentFile.Load("hola"u8.ToArray(), "a.rtf", null));
    }

    [Fact]
    public void A_web_page_keeps_links_notes_and_boxes()
    {
        var document = DocumentFile.Load(Fidelity.CorpusGenerator.Features(), "features.docx", null);

        var html = Encoding.UTF8.GetString(Converter.Convert(document, FileFormat.Html, new ConversionDefaults(PageSetup.Default, "es-MX")).Content);
        var again = DocumentFile.Load(Encoding.UTF8.GetBytes(html), "a.html", null);

        Assert.Contains("Nota al pie de prueba.", html, StringComparison.Ordinal);
        Assert.Contains(again.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines), i => i.Wrapper is { Kind: Wrapper.Link, Target: "https://example.org/texsync" });
        Assert.DoesNotContain("javascript", Encoding.UTF8.GetString(Packages.Save(DocumentFile.Load("<a href=\"javascript:x\">y</a>"u8.ToArray(), "a.html", null))), StringComparison.Ordinal);
    }
}
