using System.Globalization;
using DocumentFormat.OpenXml;
using TeXSync.Model;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace TeXSync.Formats.OpenXml;

/// <summary>Conversión entre las unidades de WordprocessingML y las del modelo.</summary>
internal static class Measures
{
    private const long EmuPerTwip = 635;

    /// <summary>
    /// Lee una medida en twips (ST_TwipsMeasure / ST_SignedTwipsMeasure): un número o una medida
    /// universal con unidad (<c>2.54cm</c>, <c>1in</c>, <c>72pt</c>...).
    /// </summary>
    public static Length? Twips(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        var unit = text.Length > 2 && char.IsLetter(text[^1]) && char.IsLetter(text[^2]) ? text[^2..] : null;
        var number = unit is null ? text : text[..^2];
        if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var amount))
        {
            return null;
        }

        return unit switch
        {
            null => new Length((long)Math.Round(amount * EmuPerTwip)),
            "mm" => Length.FromMillimeters(amount),
            "cm" => Length.FromMillimeters(amount * 10),
            "in" => Length.FromInches(amount),
            "pt" => Length.FromPoints(amount),
            "pc" or "pi" => Length.FromPoints(amount * 12),
            _ => null,
        };
    }

    public static string ToTwips(Length length) =>
        ((long)Math.Round(length.Emu / (double)EmuPerTwip)).ToString(CultureInfo.InvariantCulture);

    /// <summary>Medio puntos (<c>w:kern</c>, <c>w:position</c>) en puntos; también admite una medida con unidad.</summary>
    public static double? HalfPoints(string? value) => Integer(value) is { } half ? half / 2d : Twips(value)?.Points;

    /// <summary>Ancho de las letras de <c>w:w</c>, un porcentaje; <c>null</c> si no es válido.</summary>
    public static double? LetterScale(string? value) => Integer(value?.TrimEnd('%')) is >= 1 and <= 600 and var percent ? percent / 100d : null;

    public static long? Integer(string? value) =>
        long.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null;

    /// <summary>Lee un conjunto de bordes (<c>w:tblBorders</c>, <c>w:tcBorders</c>) interpretado por el SDK.</summary>
    /// <summary>Sombreado de <c>w:shd</c>: su relleno, o <see cref="ParagraphFormat.NoShading"/> si es automático.</summary>
    public static string? Shading(string? fill) =>
        fill is null ? null : fill.Length == 6 && !fill.Equals("auto", StringComparison.OrdinalIgnoreCase) ? fill.ToUpperInvariant() : ParagraphFormat.NoShading;

    public static BorderSet Borders(OpenXmlCompositeElement? borders)
    {
        if (borders is null)
        {
            return default;
        }

        var set = default(BorderSet);
        foreach (var side in borders.Elements<W.BorderType>())
        {
            var border = Border(side);
            if (borders is W.ParagraphBorders)
            {
                var space = Integer(side.Space?.InnerText) ?? 0;
                border = border with { Space = space == (side.LocalName is "left" or "right" or "start" or "end" ? 4 : 1) ? null : space };
            }

            set = side.LocalName switch
            {
                "top" => set with { Top = border },
                "bottom" => set with { Bottom = border },
                "left" or "start" => set with { Left = border },
                "right" or "end" => set with { Right = border },
                "insideH" or "between" => set with { InsideHorizontal = border },
                "insideV" => set with { InsideVertical = border },
                _ => set,
            };
        }

        return set;
    }

    internal static Border Border(W.BorderType side)
    {
        var style = side.Val?.InnerText switch
        {
            null or "nil" or "none" => BorderStyle.None,
            "single" => BorderStyle.Solid,
            "thick" => BorderStyle.Thick,
            "double" => BorderStyle.DoubleLine,
            "dotted" => BorderStyle.Dotted,
            "dashed" or "dashSmallGap" => BorderStyle.Dashed,
            "dotDash" or "dashDotStroked" => BorderStyle.DotDash,
            "dotDotDash" => BorderStyle.DotDotDash,
            "triple" => BorderStyle.Triple,

            // Word dibuja arriba el último que nombra.
            "thinThickSmallGap" => BorderStyle.ThickThinSmallGap,
            "thinThickMediumGap" => BorderStyle.ThickThinMediumGap,
            "thinThickLargeGap" => BorderStyle.ThickThinLargeGap,
            "thickThinSmallGap" => BorderStyle.ThinThickSmallGap,
            "thickThinMediumGap" => BorderStyle.ThinThickMediumGap,
            "thickThinLargeGap" => BorderStyle.ThinThickLargeGap,
            "thinThickThinSmallGap" => BorderStyle.ThinThickThinSmallGap,
            "thinThickThinMediumGap" => BorderStyle.ThinThickThinMediumGap,
            "thinThickThinLargeGap" => BorderStyle.ThinThickThinLargeGap,
            _ => BorderStyle.Other,
        };
        var size = Integer(side.Size?.InnerText) is { } eighths ? eighths / 8.0 : 0.5;
        var color = side.Color?.InnerText is { } c && !c.Equals("auto", StringComparison.OrdinalIgnoreCase) ? c : null;
        return new Border(style, size, color);
    }

    /// <summary>Valor de <c>w:val</c> para un trazo del modelo.</summary>
    public static string BorderValue(BorderStyle style) => style switch
    {
        BorderStyle.None => "nil",
        BorderStyle.Thick => "thick",
        BorderStyle.DoubleLine => "double",
        BorderStyle.Dotted => "dotted",
        BorderStyle.Dashed => "dashed",
        BorderStyle.DotDash => "dotDash",
        BorderStyle.DotDotDash => "dotDotDash",
        BorderStyle.Triple => "triple",
        BorderStyle.ThickThinSmallGap => "thinThickSmallGap",
        BorderStyle.ThickThinMediumGap => "thinThickMediumGap",
        BorderStyle.ThickThinLargeGap => "thinThickLargeGap",
        BorderStyle.ThinThickSmallGap => "thickThinSmallGap",
        BorderStyle.ThinThickMediumGap => "thickThinMediumGap",
        BorderStyle.ThinThickLargeGap => "thickThinLargeGap",
        BorderStyle.ThinThickThinSmallGap => "thinThickThinSmallGap",
        BorderStyle.ThinThickThinMediumGap => "thinThickThinMediumGap",
        BorderStyle.ThinThickThinLargeGap => "thinThickThinLargeGap",
        _ => "single",
    };

    /// <summary>Tipo de subrayado de un <c>w:u</c>; las variantes gruesas, largas o dobles van al tipo más parecido.</summary>
    public static UnderlineKind UnderlineKind(string? value) => value switch
    {
        "double" => Model.UnderlineKind.DoubleLine,
        "thick" => Model.UnderlineKind.Thick,
        "dotted" or "dottedHeavy" => Model.UnderlineKind.Dotted,
        "dash" or "dashedHeavy" or "dashLong" or "dashLongHeavy" or "dotDash" or "dashDotHeavy" or "dotDotDash" or "dashDotDotHeavy" => Model.UnderlineKind.Dashed,
        "wave" or "wavyHeavy" or "wavyDouble" => Model.UnderlineKind.Wave,
        "words" => Model.UnderlineKind.Words,
        _ => Model.UnderlineKind.Line,
    };

    /// <summary>Valor de <c>w:u</c> de un tipo de subrayado.</summary>
    public static string UnderlineValue(UnderlineKind kind) => kind switch
    {
        Model.UnderlineKind.DoubleLine => "double",
        Model.UnderlineKind.Thick => "thick",
        Model.UnderlineKind.Dotted => "dotted",
        Model.UnderlineKind.Dashed => "dash",
        Model.UnderlineKind.Wave => "wave",
        Model.UnderlineKind.Words => "words",
        _ => "single",
    };
}
