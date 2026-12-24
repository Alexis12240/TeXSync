using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Model;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Escribe en <c>numbering.xml</c> las listas que se crearon al editar (botones Viñetas y Numeración). El resto
/// de la parte queda igual: las listas nuevas se insertan como texto en su sitio del esquema, con el prefijo
/// que use la parte.
/// </summary>
internal static partial class NumberingWriter
{
    public const string Relationship = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/numbering";
    public const string ContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.numbering+xml";

    /// <summary>Listas del documento que no estaban en el archivo original, por número.</summary>
    public static List<(int Id, ListDefinition List)> Added(Document document, DocxSource source) =>
        [.. document.Styles.Lists.Where(l => !source.Lists.ContainsKey(l.Key)).OrderBy(l => l.Key).Select(l => (l.Key, l.Value))];

    /// <summary>
    /// <paramref name="original"/> con las listas añadidas: cada una con su <c>w:abstractNum</c> (antes del
    /// primer <c>w:num</c>) y su <c>w:num</c> (al final). Sin parte original, una parte nueva.
    /// </summary>
    public static string Write(string? original, IReadOnlyList<(int Id, ListDefinition List)> added)
    {
        if (original is null)
        {
            var (abstracts, nums) = Elements("w:", 0, added);
            return $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n<w:numbering xmlns:w=\"{WordNames.Main}\">{abstracts}{nums}</w:numbering>";
        }

        var root = Root().Match(original);
        var prefix = root.Success && root.Groups[1].Success ? root.Groups[1].Value + ":" : string.Empty;
        var next = AbstractIds().Matches(original).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).DefaultIfEmpty(-1).Max() + 1;
        var (newAbstracts, newNums) = Elements(prefix, next, added);

        var p = Regex.Escape(prefix);
        var cleanup = Regex.Match(original, $"<{p}numIdMacAtCleanup\\b");
        var close = original.LastIndexOf($"</{prefix}numbering", StringComparison.Ordinal);
        var end = cleanup.Success ? cleanup.Index : close;
        if (end < 0)
        {
            return original;
        }

        var text = original.Insert(end, newNums);
        var firstNum = Regex.Match(text, $"<{p}num[\\s>/]");
        var at = firstNum.Success && firstNum.Index <= end ? firstNum.Index : end;
        return text.Insert(at, newAbstracts);
    }

    private static (string Abstracts, string Nums) Elements(string p, int firstAbstract, IReadOnlyList<(int Id, ListDefinition List)> added)
    {
        var abstracts = new StringBuilder();
        var nums = new StringBuilder();
        var abstractId = firstAbstract;
        foreach (var (id, list) in added)
        {
            abstracts.Append(CultureInfo.InvariantCulture, $"<{p}abstractNum {p}abstractNumId=\"{abstractId}\"><{p}multiLevelType {p}val=\"hybridMultilevel\"/>");
            for (var i = 0; i < list.Levels.Length; i++)
            {
                Level(abstracts, p, i, list.Levels[i]);
            }

            abstracts.Append(CultureInfo.InvariantCulture, $"</{p}abstractNum>");
            nums.Append(CultureInfo.InvariantCulture, $"<{p}num {p}numId=\"{id}\"><{p}abstractNumId {p}val=\"{abstractId}\"/></{p}num>");
            abstractId++;
        }

        return (abstracts.ToString(), nums.ToString());
    }

    /// <summary>El valor de <c>w:numFmt</c>, <c>w:pgNumType</c> y demás.</summary>
    internal static string Format(NumberFormat format) => format switch
    {
        NumberFormat.Bullet => "bullet",
        NumberFormat.DecimalZero => "decimalZero",
        NumberFormat.LowerLetter => "lowerLetter",
        NumberFormat.UpperLetter => "upperLetter",
        NumberFormat.LowerRoman => "lowerRoman",
        NumberFormat.UpperRoman => "upperRoman",
        NumberFormat.Dashed => "numberInDash",
        NumberFormat.Symbols => "chicago",
        NumberFormat.None => "none",
        NumberFormat.Ordinal => "ordinal",
        NumberFormat.CardinalText => "cardinalText",
        NumberFormat.OrdinalText => "ordinalText",
        NumberFormat.Hexadecimal => "hex",
        NumberFormat.Circled => "decimalEnclosedCircle",
        NumberFormat.Parenthesized => "decimalEnclosedParen",
        NumberFormat.FullStop => "decimalEnclosedFullstop",
        NumberFormat.FullWidth => "decimalFullWidth",
        NumberFormat.LowerCyrillic => "russianLower",
        NumberFormat.UpperCyrillic => "russianUpper",
        NumberFormat.Hebrew => "hebrew1",
        NumberFormat.ArabicLetters => "arabicAlpha",
        NumberFormat.Hindi => "hindiNumbers",
        NumberFormat.Thai => "thaiNumbers",
        NumberFormat.CjkDigits => "ideographDigital",
        NumberFormat.CjkCounting => "chineseCounting",
        NumberFormat.KoreanDigits => "koreanDigital",
        NumberFormat.Ganada => "ganada",
        NumberFormat.Aiueo => "aiueo",
        NumberFormat.Iroha => "iroha",
        NumberFormat.HeavenlyStems => "ideographTraditional",
        NumberFormat.EarthlyBranches => "ideographZodiac",
        _ => "decimal",
    };

    /// <summary>La muestra con la que Word 2010 y posteriores escriben los formatos que no tienen nombre; <c>null</c> si lo tiene.</summary>
    private static string? Sample(NumberFormat format) => format switch
    {
        NumberFormat.ThreeDigits => "001, 002, 003, ...",
        NumberFormat.FourDigits => "0001, 0002, 0003, ...",
        NumberFormat.FiveDigits => "00001, 00002, 00003, ...",
        NumberFormat.LowerGreek => "α, β, γ, ...",
        _ => null,
    };

    private static void Level(StringBuilder xml, string p, int index, ListLevel level)
    {
        var format = Format(level.Format);
        var alignment = level.Alignment switch { ParagraphAlignment.Center => "center", ParagraphAlignment.Right => "right", _ => "left" };
        xml.Append(CultureInfo.InvariantCulture, $"<{p}lvl {p}ilvl=\"{index}\"><{p}start {p}val=\"{level.Start}\"/>");
        var plain = $"<{p}numFmt {p}val=\"{format}\"/>";
        xml.Append(Sample(level.Format) is { } sample
            ? $"<mc:AlternateContent xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\"><mc:Choice Requires=\"w14\" xmlns:w14=\"http://schemas.microsoft.com/office/word/2010/wordml\"><{p}numFmt {p}val=\"custom\" {p}format=\"{sample}\"/></mc:Choice><mc:Fallback>{plain}</mc:Fallback></mc:AlternateContent>"
            : plain);
        if (level.RestartAfter is { } after)
        {
            xml.Append(CultureInfo.InvariantCulture, $"<{p}lvlRestart {p}val=\"{after}\"/>");
        }

        if (level.Legal)
        {
            xml.Append(CultureInfo.InvariantCulture, $"<{p}isLgl/>");
        }

        if (level.Suffix != ListSuffix.Tab)
        {
            xml.Append(CultureInfo.InvariantCulture, $"<{p}suff {p}val=\"{(level.Suffix == ListSuffix.Space ? "space" : "nothing")}\"/>");
        }

        xml.Append(CultureInfo.InvariantCulture, $"<{p}lvlText {p}val=\"{Escape.Attribute(level.Text)}\"/><{p}lvlJc {p}val=\"{alignment}\"/>");
        if (level.LeftIndent is not null || level.FirstLineIndent is not null)
        {
            xml.Append(CultureInfo.InvariantCulture, $"<{p}pPr><{p}ind");
            if (level.LeftIndent is { } left)
            {
                xml.Append(CultureInfo.InvariantCulture, $" {p}left=\"{Twips(left)}\"");
            }

            if (level.FirstLineIndent is { } first)
            {
                xml.Append(first < 0 ? $" {p}hanging=\"{Twips(-first)}\"" : $" {p}firstLine=\"{Twips(first)}\"");
            }

            xml.Append(CultureInfo.InvariantCulture, $"/></{p}pPr>");
        }

        var run = new StringBuilder();
        if (level.Font is { } font)
        {
            var name = Escape.Attribute(font);
            run.Append(CultureInfo.InvariantCulture, $"<{p}rFonts {p}ascii=\"{name}\" {p}hAnsi=\"{name}\" {p}hint=\"default\"/>");
        }

        var look = level.Look;
        run.Append(level.Bold ? $"<{p}b/>" : look.Off.HasFlag(RunToggles.Bold) ? $"<{p}b {p}val=\"0\"/>" : string.Empty)
            .Append(look.Italic ? $"<{p}i/>" : look.Off.HasFlag(RunToggles.Italic) ? $"<{p}i {p}val=\"0\"/>" : string.Empty)
            .Append(look.AllCaps ? $"<{p}caps/>" : string.Empty)
            .Append(look.Hidden ? $"<{p}vanish/>" : string.Empty)
            .Append(look.Color is { } color ? $"<{p}color {p}val=\"{Escape.Attribute(color)}\"/>" : string.Empty)
            .Append(look.Size is { } size ? string.Create(CultureInfo.InvariantCulture, $"<{p}sz {p}val=\"{(int)Math.Round(size * 2)}\"/>") : string.Empty)
            .Append(look.Underline ? $"<{p}u {p}val=\"single\"/>" : string.Empty);
        if (run.Length > 0)
        {
            xml.Append(CultureInfo.InvariantCulture, $"<{p}rPr>{run}</{p}rPr>");
        }

        xml.Append(CultureInfo.InvariantCulture, $"</{p}lvl>");
    }

    private static string Twips(double points) => Measures.ToTwips(Length.FromPoints(points));

    [GeneratedRegex(@"<(?:([A-Za-z_][\w.-]*):)?numbering\b")]
    private static partial Regex Root();

    [GeneratedRegex(@"abstractNumId=""(\d+)""")]
    private static partial Regex AbstractIds();
}
