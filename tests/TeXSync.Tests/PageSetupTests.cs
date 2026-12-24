using Avalonia;
using TeXSync.Fidelity;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Márgenes, orientación y tamaño de página por sección, como en Disposición › Configurar página.</summary>
public sealed class PageSetupTests
{
    private static readonly byte[] Original = CorpusGenerator.Sections();

    public PageSetupTests() => Headless.Start();

    private static TextPosition At(int block) => new(BlockPath.Top(block), 0);

    [Fact]
    public void Changing_the_first_section_saves_its_break_and_leaves_the_last_one_intact()
    {
        var document = Load(Original);
        var edited = document.SetPage(At(0), At(0), p => p.WithOrientation(PageOrientation.Landscape) with
        {
            Margins = p.Margins with { Left = Length.FromInches(2) },
        });

        Assert.Same(document.Page, edited.Page);
        var bytes = Save(edited);
        Assert.Equal(0, SchemaErrors(bytes));

        var reloaded = Load(bytes);
        var page = ((Paragraph)reloaded.Blocks[1]).Section!.Page!;
        Assert.Equal(PageOrientation.Landscape, page.Orientation);
        Assert.Equal(Length.FromInches(11), page.Width);
        Assert.Equal(Length.FromInches(2), page.Margins.Left);
        Assert.NotNull(((Paragraph)reloaded.Blocks[1]).Section!.Headers.Header);
        Assert.Equal(PageOrientation.Landscape, reloaded.Page!.Orientation);
        Assert.Equal(PageLayout.Paginate(reloaded)[0].Size, new Size(1056, 816));
    }

    [Fact]
    public void Changing_the_last_section_rewrites_only_the_final_break()
    {
        var document = Load(Original);
        var edited = document.SetPage(At(2), At(2), p => p.WithPaper(Length.FromMillimeters(210), Length.FromMillimeters(297)));

        Assert.Same(document.Blocks[1], edited.Blocks[1]);
        var reloaded = Load(Save(edited));
        Assert.Equal(PageOrientation.Landscape, reloaded.Page!.Orientation);
        Assert.Equal(297, reloaded.Page.Width.Inches * 25.4, 0.1);
        Assert.Equal(210, reloaded.Page.Height.Inches * 25.4, 0.1);
        Assert.Equal(PageOrientation.Portrait, ((Paragraph)reloaded.Blocks[1]).Section!.Page!.Orientation);
    }

    [Fact]
    public void A_selection_across_the_break_changes_both_sections()
    {
        var edited = Load(Original).SetPage(At(0), At(2), p => p with { Margins = p.Margins with { Top = Length.FromInches(0.5) } });

        Assert.Equal(Length.FromInches(0.5), ((Paragraph)edited.Blocks[1]).Section!.Page!.Margins.Top);
        Assert.Equal(Length.FromInches(0.5), edited.Page!.Margins.Top);
    }

    [Fact]
    public void Turning_the_page_swaps_its_sides_and_rotates_the_margins()
    {
        var portrait = PageSetup.Default with
        {
            Margins = PageSetup.Default.Margins with { Top = Length.FromInches(1), Left = Length.FromInches(1.25) },
        };

        var landscape = portrait.WithOrientation(PageOrientation.Landscape);

        Assert.Equal((portrait.Height, portrait.Width), (landscape.Width, landscape.Height));
        Assert.Equal(Length.FromInches(1.25), landscape.Margins.Top);
        Assert.Equal(portrait, landscape.WithOrientation(PageOrientation.Portrait));
    }
}
