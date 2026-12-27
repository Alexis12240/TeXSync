using System.Globalization;
using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Números de lista con cambios propios y en formatos poco corrientes, comparados con los que escribe Word.</summary>
public sealed class WordNumberingTests
{
    public WordNumberingTests() => Headless.Start();

    private static string Level(int at, string text, string format = "decimal", string more = "", string? start = "1", string look = "") =>
        string.Create(CultureInfo.InvariantCulture, $"<w:lvl w:ilvl=\"{at}\">{(start is null ? "" : $"<w:start w:val=\"{start}\"/>")}<w:numFmt w:val=\"{format}\"/>{more}<w:lvlText w:val=\"{text}\"/><w:lvlJc w:val=\"left\"/>")
        + string.Create(CultureInfo.InvariantCulture, $"<w:pPr><w:ind w:left=\"{720 + (360 * at)}\" w:hanging=\"360\"/></w:pPr><w:rPr>{look}</w:rPr></w:lvl>");

    /// <summary>Una definición y sus listas, cada una con sus sustituciones de nivel.</summary>
    private static string Lists(string levels, params string[] overrides) =>
        $"<w:abstractNum w:abstractNumId=\"0\">{levels}</w:abstractNum>"
        + string.Concat(overrides.Select((o, i) => string.Create(CultureInfo.InvariantCulture, $"<w:num w:numId=\"{i + 1}\"><w:abstractNumId w:val=\"0\"/>{o}</w:num>")));

    private static string Start(int level, int start, string replacement = "") =>
        string.Create(CultureInfo.InvariantCulture, $"<w:lvlOverride w:ilvl=\"{level}\"><w:startOverride w:val=\"{start}\"/>{replacement}</w:lvlOverride>");

    private static string Item(int list, int level, string more = "") =>
        OfficeLayoutTests.P("texto", string.Create(CultureInfo.InvariantCulture, $"<w:numPr><w:ilvl w:val=\"{level}\"/><w:numId w:val=\"{list}\"/></w:numPr>{more}"));

    private static List<string?> Labels(string numbering, params (int List, int Level)[] items)
    {
        var document = OfficeLayoutTests.Load(string.Concat(items.Select(i => Item(i.List, i.Level))), numbering: numbering);
        var counter = new ListCounter(document.Styles);
        return [.. document.Blocks.Cast<Paragraph>().Select(p => counter.Next(p)?.Label)];
    }

    private static readonly string Three = Level(0, "%1.") + Level(1, "%1.%2") + Level(2, "%1.%2.%3");

    [Fact]
    public void Lists_with_the_same_definition_share_the_count_and_an_own_start_applies_once() =>
        Assert.Equal(
            ["1.", "2.", "5.", "6.", "7.", "(H)", "9.", "9.4", "9.5", "10.", "10.4"],
            Labels(
                Lists(Three, "", Start(0, 5), $"<w:lvlOverride w:ilvl=\"0\">{Level(0, "(%1)", "upperLetter", start: "3")}</w:lvlOverride>", Start(1, 4)),
                (1, 0), (1, 0), (2, 0), (2, 0), (1, 0), (3, 0), (1, 0), (4, 1), (4, 1), (2, 0), (4, 1)));

    [Fact]
    public void An_own_start_yields_to_the_start_of_the_level_it_comes_with() =>
        Assert.Equal(["1.", "ix)", "x)"], Labels(Lists(Three, "", Start(0, 4, Level(0, "%1)", "lowerRoman", start: "9"))), (1, 0), (2, 0), (2, 0)));

    [Fact]
    public void A_deeper_level_starts_the_ones_above_it() =>
        Assert.Equal(["1.1.1", "1.2", "2.", "2.1"], Labels(Lists(Three, ""), (1, 2), (1, 1), (1, 0), (1, 1)));

    [Fact]
    public void A_level_without_a_start_begins_at_zero() =>
        Assert.Equal(["0.", "1."], Labels(Lists(Level(0, "%1.", start: null), ""), (1, 0), (1, 0)));

    [Theory]
    [InlineData(0, "1.2.2", "2.1.3")]
    [InlineData(1, "1.2.2", "2.1.1")]
    public void A_level_can_choose_what_restarts_it(int after, string sameParent, string newParent)
    {
        var levels = Level(0, "%1.") + Level(1, "%1.%2") + Level(2, "%1.%2.%3", more: $"<w:lvlRestart w:val=\"{after.ToString(CultureInfo.InvariantCulture)}\"/>");
        Assert.Equal(["1.", "1.1", "1.1.1", "1.2", sameParent, "2.", newParent], Labels(Lists(levels, ""), (1, 0), (1, 1), (1, 2), (1, 1), (1, 2), (1, 0), (1, 2)));
    }

    [Theory]
    [InlineData("none", 3, ".", ".")]
    [InlineData("ordinal", 21, "21st.", "22nd.")]
    [InlineData("cardinalText", 21, "Twenty-one.", "Twenty-two.")]
    [InlineData("ordinalText", 9, "Ninth.", "Tenth.")]
    [InlineData("hex", 10, "A.", "B.")]
    [InlineData("decimalEnclosedCircle", 3, "③.", "④.")]
    [InlineData("decimalEnclosedParen", 3, "⑶.", "⑷.")]
    [InlineData("decimalEnclosedFullstop", 3, "⒊.", "⒋.")]
    [InlineData("decimalFullWidth", 3, "３.", "４.")]
    [InlineData("russianLower", 3, "в.", "г.")]
    [InlineData("russianUpper", 3, "В.", "Г.")]
    [InlineData("hebrew1", 3, "ג.", "ד.")]
    [InlineData("arabicAlpha", 3, "ت.", "ث.")]
    [InlineData("hindiNumbers", 3, "३.", "४.")]
    [InlineData("thaiNumbers", 3, "๓.", "๔.")]
    [InlineData("ideographDigital", 3, "三.", "四.")]
    [InlineData("japaneseCounting", 3, "三.", "四.")]
    [InlineData("koreanDigital", 3, "삼.", "사.")]
    [InlineData("ganada", 3, "다.", "라.")]
    [InlineData("aiueo", 3, "ｳ.", "ｴ.")]
    [InlineData("iroha", 3, "ﾊ.", "ﾆ.")]
    [InlineData("ideographTraditional", 3, "丙.", "丁.")]
    [InlineData("ideographZodiac", 3, "寅.", "卯.")]
    [InlineData("bahtText", 3, "3.", "4.")]
    public void Numbers_are_written_in_the_formats_of_Word(string format, int start, string first, string second) =>
        Assert.Equal([first, second], Labels(Lists(Level(0, "%1.", format, start: start.ToString(CultureInfo.InvariantCulture)), ""), (1, 0), (1, 0)));

    /// <summary>Los formatos que Word escribe con una muestra, y que siguen al guardar una lista cambiada.</summary>
    [Theory]
    [InlineData("α, β, γ, ...", "γ.", "δ.")]
    [InlineData("001, 002, 003, ...", "003.", "004.")]
    public void Numbers_can_follow_a_sample(string sample, string first, string second)
    {
        var level = Level(0, "%1.", "decimal", start: "3").Replace("<w:numFmt w:val=\"decimal\"/>",
            $"<mc:AlternateContent xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\"><mc:Choice Requires=\"w14\" xmlns:w14=\"http://schemas.microsoft.com/office/word/2010/wordml\"><w:numFmt w:val=\"custom\" w:format=\"{sample}\"/></mc:Choice><mc:Fallback><w:numFmt w:val=\"decimal\"/></mc:Fallback></mc:AlternateContent>", StringComparison.Ordinal);
        var lists = Lists(level + Level(1, "%2."), "");
        Assert.Equal([first, second], Labels(lists, (1, 0), (1, 0)));

        var start = new TextPosition(BlockPath.Top(1), 0);
        var stream = new MemoryStream();
        DocxFile.Save(OfficeLayoutTests.Load(Item(1, 0) + Item(1, 1), numbering: lists).SetListFormat(start, start, NumberFormat.UpperRoman, "%2."), stream);
        stream.Position = 0;
        var saved = DocxFile.Load(stream);
        Assert.Equal(first, new ListCounter(saved.Styles).Next((Paragraph)saved.Blocks[0])?.Label);
    }

    [Theory]
    [InlineData("ordinal", "19º", "20º", "21º")]
    [InlineData("cardinalText", "Diecinueve", "Veinte", "Veintiuno")]
    [InlineData("ordinalText", "Decimonoveno", "Vigésimo", "Vigésimo primero")]
    public void Numbers_in_words_follow_the_language_of_the_text(string format, string first, string second, string third)
    {
        var document = OfficeLayoutTests.Load(
            string.Concat(Enumerable.Repeat(Item(1, 0, ""), 3)).Replace("<w:pPr>", "<w:pPr><w:pStyle w:val=\"E\"/>", StringComparison.Ordinal),
            "<w:style w:type=\"paragraph\" w:styleId=\"E\"><w:name w:val=\"E\"/><w:rPr><w:lang w:val=\"es-ES\"/></w:rPr></w:style>",
            numbering: Lists(Level(0, "%1", format, start: "19"), ""));
        var counter = new ListCounter(document.Styles);

        Assert.Equal([first, second, third], document.Blocks.Cast<Paragraph>().Select(p => counter.Next(p)?.Label));
    }

    private static LabelPrimitive LabelOf(string level, string mark = "") =>
        PageLayout.Paginate(OfficeLayoutTests.Load(Item(1, 0, $"<w:rPr>{mark}</w:rPr>"), numbering: Lists(level, "")))[0].Items.OfType<LabelPrimitive>().Single();

    [Fact]
    public void The_number_looks_like_the_paragraph_mark_with_what_its_level_changes()
    {
        const string Mark = "<w:b/><w:sz w:val=\"28\"/>";
        var plain = LabelOf(Level(0, "%1.")).Box;

        Assert.Equal(1.4, LabelOf(Level(0, "%1."), Mark).Box.Height / plain.Height, 0.01);
        Assert.Equal(1.6, LabelOf(Level(0, "%1.", look: "<w:sz w:val=\"32\"/>"), Mark).Box.Height / plain.Height, 0.01);
        Assert.Equal(0, LabelOf(Level(0, "%1.", look: "<w:vanish/>")).Box.Width, 0.01);
    }

    [Fact]
    public void A_changed_list_keeps_the_look_and_the_format_of_its_other_levels()
    {
        var document = OfficeLayoutTests.Load(Item(1, 0) + Item(1, 1), numbering: Lists(
            Level(0, "%1.") + Level(1, "%1.%2", "russianLower", "<w:lvlRestart w:val=\"0\"/><w:isLgl/>", look: "<w:b/><w:i/><w:color w:val=\"FF0000\"/><w:sz w:val=\"32\"/><w:u w:val=\"single\"/>"), ""));
        var before = document.Styles.Lists[1].Levels[1];
        var start = new TextPosition(BlockPath.Top(0), 0);
        var stream = new MemoryStream();
        DocxFile.Save(document.SetListFormat(start, start, NumberFormat.UpperRoman, "%1."), stream);
        stream.Position = 0;
        var saved = DocxFile.Load(stream);

        var list = saved.Styles.Lists[((Paragraph)saved.Blocks[1]).List!.Value.List];
        Assert.Equal(before, list.Levels[1]);
        Assert.Equal(NumberFormat.UpperRoman, list.Levels[0].Format);
    }
}
