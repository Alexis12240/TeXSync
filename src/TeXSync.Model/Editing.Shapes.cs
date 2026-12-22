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
    public static Shape NewWordArt(string text) => NewWordArt(text, WordArtStyles[0].Format);

    /// <summary>Un WordArt nuevo con el aspecto de <paramref name="format"/> (uno de <see cref="WordArtStyles"/>, por ejemplo).</summary>
    public static Shape NewWordArt(string text, RunFormat format) =>
        new(Length.FromInches(4), Length.FromInches(0.9), [new Paragraph(null, [new TextRun(text, format)]) { Alignment = ParagraphAlignment.Center }])
        {
            TextAnchor = ShapeTextAnchor.Center,
            Floating = Floating(TextWrap.InFrontOfText),
        };

    /// <summary>Un gráfico nuevo de la clase dada, en línea con el texto y con los datos de ejemplo de Word.</summary>
    public static Shape NewChart(ChartKind kind) =>
        new(Length.FromInches(6), Length.FromInches(3.5), []) { Chart = Chart.Sample(kind), Line = null, Fill = null };

    /// <summary>
    /// Un SmartArt nuevo, la lista de bloques básica de Word: un bloque por texto, en filas que llenan el marco. Los
    /// bloques se pueden añadir y quitar después (<see cref="Shape.WithDiagramItems"/>).
    /// </summary>
    public static Shape NewSmartArt(IReadOnlyList<string> texts)
    {
        ArgumentNullException.ThrowIfNull(texts);

        // Los cinco bloques de la lista de Word (dos filas: tres y dos), y de ahí a los que haya.
        Shape Block(int item, double x, double y) =>
            new(Length.FromPoints(135), Length.FromPoints(81),
                [new Paragraph(null, [new TextRun("Texto", new RunFormat(Size: 37))]) { Alignment = ParagraphAlignment.Center }])
            {
                X = Length.FromPoints(x),
                Y = Length.FromPoints(y),
                Fill = ShapeFill,
                Line = "FFFFFF",
                LineWidth = 1.5,
                TextColor = "FFFFFF",
                TextAnchor = ShapeTextAnchor.Center,
                PaddingLeft = Length.FromPoints(11.1),
                PaddingTop = Length.FromPoints(11.1),
                PaddingRight = Length.FromPoints(11.1),
                PaddingBottom = Length.FromPoints(11.1),
                DiagramItem = item,
            };

        var list = new Shape(Length.FromInches(6), Length.FromInches(3.5), [])
        {
            Line = null,
            Fill = null,
            Diagram = [Block(0, 0, 38.25), Block(1, 148.5, 38.25), Block(2, 297, 38.25), Block(3, 74.25, 132.75), Block(4, 222.75, 132.75)],
        };
        return list.WithDiagramItems(texts.Count == 0 ? ["Texto"] : texts);
    }

    /// <summary>Los estilos de la galería de WordArt: relleno, contorno y degradado de las letras, en negrita de 36 puntos.</summary>
    public static IReadOnlyList<(string Name, RunFormat Format)> WordArtStyles { get; } =
    [
        ("Relleno azul", new RunFormat(Bold: true, Size: 36, Color: ShapeFill)),
        ("Relleno blanco, contorno azul", new RunFormat(Bold: true, Size: 36, Color: "FFFFFF", Outline: ShapeLine)),
        ("Relleno negro, contorno gris", new RunFormat(Bold: true, Size: 36, Color: "262626", Outline: "A5A5A5")),
        ("Degradado azul", new RunFormat(Bold: true, Size: 36, Color: ShapeLine, Gradient: "9DC3E6")),
        ("Degradado naranja", new RunFormat(Bold: true, Size: 36, Color: "C55A11", Gradient: "FFD966", Outline: "843C0C")),
    ];

    /// <summary>Inserta la forma en el cursor; devuelve el documento y la posición de después de ella.</summary>
    public static (Document Document, TextPosition Caret) InsertShape(this Document document, TextPosition at, Shape shape) =>
        document.InsertInline(at, new PreservedInline("r:drawing", string.Empty) { Shape = shape });

    private static FloatingPlacement Floating(TextWrap wrap) =>
        new(AnchorFrame.Column, default(Length), PositionAlignment.None, AnchorFrame.Paragraph, default(Length), PositionAlignment.None, wrap);
}
