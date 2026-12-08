using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>División automática con guiones: sílabas del español, corte de líneas y ajuste del documento.</summary>
public sealed class HyphenationTests
{
    private const string Text =
        "La constitución extraordinaria establece procedimientos administrativos complementarios para " +
        "garantizar la participación ciudadana en las deliberaciones parlamentarias correspondientes.";

    public HyphenationTests() => Headless.Start();

    [Theory]
    [InlineData("extraordinario", "ex-traor-di-na-rio")]
    [InlineData("constitución", "cons-ti-tu-ción")]
    [InlineData("guitarra", "gui-ta-rra")]
    [InlineData("pingüino", "pin-güi-no")]
    [InlineData("leer", "leer")]
    [InlineData("compraventa", "com-pra-ven-ta")]
    [InlineData("abstracto", "abs-trac-to")]
    [InlineData("instante", "ins-tan-te")]
    [InlineData("muchacho", "mu-cha-cho")]
    [InlineData("caballero", "ca-ba-lle-ro")]
    [InlineData("poesía", "poe-sía")]
    [InlineData("ahumado", "ahu-ma-do")]
    [InlineData("Ayuntamiento", "Ayun-ta-mien-to")]
    public void Spanish_words_split_at_their_syllables(string word, string expected)
    {
        var points = Hyphenator.Points(word, "es-ES");
        var parts = new List<string>();
        var previous = 0;
        foreach (var point in points.Append(word.Length))
        {
            parts.Add(word[previous..point]);
            previous = point;
        }

        Assert.Equal(expected, string.Join('-', parts));
    }

    [Theory]
    [InlineData("hyphenation", "en-US", "hy-phen-ation")]
    [InlineData("computer", "en-US", "com-puter")]
    [InlineData("table", "en-US", "ta-ble")]
    [InlineData("present", "en-US", "present")]
    [InlineData("Silbentrennung", "de-DE", "Sil-ben-tren-nung")]
    [InlineData("ortografia", "it-IT", "or-to-gra-fia")]
    [InlineData("computador", "pt-BR", "com-pu-ta-dor")]
    [InlineData("typographie", "fr-FR", "ty-po-gra-phie")]
    public void Other_languages_split_with_the_tex_patterns(string word, string language, string expected)
    {
        Assert.Equal(expected, Split(word, language));
    }

    [Fact]
    public void Unknown_languages_are_not_split()
    {
        Assert.Empty(Hyphenator.Points("extraordinario", null));
        Assert.Empty(Hyphenator.Points("pokemon", "ja-JP"));
    }

    private static string Split(string word, string language)
    {
        var parts = new List<string>();
        var previous = 0;
        foreach (var point in Hyphenator.Points(word, language).Append(word.Length))
        {
            parts.Add(word[previous..point]);
            previous = point;
        }

        return string.Join('-', parts);
    }

    private static Document Spanish(bool automatic, ParagraphAlignment alignment = ParagraphAlignment.Justify, ParagraphFormat? format = null) =>
        new([new Paragraph(null, [new TextRun(Text)]) { Alignment = alignment, Format = (format ?? ParagraphFormat.None) with { RightIndent = 300 } }])
        {
            Styles = StyleSheet.Empty with { DefaultParagraph = ParagraphStyle.Default with { Language = "es-ES" } },
            Hyphenation = Hyphenation.Off with { Automatic = automatic },
        };

    private static (List<TextPrimitive> Lines, List<LabelPrimitive> Hyphens) Lay(Document document)
    {
        var page = PageLayout.Paginate(document)[0];
        return ([.. page.Items.OfType<TextPrimitive>()], [.. page.Items.OfType<LabelPrimitive>()]);
    }

    [Fact]
    public void Lines_end_with_a_hyphen_and_keep_every_character_in_order()
    {
        var (plain, none) = Lay(Spanish(automatic: false));
        var (lines, hyphens) = Lay(Spanish(automatic: true));

        Assert.Empty(none);
        Assert.NotEmpty(hyphens);
        Assert.True(lines.Count <= plain.Count);

        // Las líneas se suceden sin huecos ni solapes, y una dividida acaba a media palabra.
        Assert.Equal(0, lines[0].First);
        for (var i = 1; i < lines.Count; i++)
        {
            Assert.Equal(lines[i - 1].Last, lines[i].First);
        }

        Assert.Equal(Text.Length, lines[^1].Last);
        var divided = lines.Where(l => char.IsLetter(Text[l.Last - 1]) && l.Last < Text.Length && char.IsLetter(Text[l.Last])).ToList();
        Assert.Equal(hyphens.Count, divided.Count);

        // Justificado, el guion llega al margen derecho como el final de las demás líneas.
        var right = lines[0].Box.Right - (300 * 96 / 72.0); // Menos la sangría derecha de 300 pt.
        Assert.All(hyphens, h => Assert.Equal(right, h.Box.Right, 1.5));
    }

    [Fact]
    public void Paragraphs_that_suppress_hyphenation_and_unknown_languages_are_not_split()
    {
        Assert.Empty(Lay(Spanish(true, format: ParagraphFormat.None with { SuppressHyphenation = true })).Hyphens);
        var english = Spanish(true) with { Styles = StyleSheet.Empty with { DefaultParagraph = ParagraphStyle.Default with { Language = "ja-JP" } } };
        Assert.Empty(Lay(english).Hyphens);
    }

    [Fact]
    public void Clicking_after_a_divided_line_stays_on_it()
    {
        var (lines, hyphens) = Lay(Spanish(automatic: true, ParagraphAlignment.Justify));
        var divided = lines.First(l => l.Last < Text.Length && char.IsLetter(Text[l.Last - 1]) && char.IsLetter(Text[l.Last]));
        Assert.Equal(divided.Last, divided.OffsetAt(divided.Bounds.Right + 50));
    }

    [Fact]
    public void The_setting_is_read_and_saved()
    {
        var package = TeXSync.Fidelity.CorpusGenerator.Features();
        var document = Packages.Load(package);
        Assert.False(document.Hyphenation.Automatic);

        var saved = Packages.Save(document with { Hyphenation = document.Hyphenation with { Automatic = true, Zone = Length.FromInches(0.5), Capitals = false } });
        var reloaded = Packages.Load(saved).Hyphenation;

        Assert.Equal((true, Length.FromInches(0.5), false), (reloaded.Automatic, reloaded.Zone, reloaded.Capitals));
        Assert.Equal(Packages.DocumentXml(package), Packages.DocumentXml(saved));
        Assert.False(Packages.Load(Packages.Save(Packages.Load(saved) with { Hyphenation = Hyphenation.Off })).Hyphenation.Automatic);
    }
}
