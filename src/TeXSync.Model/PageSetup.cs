namespace TeXSync.Model;

public enum PageOrientation
{
    Portrait,
    Landscape,
}

/// <summary>Márgenes de página. Arriba y abajo pueden ser negativos (el texto no empuja el encabezado).</summary>
public readonly record struct PageMargins(Length Top, Length Right, Length Bottom, Length Left, Length Header, Length Footer, Length Gutter);

/// <summary>Configuración de la página del documento (la de su última sección).</summary>
public sealed record PageSetup(Length Width, Length Height, PageOrientation Orientation, PageMargins Margins) : Node
{
    /// <summary>Carta (8,5 × 11 in) con márgenes de 1 in: lo que usa Word si el archivo no dice nada.</summary>
    public static PageSetup Default { get; } = new(
        Length.FromInches(8.5),
        Length.FromInches(11),
        PageOrientation.Portrait,
        new PageMargins(Length.FromInches(1), Length.FromInches(1), Length.FromInches(1), Length.FromInches(1),
            Length.FromInches(0.5), Length.FromInches(0.5), Length.Zero));

    /// <summary>
    /// Misma página en otra orientación: como Word, intercambia ancho y alto y gira los márgenes un cuarto
    /// de vuelta (el izquierdo pasa a ser el superior).
    /// </summary>
    public PageSetup WithOrientation(PageOrientation orientation)
    {
        if (orientation == Orientation)
        {
            return this;
        }

        var m = Margins;
        return this with
        {
            Width = Height,
            Height = Width,
            Orientation = orientation,
            Margins = orientation == PageOrientation.Landscape
                ? m with { Top = m.Left, Right = m.Top, Bottom = m.Right, Left = m.Bottom }
                : m with { Top = m.Right, Right = m.Bottom, Bottom = m.Left, Left = m.Top },
        };
    }

    /// <summary>Otro tamaño de papel (dado en vertical), conservando la orientación.</summary>
    public PageSetup WithPaper(Length width, Length height)
    {
        var (shortSide, longSide) = width < height ? (width, height) : (height, width);
        return Orientation == PageOrientation.Landscape
            ? this with { Width = longSide, Height = shortSide }
            : this with { Width = shortSide, Height = longSide };
    }

    protected override ulong ContentFingerprint
    {
        get
        {
            var m = Margins;
            return new Fnv64().Add("page").Add((ulong)Width.Emu).Add((ulong)Height.Emu).Add((ulong)Orientation)
                .Add((ulong)m.Top.Emu).Add((ulong)m.Right.Emu).Add((ulong)m.Bottom.Emu).Add((ulong)m.Left.Emu)
                .Add((ulong)m.Header.Emu).Add((ulong)m.Footer.Emu).Add((ulong)m.Gutter.Emu).Value;
        }
    }
}
