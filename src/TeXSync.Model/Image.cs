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
public sealed record Image(string ResourceId, Length Width, Length Height, FloatingPlacement? Floating = null) : Inline
{
    public override string PlainText => string.Empty;

    protected override ulong ContentFingerprint
    {
        get
        {
            var hash = new Fnv64().Add("img").Add(ResourceId).Add((ulong)Width.Emu).Add((ulong)Height.Emu);
            if (Floating is { } f)
            {
                hash = hash.Add((ulong)f.HorizontalFrame).Add(f.OffsetX is { } x ? (ulong)x.Emu : ulong.MaxValue).Add((ulong)f.AlignX)
                    .Add((ulong)f.VerticalFrame).Add(f.OffsetY is { } y ? (ulong)y.Emu : ulong.MaxValue).Add((ulong)f.AlignY)
                    .Add((ulong)f.Wrap);
            }

            return hash.Value;
        }
    }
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
    TextWrap Wrap);
