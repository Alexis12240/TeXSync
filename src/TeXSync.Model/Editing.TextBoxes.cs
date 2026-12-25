using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>Un cuadro de texto de la galería de Insertar › Cuadro de texto.</summary>
/// <param name="Use">Para qué sirve.</param>
/// <param name="Shape">El cuadro, vacío y con el formato de lo que se escriba en él.</param>
public sealed record TextBoxStyle(string Name, string Use, Shape Shape)
{
    /// <summary>El cuadro con un texto ya escrito, para enseñar cómo queda.</summary>
    public Shape With(string text) => Shape with
    {
        Blocks = [.. Shape.Blocks.Select(b => b is Paragraph { Inlines: [TextRun run, ..] } paragraph ? paragraph with { Inlines = [run with { Text = text }] } : b)],
    };
}

/// <summary>Los cuadros de texto que se pueden insertar.</summary>
public static partial class Editing
{
    public static ImmutableArray<TextBoxStyle> TextBoxStyles { get; } =
    [
        new("Simple", "Borde fino, para cualquier cosa", NewTextBox()),
        new("Sin borde", "Texto que se pone donde haga falta", NewTextBox() with { Fill = null, Line = null }),
        new("Redondeado", "Un aviso amable o una definición", Box("EAF1FB", ShapeLine) with { Geometry = ShapeGeometry.RoundedRectangle, LineWidth = 1 }),
        new("Con sombra", "Se despega un poco de la página", Box("FFFFFF", "BFC6D4") with { Effects = new ShapeEffects { Shadow = new ShapeShadow("000000", 0.35, 5, 3, 45) } }),
        new("Destacado", "Una idea que no debe pasarse por alto", Box("1F3A6E", null, new RunFormat(Bold: true, Size: 13, Color: "FFFFFF"), ParagraphAlignment.Center) with { TextAnchor = ShapeTextAnchor.Center }),
        new("Nota", "Un apunte o una advertencia", Box("FFF4CC", "D9A400") with { LineWidth = 1 }),
        new("Cita", "Una frase del texto, en grande", Box(null, null, new RunFormat(Italic: true, Size: 14, Color: ShapeLine), ParagraphAlignment.Center,
            new BorderSet(Top: new Border(BorderStyle.Solid, 1.5, ShapeLine), Bottom: new Border(BorderStyle.Solid, 1.5, ShapeLine))) with { TextAnchor = ShapeTextAnchor.Center }),
        new("Barra lateral", "Una columna aparte, a lo alto de la página", Box("EEF0F4", null) with { Height = Length.FromInches(4), PaddingLeft = Length.FromInches(0.15), PaddingRight = Length.FromInches(0.15), PaddingTop = Length.FromInches(0.15) }),
        new("Vertical", "El texto sube de abajo arriba", NewTextBox() with { Width = Length.FromInches(0.6), Height = Length.FromInches(2), TextAngle = 270 }),
    ];

    private static Shape Box(string? fill, string? line, RunFormat format = default, ParagraphAlignment? alignment = null, BorderSet? borders = null) => NewTextBox() with
    {
        Fill = fill,
        Line = line,
        Blocks = [new Paragraph(null, [new TextRun(string.Empty, format)]) { Alignment = alignment, Format = new ParagraphFormat { Borders = borders } }],
    };
}
