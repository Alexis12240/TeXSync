using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>Contorno de una forma de dibujo (<c>a:prstGeom</c>).</summary>
public enum ShapeGeometry
{
    Rectangle,
    RoundedRectangle,
    Ellipse,
    Triangle,
    RightTriangle,
    Diamond,
    RightArrow,
    LeftArrow,
    UpArrow,
    DownArrow,

    /// <summary>Línea o conector recto, de una esquina de su caja a la opuesta.</summary>
    Line,
}

/// <summary>Dónde va el texto de una forma a lo alto.</summary>
public enum ShapeTextAnchor
{
    Top,
    Center,
    Bottom,
}

/// <summary>
/// Forma de dibujo de Word: un cuadro de texto, una forma (rectángulo, elipse, flecha, línea...) con o sin texto,
/// o un grupo de formas. Las medidas van en unidades de longitud; los colores, en RGB hexadecimal.
/// </summary>
/// <param name="Width">Ancho de su caja.</param>
/// <param name="Height">Alto de su caja.</param>
/// <param name="Blocks">Texto de dentro; vacío si no tiene.</param>
public sealed record Shape(Length Width, Length Height, ImmutableArray<Block> Blocks)
{
    public ShapeGeometry Geometry { get; init; }

    /// <summary>Colocación si flota; <c>null</c> si va en línea con el texto o dentro de un grupo.</summary>
    public FloatingPlacement? Floating { get; init; }

    /// <summary>Posición dentro de su grupo, desde la esquina superior izquierda del grupo.</summary>
    public Length X { get; init; }

    /// <summary>Posición dentro de su grupo, desde la esquina superior izquierda del grupo.</summary>
    public Length Y { get; init; }

    /// <summary>Formas de un grupo; vacío si es una sola forma.</summary>
    public ImmutableArray<Shape> Children { get; init; } = [];

    /// <summary>Color de relleno; <c>null</c> = sin relleno.</summary>
    public string? Fill { get; init; }

    /// <summary>Color del contorno; <c>null</c> = sin contorno.</summary>
    public string? Line { get; init; }

    /// <summary>Grosor del contorno, en puntos.</summary>
    public double LineWidth { get; init; } = 0.75;

    /// <summary>Punta de flecha al principio de una línea.</summary>
    public bool HeadArrow { get; init; }

    /// <summary>Punta de flecha al final de una línea.</summary>
    public bool TailArrow { get; init; }

    /// <summary>Volteada en horizontal (una línea va de la esquina superior derecha a la inferior izquierda).</summary>
    public bool FlipHorizontal { get; init; }

    /// <summary>Volteada en vertical.</summary>
    public bool FlipVertical { get; init; }

    /// <summary>Color del texto que no dice el suyo (el del estilo de la forma); <c>null</c> = el del documento.</summary>
    public string? TextColor { get; init; }

    public ShapeTextAnchor TextAnchor { get; init; }

    public Length PaddingLeft { get; init; } = Length.FromInches(0.1);

    public Length PaddingTop { get; init; } = Length.FromInches(0.05);

    public Length PaddingRight { get; init; } = Length.FromInches(0.1);

    public Length PaddingBottom { get; init; } = Length.FromInches(0.05);

    /// <summary>
    /// Instantánea opaca del formato del que viene la forma; le permite reescribirla al editar su texto,
    /// agruparla o desagruparla. Es <c>null</c> en un grupo, que se rehace con las de sus formas.
    /// </summary>
    public object? Source { get; init; }

    /// <summary>Huella del texto de la forma y de las de su grupo: cambia en cuanto se edita alguno.</summary>
    public ulong TextFingerprint
    {
        get
        {
            var hash = new Fnv64().Add("txt");
            foreach (var block in Blocks)
            {
                hash = hash.Add(block.Fingerprint);
            }

            foreach (var child in Children)
            {
                hash = hash.Add(child.TextFingerprint);
            }

            return hash.Value;
        }
    }
}
