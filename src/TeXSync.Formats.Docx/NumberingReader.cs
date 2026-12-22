using System.Collections.Immutable;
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

            // Una sustitución de nivel cambia el inicio o el nivel entero y hace que la lista cuente por su cuenta.
            var own = false;
            foreach (var over in num.Elements<W.LevelOverride>())
            {
                if (over.LevelIndex?.Value is not { } at || at is < 0 or >= Levels)
                {
                    continue;
                }

                if (over.Level is { } replacement)
                {
                    levels[at] = Level(replacement);
                    own = true;
                }

                if (over.StartOverrideNumberingValue?.Val?.Value is { } start)
                {
                    levels[at] = levels[at] with { Start = start };
                    own = true;
                }
            }

            lists[id] = new ListDefinition(own ? -id : abstractId, [.. levels]);
        }

        return lists.ToImmutable();
    }

    /// <summary>Formato de <c>w:numFmt</c>, <c>w:pgNumType</c> y demás; uno que el modelo no conoce se cuenta con cifras.</summary>
    internal static NumberFormat Format(string? value) => value switch
    {
        "bullet" => NumberFormat.Bullet,
        "decimalZero" => NumberFormat.DecimalZero,
        "lowerLetter" => NumberFormat.LowerLetter,
        "upperLetter" => NumberFormat.UpperLetter,
        "lowerRoman" => NumberFormat.LowerRoman,
        "upperRoman" => NumberFormat.UpperRoman,
        "numberInDash" => NumberFormat.Dashed,
        "chicago" => NumberFormat.Symbols,
        "none" => NumberFormat.None,
        _ => NumberFormat.Arabic,
    };

    private static ListLevel Level(W.Level level)
    {
        var format = Format(level.NumberingFormat?.Val?.InnerText);
        var fonts = level.NumberingSymbolRunProperties?.GetFirstChild<W.RunFonts>();
        var font = fonts?.Ascii?.Value ?? fonts?.HighAnsi?.Value;
        var text = level.LevelText?.Val?.Value ?? (format == NumberFormat.Bullet ? "•" : string.Empty);
        var symbol = Symbols(text, font);
        var indent = level.PreviousParagraphProperties?.GetFirstChild<W.Indentation>() is { } ind
            ? StyleReader.Indent(ind.Left?.Value ?? ind.Start?.Value, ind.Right?.Value ?? ind.End?.Value, ind.FirstLine?.Value, ind.Hanging?.Value)
            : default;
        return new ListLevel(format, symbol ?? text, level.StartNumberingValue?.Val?.Value ?? 1)
        {
            LeftIndent = indent.Left,
            FirstLineIndent = indent.FirstLine,
            Font = symbol is null ? font : null,
            Bold = level.NumberingSymbolRunProperties?.GetFirstChild<W.Bold>() is { } bold && bold.Val?.Value != false,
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

    /// <summary>
    /// Viñetas de las fuentes de símbolos (Symbol, Wingdings), que usan caracteres privados (U+F0xx), pasadas
    /// a su carácter Unicode para dibujarlas con cualquier letra; <c>null</c> si no hace falta.
    /// </summary>
    private static string? Symbols(string text, string? font)
    {
        if (text.Length != 1 || font is null)
        {
            return null;
        }

        var c = text[0];
        var code = c >= 0xF000 ? c - 0xF000 : c;
        return font switch
        {
            "Symbol" => code switch { 0xB7 => "•", 0xA7 => "♣", 0xA8 => "♦", 0xD8 => "¬", 0x2D => "−", _ => null },
            "Wingdings" => code switch
            {
                0xA7 => "▪", 0xA8 => "◻", 0x6C => "●", 0x6E => "■", 0x71 => "❑", 0x75 => "◆", 0x76 => "❖",
                0xD8 => "➢", 0xE0 => "➢", 0xFC => "✓", 0xFB => "✗", 0x9F => "•", 0x77 => "⬥",
                _ => null,
            },
            _ => null,
        };
    }
}
