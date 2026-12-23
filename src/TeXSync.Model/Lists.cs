using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace TeXSync.Model;

/// <summary>Cómo se escribe el número de un nivel de lista.</summary>
public enum NumberFormat
{
    /// <summary>Sin número: el texto del nivel se muestra tal cual (una viñeta).</summary>
    Bullet,

    /// <summary>1, 2, 3...</summary>
    Arabic,

    /// <summary>Decimal con cero delante hasta el 9 (01, 02...).</summary>
    DecimalZero,
    LowerLetter,
    UpperLetter,
    LowerRoman,
    UpperRoman,

    /// <summary>Entre guiones: - 1 -, - 2 -...</summary>
    Dashed,

    /// <summary>*, †, ‡, §, **, ††...: los signos de las notas.</summary>
    Symbols,

    /// <summary>El nivel no muestra nada.</summary>
    None,
}

/// <summary>Lo que separa el número del texto del párrafo.</summary>
public enum ListSuffix
{
    Tab,
    Space,
    Nothing,
}

/// <summary>
/// Un nivel de una lista. <see cref="Text"/> es el patrón del número, con <c>%1</c>...<c>%9</c> en lugar del
/// contador de cada nivel (<c>"%1."</c>, <c>"%1.%2"</c>), o la viñeta.
/// </summary>
/// <param name="Format">Formato del contador de este nivel.</param>
/// <param name="Text">Patrón del número o viñeta.</param>
/// <param name="Start">Primer valor del contador.</param>
public sealed record ListLevel(NumberFormat Format, string Text, int Start = 1)
{
    /// <summary>Sangría izquierda del párrafo en este nivel, en puntos; <c>null</c> deja la del estilo.</summary>
    public double? LeftIndent { get; init; }

    /// <summary>Sangría de primera línea en este nivel (negativa = francesa), en puntos.</summary>
    public double? FirstLineIndent { get; init; }

    /// <summary>Tipo de letra del número o la viñeta; <c>null</c> usa la del párrafo.</summary>
    public string? Font { get; init; }

    /// <summary>Número o viñeta en negrita.</summary>
    public bool Bold { get; init; }

    /// <summary>Tamaño del número o la viñeta respecto al del texto.</summary>
    public double Scale { get; init; } = 1;

    /// <summary>Tamaño propio del número o la viñeta, en puntos; <c>null</c> si va con el del texto.</summary>
    public double? Size { get; init; }

    /// <summary>Color propio del número o la viñeta en RGB hexadecimal; <c>null</c> usa el del texto.</summary>
    public string? Color { get; init; }

    public ListSuffix Suffix { get; init; } = ListSuffix.Tab;

    /// <summary>Alineación del número respecto a la sangría de primera línea (<c>w:lvlJc</c>).</summary>
    public ParagraphAlignment Alignment { get; init; } = ParagraphAlignment.Left;

    /// <summary>Estilo de párrafo enlazado a este nivel (listas de títulos numerados).</summary>
    public string? StyleId { get; init; }

    /// <summary>Numeración legal: los contadores de los niveles superiores salen en decimal.</summary>
    public bool Legal { get; init; }
}

/// <summary>
/// Una lista (<c>w:num</c> en Word) con sus niveles ya resueltos. Las listas con la misma
/// <see cref="Sequence"/> comparten la cuenta: siguen numerando donde la otra se quedó.
/// </summary>
public sealed record ListDefinition(int Sequence, ImmutableArray<ListLevel> Levels)
{
    public ListLevel? Level(int level) => level >= 0 && level < Levels.Length ? Levels[level] : null;

    /// <summary>
    /// Lista nueva como las de los botones Viñetas y Numeración de Word: nueve niveles con 0,5 in más de sangría
    /// cada uno y 0,25 in de sangría francesa; viñetas • ◦ ▪ o números 1. a. i. que se repiten.
    /// </summary>
    public static ListDefinition Default(bool numbered, int sequence)
    {
        string[] bullets = ["•", "◦", "▪"];
        (NumberFormat Format, string Text)[] numbers = [(NumberFormat.Arabic, "."), (NumberFormat.LowerLetter, "."), (NumberFormat.LowerRoman, ".")];
        return new ListDefinition(sequence,
        [
            .. Enumerable.Range(0, 9).Select(i => (numbered
                ? new ListLevel(numbers[i % 3].Format, $"%{i + 1}{numbers[i % 3].Text}") { Alignment = numbers[i % 3].Format == NumberFormat.LowerRoman ? ParagraphAlignment.Right : ParagraphAlignment.Left }
                : new ListLevel(NumberFormat.Bullet, bullets[i % 3])) with
            {
                LeftIndent = 36 * (i + 1),
                FirstLineIndent = -18,
            }),
        ]);
    }

    /// <summary>¿Es una lista de números (y no de viñetas) en ese nivel?</summary>
    public bool IsNumbered(int level) => Level(level)?.Format is not (null or NumberFormat.Bullet or NumberFormat.None);
}

/// <summary>Pertenencia de un párrafo a una lista. <see cref="List"/> = 0 quita la del estilo.</summary>
public readonly record struct ListItem(int List, int Level)
{
    /// <summary>Sin lista, aunque el estilo tenga una.</summary>
    public static ListItem None { get; } = new(0, 0);
}

/// <summary>
/// Cuenta los elementos de lista en el orden del documento y da el número o viñeta de cada uno, como Word:
/// un elemento reinicia los niveles inferiores al suyo.
/// </summary>
public sealed class ListCounter(StyleSheet styles)
{
    /// <summary>
    /// Cuenta como PowerPoint: cada nivel sigue mientras no cambie su numeración ni lo corte un párrafo sin ella de su nivel
    /// o de uno superior.
    /// </summary>
    public bool OnSlides { get; init; }

    /// <summary>La numeración en curso de cada nivel de una diapositiva: su aspecto, y su último número.</summary>
    private readonly ((NumberFormat Format, string Text, int Start) Kind, int Count)?[] _slide = new ((NumberFormat, string, int), int)?[9];

    private (string Label, ListLevel Level)? NextOnSlide(Paragraph paragraph)
    {
        var item = styles.ListOf(paragraph);
        var level = item is { } own ? styles.Lists.GetValueOrDefault(own.List)?.Level(own.Level) : null;
        if (level is not null && paragraph.Inlines.IsEmpty)
        {
            return null; // A un párrafo vacío no se le pone viñeta ni número, y no cuenta.
        }

        var at = Math.Clamp(level is null ? styles.Resolve(paragraph.StyleId).Depth : item!.Value.Level, 0, 8);
        Array.Clear(_slide, at + 1, _slide.Length - at - 1);
        if (level is null or { Format: NumberFormat.Bullet or NumberFormat.None })
        {
            _slide[at] = null;
            return level is null ? null : (level.Format == NumberFormat.None ? string.Empty : level.Text, level);
        }

        var kind = (level.Format, level.Text, level.Start);
        var count = _slide[at] is var (current, last) && current == kind ? last + 1 : level.Start;
        _slide[at] = (kind, count);
        var counts = new int[9];
        counts[at] = count;
        return (Label(styles.Lists[item!.Value.List], level, counts), level);
    }

    private readonly Dictionary<int, int[]> _counters = [];

    /// <summary>
    /// Número o viñeta del párrafo y su nivel, o <c>null</c> si no está en una lista. Hay que llamarlo con
    /// todos los párrafos en orden.
    /// </summary>
    public (string Label, ListLevel Level)? Next(Paragraph paragraph)
    {
        if (OnSlides)
        {
            return NextOnSlide(paragraph);
        }

        if (styles.ListOf(paragraph) is not { } item || styles.Lists.GetValueOrDefault(item.List) is not { } list
            || list.Level(item.Level) is not { } level)
        {
            return null;
        }

        if (!_counters.TryGetValue(list.Sequence, out var counts))
        {
            counts = new int[9];
            for (var i = 0; i < counts.Length; i++)
            {
                counts[i] = (list.Level(i)?.Start ?? 1) - 1;
            }

            _counters[list.Sequence] = counts;
        }

        var at = Math.Clamp(item.Level, 0, 8);
        counts[at]++;
        for (var i = at + 1; i < counts.Length; i++)
        {
            counts[i] = (list.Level(i)?.Start ?? 1) - 1;
        }

        return (Label(list, level, counts), level);
    }

    private static string Label(ListDefinition list, ListLevel level, int[] counts)
    {
        if (level.Format == NumberFormat.None)
        {
            return string.Empty;
        }

        var text = new StringBuilder();
        for (var i = 0; i < level.Text.Length; i++)
        {
            if (level.Text[i] == '%' && i + 1 < level.Text.Length && level.Text[i + 1] is >= '1' and <= '9')
            {
                var n = level.Text[i + 1] - '1';
                var format = list.Level(n)?.Format ?? NumberFormat.Arabic;
                text.Append(Format(level.Legal && format is not NumberFormat.Bullet ? NumberFormat.Arabic : format, Math.Max(counts[n], 0)));
                i++;
            }
            else
            {
                text.Append(level.Text[i]);
            }
        }

        return text.ToString();
    }

    /// <summary>Un contador escrito en el formato dado.</summary>
    public static string Format(NumberFormat format, int value) => format switch
    {
        NumberFormat.DecimalZero => value.ToString("00", CultureInfo.InvariantCulture),
        NumberFormat.LowerLetter => Letters(value).ToLowerInvariant(),
        NumberFormat.UpperLetter => Letters(value),
        NumberFormat.LowerRoman => Roman(value).ToLowerInvariant(),
        NumberFormat.UpperRoman => Roman(value),
        NumberFormat.Dashed => string.Create(CultureInfo.InvariantCulture, $"- {value} -"),
        NumberFormat.Symbols => value <= 0 ? string.Empty : new string("*†‡§"[(value - 1) % 4], ((value - 1) / 4) + 1),
        NumberFormat.Bullet or NumberFormat.None => string.Empty,
        _ => value.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>A..Z, luego AA..ZZ, AAA... como Word.</summary>
    private static string Letters(int value)
    {
        if (value <= 0)
        {
            return string.Empty;
        }

        var letter = (char)('A' + ((value - 1) % 26));
        return new string(letter, ((value - 1) / 26) + 1);
    }

    private static string Roman(int value)
    {
        if (value is <= 0 or >= 4000)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        ReadOnlySpan<(int Value, string Text)> numerals =
        [
            (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"),
            (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I"),
        ];
        var text = new StringBuilder();
        foreach (var (amount, numeral) in numerals)
        {
            while (value >= amount)
            {
                text.Append(numeral);
                value -= amount;
            }
        }

        return text.ToString();
    }
}
