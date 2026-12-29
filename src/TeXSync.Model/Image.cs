using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>
/// Imagen dentro de un párrafo. Sus bytes están en <see cref="Document.Resources"/> bajo
/// <see cref="ResourceId"/>. Cambiar el tamaño o la posición solo reescribe esas medidas; el resto de la
/// definición original (recorte, efectos, texto alternativo...) se conserva intacto.
/// </summary>
/// <param name="ResourceId">Identificador del recurso con los bytes de la imagen.</param>
/// <param name="Width">Ancho mostrado.</param>
/// <param name="Height">Alto mostrado.</param>
/// <param name="Floating">Colocación flotante; <c>null</c> si la imagen va en línea con el texto.</param>
/// <param name="Crop">Recorte de la imagen original; <c>null</c> si se muestra entera.</param>
public sealed record Image(string ResourceId, Length Width, Length Height, FloatingPlacement? Floating = null, ImageCrop? Crop = null) : Inline
{
    /// <summary>
    /// Cómo se ve si no es la imagen sola en su rectángulo: su contorno, línea, giro, volteo, efectos y correcciones de color,
    /// en una forma. Lo conserva el formato del que viene: de ella solo cuentan en la huella la línea y la sombra, que se cambian
    /// con <see cref="Editing.WithFrame"/>.
    /// </summary>
    public Shape? Frame { get; init; }

    /// <summary>La misma imagen como forma de un grupo.</summary>
    public Shape AsShape() => (Frame ?? new Shape(Width, Height, []) { Line = null, Fill = null }) with { Picture = ResourceId, Crop = Crop, Width = Width, Height = Height };

    public override string PlainText => string.Empty;

    /// <summary>Formato de su fragmento de texto: pide el alto de la letra a su línea y la sube o la baja. No forma parte de la huella.</summary>
    public RunFormat Format { get; init; }

    /// <summary>Lo que sobresalen sus efectos por cada lado si va en línea: su renglón les hace sitio. Tampoco forma parte de la huella.</summary>
    public WrapMargins Room { get; init; }

    /// <summary>Borde de su fragmento de texto, que la rodea y ocupa sitio. Tampoco forma parte de la huella.</summary>
    public Border? Border { get; init; }

    protected override ulong ContentFingerprint
    {
        get
        {
            var hash = new Fnv64().Add("img").Add(ResourceId).Add((ulong)Width.Emu).Add((ulong)Height.Emu);
            hash = Crop is { } crop ? crop.Add(hash) : hash;
            if (Frame is { } frame)
            {
                hash = hash.Add(ShapePaint.LineFingerprint(frame)).Add(frame.Effects?.Shadow is not null);
            }

            return FloatingPlacement.Add(hash, Floating).Value;
        }
    }
}

/// <summary>
/// Parte de la imagen original que se recorta por cada lado, como fracción de su ancho o alto (0,25 = una
/// cuarta parte). Un valor negativo añade margen vacío en ese lado.
/// </summary>
public readonly record struct ImageCrop(double Left, double Top, double Right, double Bottom)
{
    /// <summary>Añade el recorte a la huella de quien lo lleva.</summary>
    internal Fnv64 Add(Fnv64 hash) => hash.Add(BitConverter.DoubleToUInt64Bits(Left)).Add(BitConverter.DoubleToUInt64Bits(Top))
        .Add(BitConverter.DoubleToUInt64Bits(Right)).Add(BitConverter.DoubleToUInt64Bits(Bottom));
}

/// <summary>Referencia desde la que se mide la posición de un objeto flotante.</summary>
public enum AnchorFrame
{
    Page,
    Margin,
    Column,
    Paragraph,
    Line,
    Character,
    Other,

    /// <summary>El margen izquierdo de la página, desde su borde hasta el texto; los otros tres, igual.</summary>
    LeftMargin,
    RightMargin,
    TopMargin,
    BottomMargin,
}

/// <summary>Alineación relativa al marco cuando no hay desplazamiento explícito.</summary>
public enum PositionAlignment
{
    None,

    /// <summary>Izquierda o arriba.</summary>
    Start,
    Center,

    /// <summary>Derecha o abajo.</summary>
    End,
    Inside,
    Outside,
}

/// <summary>Cómo fluye el texto alrededor de un objeto flotante.</summary>
public enum TextWrap
{
    InFrontOfText,
    BehindText,
    Square,
    Tight,
    Through,
    TopAndBottom,
}

/// <summary>Por qué lados escribe el texto que rodea un objeto.</summary>
public enum WrapSide
{
    Both,
    Left,
    Right,

    /// <summary>Solo por el más ancho.</summary>
    Largest,
}

/// <summary>Distancia entre un objeto flotante y el texto que lo rodea, a cada lado.</summary>
public readonly record struct WrapMargins(Length Left, Length Top, Length Right, Length Bottom);

/// <summary>
/// Posición de una imagen flotante. Cada eje usa un desplazamiento desde su marco o, si es <c>null</c>,
/// una alineación dentro de él.
/// </summary>
public sealed record FloatingPlacement(
    AnchorFrame HorizontalFrame,
    Length? OffsetX,
    PositionAlignment AlignX,
    AnchorFrame VerticalFrame,
    Length? OffsetY,
    PositionAlignment AlignY,
    TextWrap Wrap)
{
    /// <summary>
    /// Orden de apilado (<c>relativeHeight</c>): un objeto con un número mayor se dibuja encima de los demás.
    /// Los que van detrás del texto se apilan entre sí con el mismo número.
    /// </summary>
    public long Order { get; init; }

    /// <summary>Distancia al texto, con lo que sobresalen sus efectos; <c>null</c> si es la de siempre. Como lo que sigue, no forma parte de la huella: se ve, pero aún no se edita.</summary>
    public WrapMargins? Distance { get; init; }

    /// <summary>Lados por los que escribe el texto.</summary>
    public WrapSide Side { get; init; }

    /// <summary>Contorno del ajuste estrecho o transparente, en fracciones de su ancho y su alto; vacío si es su rectángulo.</summary>
    public ImmutableArray<(double X, double Y)> Outline { get; init; } = [];

    /// <summary>Añade la colocación (o su ausencia) a la huella de quien la lleva.</summary>
    internal static Fnv64 Add(Fnv64 hash, FloatingPlacement? placement) => placement is not { } f
        ? hash.Add(ulong.MaxValue)
        : hash.Add((ulong)f.HorizontalFrame).Add(f.OffsetX is { } x ? (ulong)x.Emu : ulong.MaxValue).Add((ulong)f.AlignX)
            .Add((ulong)f.VerticalFrame).Add(f.OffsetY is { } y ? (ulong)y.Emu : ulong.MaxValue).Add((ulong)f.AlignY)
            .Add((ulong)f.Wrap).Add((ulong)f.Order);
}
