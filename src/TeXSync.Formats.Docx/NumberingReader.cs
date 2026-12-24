using System.Collections.Immutable;
using System.Globalization;
using System.IO.Compression;
using TeXSync.Model;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Lee las listas de <c>numbering.xml</c> con las clases tipadas del SDK de OpenXML (la parte es pequeña): cada
/// <c>w:num</c> con los niveles de su <c>w:abstractNum</c> y las sustituciones de nivel que tenga.
/// </summary>
internal static class NumberingReader
{
    private const int Levels = 9;

    public static ImmutableDictionary<int, ListDefinition> Read(ZipArchive zip, PackageIndex index)
    {
        if (index.PartOfType("/numbering") is not { } part || PackageIndex.Entry(zip, part) is not { } entry)
        {
            return ImmutableDictionary<int, ListDefinition>.Empty;
        }

        W.Numbering numbering;
        try
        {
            numbering = new W.Numbering(StyleReader.WithoutDeclaration(PackageIndex.ReadText(zip, entry)));
            _ = numbering.ChildElements.Count; // El SDK interpreta al primer acceso: así los errores salen aquí.
        }
        catch (Exception exception) when (exception is System.Xml.XmlException or InvalidOperationException or ArgumentException)
        {
            return ImmutableDictionary<int, ListDefinition>.Empty;
        }

        var abstracts = new Dictionary<int, W.AbstractNum>();
        foreach (var definition in numbering.Elements<W.AbstractNum>())
        {
            if (definition.AbstractNumberId?.Value is { } id)
            {
                abstracts.TryAdd(id, definition);
            }
        }

        var lists = ImmutableDictionary.CreateBuilder<int, ListDefinition>();
        foreach (var num in numbering.Elements<W.NumberingInstance>())
        {
            if (num.NumberID?.Value is not { } id || id <= 0 || num.AbstractNumId?.Val?.Value is not { } abstractId
                || !abstracts.TryGetValue(abstractId, out var definition))
            {
                continue;
            }

            var levels = new ListLevel[Levels];
            for (var i = 0; i < Levels; i++)
            {
                var level = definition.Elements<W.Level>().FirstOrDefault(l => l.LevelIndex?.Value == i);
                levels[i] = level is null ? new ListLevel(NumberFormat.None, string.Empty) : Level(level);
            }

            // Una sustitución de nivel cambia su aspecto, no su cuenta, que sigue la de las demás listas de su definición; solo la
            // reinicia un inicio propio, y entonces manda el del nivel si también lo cambia.
            foreach (var over in num.Elements<W.LevelOverride>())
            {
                if (over.LevelIndex?.Value is not { } at || at is < 0 or >= Levels)
                {
                    continue;
                }

                if (over.Level is { } replacement)
                {
                    levels[at] = Level(replacement) with { Start = over.StartOverrideNumberingValue is null ? levels[at].Start : Level(replacement).Start, Restarts = over.StartOverrideNumberingValue is not null };
                }

                else if (over.StartOverrideNumberingValue?.Val?.Value is { } start)
                {
                    levels[at] = levels[at] with { Start = start, Restarts = true };
                }
            }

            lists[id] = new ListDefinition(abstractId, [.. levels]);
        }

        return lists.ToImmutable();
    }

    /// <summary>Formato de <c>w:numFmt</c>, <c>w:pgNumType</c> y demás; uno que el modelo no conoce se cuenta con cifras.</summary>
    internal static NumberFormat Format(string? value) => value switch
    {
        "bullet" => NumberFormat.Bullet,
        "decimalZero" => NumberFormat.DecimalZero,
        "001, 002, 003, ..." => NumberFormat.ThreeDigits,
        "0001, 0002, 0003, ..." => NumberFormat.FourDigits,
        "00001, 00002, 00003, ..." => NumberFormat.FiveDigits,
        "α, β, γ, ..." => NumberFormat.LowerGreek,
        "lowerLetter" => NumberFormat.LowerLetter,
        "upperLetter" => NumberFormat.UpperLetter,
        "lowerRoman" => NumberFormat.LowerRoman,
        "upperRoman" => NumberFormat.UpperRoman,
        "numberInDash" => NumberFormat.Dashed,
        "chicago" => NumberFormat.Symbols,
        "none" => NumberFormat.None,
        "ordinal" => NumberFormat.Ordinal,
        "cardinalText" => NumberFormat.CardinalText,
        "ordinalText" => NumberFormat.OrdinalText,
        "hex" => NumberFormat.Hexadecimal,
        "decimalEnclosedCircle" or "decimalEnclosedCircleChinese" => NumberFormat.Circled,
        "decimalEnclosedParen" => NumberFormat.Parenthesized,
        "decimalEnclosedFullstop" => NumberFormat.FullStop,
        "decimalFullWidth" or "decimalFullWidth2" => NumberFormat.FullWidth,
        "russianLower" => NumberFormat.LowerCyrillic,
        "russianUpper" => NumberFormat.UpperCyrillic,
        "hebrew1" => NumberFormat.Hebrew,
        "arabicAlpha" => NumberFormat.ArabicLetters,
        "hindiNumbers" => NumberFormat.Hindi,
        "thaiNumbers" => NumberFormat.Thai,
        "ideographDigital" or "japaneseDigitalTenThousand" or "taiwaneseDigital" => NumberFormat.CjkDigits,
        "chineseCounting" or "japaneseCounting" or "taiwaneseCounting" or "chineseCountingThousand" or "taiwaneseCountingThousand" => NumberFormat.CjkCounting,
        "koreanDigital" => NumberFormat.KoreanDigits,
        "ganada" => NumberFormat.Ganada,
        "aiueo" => NumberFormat.Aiueo,
        "iroha" => NumberFormat.Iroha,
        "ideographTraditional" => NumberFormat.HeavenlyStems,
        "ideographZodiac" => NumberFormat.EarthlyBranches,
        _ => NumberFormat.Arabic,
    };

    /// <summary>El aspecto propio del número, sin su letra ni su negrita.</summary>
    private static RunFormat Look(W.NumberingSymbolRunProperties? run)
    {
        if (run is null)
        {
            return default;
        }

        static bool? On(W.OnOffType? toggle) => toggle is null ? null : toggle.Val?.Value != false;
        var underline = run.GetFirstChild<W.Underline>()?.Val?.InnerText;
        var (bold, italic) = (On(run.GetFirstChild<W.Bold>()), On(run.GetFirstChild<W.Italic>()));
        return new RunFormat
        {
            Size = Measures.Integer(run.GetFirstChild<W.FontSize>()?.Val?.InnerText) / 2.0,
            Color = run.GetFirstChild<W.Color>()?.Val?.InnerText is { } color ? color.Equals("auto", StringComparison.OrdinalIgnoreCase) ? "000000" : color : null,
            Italic = italic == true,
            Underline = underline is not (null or "none"),
            UnderlineKind = underline is null or "none" ? UnderlineKind.Line : Measures.UnderlineKind(underline),
            AllCaps = On(run.GetFirstChild<W.Caps>()) == true,
            Hidden = On(run.GetFirstChild<W.Vanish>()) == true,
            Off = (bold == false ? RunToggles.Bold : 0) | (italic == false ? RunToggles.Italic : 0),
        };
    }

    private static ListLevel Level(W.Level level)
    {
        // Los formatos con muestra («α, β, γ, ...») van en una alternativa para las versiones que los conocen.
        var numbering = level.Descendants<W.NumberingFormat>().FirstOrDefault(n => n.Format is not null) ?? level.NumberingFormat;
        var format = Format(numbering?.Format?.Value ?? numbering?.Val?.InnerText);
        var fonts = level.NumberingSymbolRunProperties?.GetFirstChild<W.RunFonts>();
        var font = fonts?.Ascii?.Value ?? fonts?.HighAnsi?.Value;
        var text = level.LevelText?.Val?.Value ?? (format == NumberFormat.Bullet ? "•" : string.Empty);
        var symbol = SymbolFonts.Bullet(text, font) ?? (text.Length == 1 && font == "Symbol" ? SymbolFonts.Symbol(((int)text[0]).ToString("X4", CultureInfo.InvariantCulture), font) : null);
        var indent = level.PreviousParagraphProperties?.GetFirstChild<W.Indentation>() is { } ind
            ? StyleReader.Indent(ind.Left?.Value ?? ind.Start?.Value, ind.Right?.Value ?? ind.End?.Value, ind.FirstLine?.Value, ind.Hanging?.Value)
            : default;
        return new ListLevel(format, symbol ?? text, level.StartNumberingValue?.Val?.Value ?? 0)
        {
            LeftIndent = indent.Left,
            FirstLineIndent = indent.FirstLine,
            Font = symbol is null ? font : null,
            SymbolFont = symbol is null ? null : font,
            Bold = level.NumberingSymbolRunProperties?.GetFirstChild<W.Bold>() is { } bold && bold.Val?.Value != false,
            Look = Look(level.NumberingSymbolRunProperties),
            RestartAfter = level.LevelRestart?.Val?.Value,
            Suffix = level.LevelSuffix?.Val?.InnerText switch
            {
                "space" => ListSuffix.Space,
                "nothing" => ListSuffix.Nothing,
                _ => ListSuffix.Tab,
            },
            StyleId = level.ParagraphStyleIdInLevel?.Val?.Value,
            Alignment = level.LevelJustification?.Val?.InnerText is { } jc ? StyleReader.Alignment(jc) ?? ParagraphAlignment.Left : ParagraphAlignment.Left,
            Legal = level.IsLegalNumberingStyle is { } legal && legal.Val?.Value != false,
        };
    }
}
