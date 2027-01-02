using System.Reflection;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Html;
using TeXSync.Formats.Latex;
using TeXSync.Formats.Bibliography;
using TeXSync.Formats.Pdf;
using TeXSync.Formats.Pptx;
using TeXSync.Formats.Rtf;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Las fronteras entre módulos se comprueban aquí, no solo en la documentación (AGENTS.md, sección 2).</summary>
public sealed class ArchitectureTests
{
    [Fact]
    public void Model_depends_on_no_other_TeXSync_module_and_no_package()
    {
        Assert.Empty(References(typeof(Document).Assembly));
    }

    [Fact]
    public void Spelling_depends_on_no_other_TeXSync_module_and_no_package()
    {
        // Ni siquiera del modelo: comprueba palabras sueltas, y la vista le pasa el texto.
        Assert.Empty(References(typeof(TeXSync.Spelling.SpellChecker).Assembly));
    }

    [Fact]
    public void Docx_format_depends_only_on_the_model_the_shared_OpenXml_module_and_the_SDK()
    {
        var references = References(typeof(DocxFile).Assembly);

        Assert.Contains("TeXSync.Model", references);
        Assert.All(references, name => Assert.True(
            name is "TeXSync.Model" or "TeXSync.Formats.OpenXml" || IsOpenXml(name),
            $"TeXSync.Formats.Docx no puede depender de {name}."));
    }

    [Fact]
    public void Pptx_format_depends_only_on_the_model_the_shared_OpenXml_module_and_the_SDK()
    {
        var references = References(typeof(PptxFile).Assembly);

        Assert.Contains("TeXSync.Model", references);
        Assert.All(references, name => Assert.True(
            name is "TeXSync.Model" or "TeXSync.Formats.OpenXml" || IsOpenXml(name),
            $"TeXSync.Formats.Pptx no puede depender de {name}."));
    }

    [Fact]
    public void Shared_OpenXml_module_depends_on_no_format()
    {
        var references = References(typeof(PackageIndex).Assembly);

        Assert.Contains("TeXSync.Model", references);
        Assert.All(references, name => Assert.True(
            name == "TeXSync.Model" || IsOpenXml(name),
            $"TeXSync.Formats.OpenXml no puede depender de {name}: lo comparten los formatos de Office."));
    }

    [Fact]
    public void Html_format_depends_only_on_the_model()
    {
        Assert.Equal(["TeXSync.Model"], References(typeof(HtmlClipboard).Assembly));
    }

    [Fact]
    public void Markdown_format_depends_only_on_the_model()
    {
        Assert.Equal(["TeXSync.Model"], References(typeof(TeXSync.Formats.Markdown.MarkdownFile).Assembly));
    }

    [Fact]
    public void Bibliography_format_depends_only_on_the_model()
    {
        Assert.Equal(["TeXSync.Model"], References(typeof(RisFile).Assembly));
    }

    [Fact]
    public void Rtf_format_depends_only_on_the_model()
    {
        Assert.Equal(["TeXSync.Model"], References(typeof(RtfClipboard).Assembly));
    }

    [Fact]
    public void Latex_format_depends_only_on_the_model()
    {
        Assert.Equal(["TeXSync.Model"], References(typeof(LatexFile).Assembly));
    }

    [Fact]
    public void Pdf_format_depends_only_on_the_model_and_PDFium()
    {
        Assert.Equal(["TeXSync.Model", "TeXSync.Pdfium"], References(typeof(PdfImport).Assembly));
    }

    [Fact]
    public void Pdfium_depends_on_no_other_TeXSync_module()
    {
        Assert.Empty(References(typeof(TeXSync.Pdfium.PdfFile).Assembly));
    }

    [Fact]
    public void Rendering_depends_only_on_the_model_Avalonia_and_the_formula_engine()
    {
        var references = References(typeof(DocumentView).Assembly);

        Assert.Contains("TeXSync.Model", references);
        Assert.All(references, name => Assert.True(
            name is "TeXSync.Model" or "TeXSync.Pdfium" or "Avalonia" or "RaTeX" or "RaTeX.Avalonia" or "SkiaSharp" || name.StartsWith("Avalonia.", StringComparison.Ordinal),
            $"TeXSync.Rendering no puede depender de {name}: dibuja solo a partir del modelo."));
    }

    [Fact]
    public void Formats_and_rendering_know_nothing_of_the_conversion_engine()
    {
        // El motor conoce los formatos y el dibujo; nadie más que la app y las herramientas lo conoce a él (ADR-0052).
        Assert.All(References(typeof(TeXSync.Conversion.Converter).Assembly), name => Assert.True(
            name is "TeXSync.Model" or "TeXSync.Rendering" || name.StartsWith("TeXSync.Formats.", StringComparison.Ordinal) || name.StartsWith("Avalonia", StringComparison.Ordinal),
            $"TeXSync.Conversion no puede depender de {name}."));
        Assert.All(
            [typeof(DocxFile), typeof(PptxFile), typeof(LatexFile), typeof(PdfImport), typeof(HtmlClipboard), typeof(RtfClipboard), typeof(DocumentView)],
            type => Assert.DoesNotContain("TeXSync.Conversion", References(type.Assembly)));
    }

    [Fact]
    public void Distribution_and_Tex_know_nothing_of_documents()
    {
        // El instalador los lleva dentro: solo lo que hace falta para poner TeXSync y LaTeX en un equipo.
        Assert.Empty(References(typeof(TeXSync.Distribution.Installation).Assembly));
        Assert.All(References(typeof(TeXSync.Tex.TexEngine).Assembly), name => Assert.Equal("TeXSync.Distribution", name));
    }

    private static bool IsOpenXml(string name) =>
        name == "DocumentFormat.OpenXml" || name.StartsWith("DocumentFormat.OpenXml.", StringComparison.Ordinal);

    /// <summary>Ensamblados referenciados que no son de la BCL de .NET.</summary>
    private static List<string> References(Assembly assembly) =>
        [.. assembly.GetReferencedAssemblies().Select(a => a.Name!).Where(n => !IsFramework(n)).Order()];

    private static bool IsFramework(string name) =>
        name is "netstandard" or "mscorlib" || name.StartsWith("System", StringComparison.Ordinal) || name.StartsWith("Microsoft.", StringComparison.Ordinal);
}
