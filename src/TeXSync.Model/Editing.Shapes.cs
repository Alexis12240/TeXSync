namespace TeXSync.Model;

/// <summary>Formas y cuadros de texto nuevos, como Insertar › Formas y Cuadro de texto de Word.</summary>
public static partial class Editing
{
    /// <summary>Relleno de las formas nuevas.</summary>
    public const string ShapeFill = "3E7CB1";

    /// <summary>Contorno de las formas nuevas y de las líneas.</summary>
    public const string ShapeLine = "2B5A82";

    /// <summary>
    /// Una forma nueva, flotante delante del texto donde está el cursor: 1,5 × 1 pulgadas con el relleno y el contorno
    /// de TeXSync; una línea, 2 pulgadas sin relleno. Tiene un párrafo vacío para escribir en ella, como en Word.
    /// </summary>
    public static Shape NewShape(ShapeGeometry geometry)
    {
        var line = geometry == ShapeGeometry.Line;
        return new Shape(Length.FromInches(line ? 2 : 1.5), Length.FromInches(line ? 0 : 1), line ? [] : [new Paragraph(null, [new TextRun(string.Empty)]) { Alignment = ParagraphAlignment.Center }])
        {
            Geometry = geometry,
            Fill = line ? null : ShapeFill,
            Line = ShapeLine,
            LineWidth = line ? 1.5 : 1,
            TextColor = line ? null : "FFFFFF",
            TextAnchor = ShapeTextAnchor.Center,
            Floating = Floating(TextWrap.InFrontOfText),
        };
    }

    /// <summary>Un cuadro de texto nuevo: 2 × 1 pulgadas, blanco con borde negro fino y el texto alrededor, como en Word.</summary>
    public static Shape NewTextBox() =>
        new(Length.FromInches(2), Length.FromInches(1), [new Paragraph(null, [new TextRun(string.Empty)])])
        {
            Fill = "FFFFFF",
            Line = "000000",
            Floating = Floating(TextWrap.Square),
        };

    /// <summary>
    /// Un WordArt nuevo: un cuadro sin relleno ni borde con el texto grande, en negrita y con el color de las formas,
    /// listo para escribir encima, como Insertar › WordArt.
    /// </summary>
    public static Shape NewWordArt(string text) =>
        new(Length.FromInches(4), Length.FromInches(0.9), [new Paragraph(null, [new TextRun(text, new RunFormat(Bold: true, Size: 36, Color: ShapeFill))]) { Alignment = ParagraphAlignment.Center }])
        {
            TextAnchor = ShapeTextAnchor.Center,
            Floating = Floating(TextWrap.InFrontOfText),
        };

    /// <summary>Inserta la forma en el cursor; devuelve el documento y la posición de después de ella.</summary>
    public static (Document Document, TextPosition Caret) InsertShape(this Document document, TextPosition at, Shape shape) =>
        document.InsertInline(at, new PreservedInline("r:drawing", string.Empty) { Shape = shape });

    private static FloatingPlacement Floating(TextWrap wrap) =>
        new(AnchorFrame.Column, default(Length), PositionAlignment.None, AnchorFrame.Paragraph, default(Length), PositionAlignment.None, wrap);
}
