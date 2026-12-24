namespace TeXSync.Model;

/// <summary>Atributos que un texto quita aunque los dé su estilo (<c>&lt;w:b w:val="0"/&gt;</c>).</summary>
[Flags]
public enum RunToggles
{
    /// <summary>Ninguno.</summary>
    None = 0,

    /// <summary>Negritas.</summary>
    Bold = 1,

    /// <summary>Cursiva.</summary>
    Italic = 2,

    /// <summary>Subrayado.</summary>
    Underline = 4,

    /// <summary>Tachado.</summary>
    Strike = 8,

    /// <summary>Versalitas.</summary>
    SmallCaps = 16,

    /// <summary>Mayúsculas.</summary>
    AllCaps = 32,
}

/// <summary>
/// Letra que da un estilo de carácter, o la parte de la de un estilo de párrafo que <see cref="ParagraphStyle"/> no
/// recoge. Lo que no define es <c>null</c>. Se ve, pero no se edita; al guardar se conserva el estilo original.
/// </summary>
public sealed record CharacterLook
{
    /// <summary>Tipo de letra.</summary>
    public string? Font { get; init; }

    /// <summary>Tamaño en puntos.</summary>
    public double? Size { get; init; }

    /// <summary>Color en RGB hexadecimal.</summary>
    public string? Color { get; init; }

    /// <summary>Negritas.</summary>
    public bool? Bold { get; init; }

    /// <summary>Cursiva.</summary>
    public bool? Italic { get; init; }

    /// <summary>Subrayado; <c>null</c> si no lo dice y <see cref="NoUnderline"/> si lo quita.</summary>
    public UnderlineKind? Underline { get; init; }

    /// <summary>Quita el subrayado.</summary>
    public bool NoUnderline { get; init; }

    /// <summary>Tachado.</summary>
    public bool? Strike { get; init; }

    /// <summary>Versalitas.</summary>
    public bool? SmallCaps { get; init; }

    /// <summary>Mayúsculas.</summary>
    public bool? AllCaps { get; init; }

    /// <summary>Texto oculto.</summary>
    public bool? Hidden { get; init; }

    /// <summary>Subíndice o superíndice.</summary>
    public ScriptPosition? Script { get; init; }

    /// <summary>Espacio entre letras, en puntos.</summary>
    public double? LetterSpacing { get; init; }

    /// <summary>Ancho de las letras respecto al suyo.</summary>
    public double? LetterScale { get; init; }

    /// <summary>Puntos que sube de la línea base.</summary>
    public double? Raise { get; init; }

    /// <summary>Tamaño en puntos desde el que se ajusta el espacio entre pares de letras; 0 no lo ajusta.</summary>
    public double? KernFrom { get; init; }

    /// <summary>
    /// El formato con el que se ve un texto: el suyo y, en lo que no dice, el de su estilo de carácter
    /// (<paramref name="character"/>) y el de su párrafo. Las negritas y la cursiva de los dos estilos se anulan entre sí, como en Word.
    /// </summary>
    internal static RunFormat Shown(RunFormat format, ParagraphStyle style, CharacterLook? character)
    {
        var text = style.Text;
        bool On(bool direct, RunToggles toggle, bool below) => direct || (below && !format.Off.HasFlag(toggle));
        var bold = On(format.Bold, RunToggles.Bold, style.Bold ^ (character?.Bold == true));
        var italic = On(format.Italic, RunToggles.Italic, style.Italic ^ (character?.Italic == true));
        var underline = character is { NoUnderline: true } ? null : character?.Underline ?? text?.Underline;
        return format with
        {
            Style = null,
            Off = (bold ? 0 : RunToggles.Bold) | (italic ? 0 : RunToggles.Italic),
            Bold = bold,
            Italic = italic,
            Font = format.Font ?? character?.Font,
            Size = format.Size ?? character?.Size,
            Color = format.Color ?? character?.Color,
            Underline = On(format.Underline, RunToggles.Underline, underline is not null),
            UnderlineKind = format.Underline ? format.UnderlineKind : underline ?? format.UnderlineKind,
            Strike = On(format.Strike, RunToggles.Strike, character?.Strike ?? text?.Strike ?? false),
            SmallCaps = On(format.SmallCaps, RunToggles.SmallCaps, character?.SmallCaps ?? text?.SmallCaps ?? false),
            AllCaps = On(format.AllCaps, RunToggles.AllCaps, character?.AllCaps ?? text?.AllCaps ?? false),
            Hidden = format.Hidden || (character?.Hidden ?? text?.Hidden ?? false),
            Script = format.Script != ScriptPosition.Normal ? format.Script : character?.Script ?? ScriptPosition.Normal,
            LetterSpacing = format.LetterSpacing ?? character?.LetterSpacing ?? text?.LetterSpacing,
            LetterScale = format.LetterScale ?? character?.LetterScale ?? text?.LetterScale,
            Raise = format.Raise ?? character?.Raise ?? text?.Raise,
            KernFrom = format.KernFrom ?? character?.KernFrom,
        };
    }
}
