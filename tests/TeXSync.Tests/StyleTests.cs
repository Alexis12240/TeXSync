using System.Collections.Immutable;
using TeXSync.Fidelity;
using TeXSync.Model;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Galería de estilos y cambio del estilo de párrafo.</summary>
public sealed class StyleTests
{
    private static readonly byte[] Features = CorpusGenerator.Features();

    [Fact]
    public void The_gallery_offers_the_normal_style_title_and_headings()
    {
        var gallery = Load(Features).Styles.Gallery().Select(s => s.Id).ToList();

        Assert.Contains("Title", gallery);
        Assert.Contains("Heading1", gallery);
        Assert.Equal(gallery.Distinct().Count(), gallery.Count);
    }

    /// <summary>Las plantillas dan la misma prioridad a los títulos y al encabezado: la cinta empezaba por el pie de página.</summary>
    [Fact]
    public void Headings_come_first_among_styles_of_the_same_priority()
    {
        var styles = Load(Features).Styles;
        var tied = styles with { Paragraphs = styles.Paragraphs.ToImmutableDictionary(p => p.Key, p => p.Value with { Quick = true, Priority = 9 }) };
        var levels = tied.Gallery().Select(s => s.HeadingLevel ?? int.MaxValue).ToList();

        Assert.Equal(levels.Order(), levels);
    }

    [Fact]
    public void Changing_a_paragraph_style_rewrites_only_its_pStyle()
    {
        var document = Load(Features);
        var at = new TextPosition(BlockPath.Top(2), 3);

        var bytes = Save(document.SetStyle(at, at, "Heading1"));

        Assert.Equal(0, SchemaErrors(bytes));
        var reloaded = Load(bytes);
        Assert.Equal("Heading1", ((Paragraph)reloaded.Blocks[2]).StyleId);
        Assert.Equal(document.Blocks[2].PlainText, reloaded.Blocks[2].PlainText);
        Assert.Equal(((Paragraph)document.Blocks[1]).StyleId, ((Paragraph)reloaded.Blocks[1]).StyleId);
    }
}
