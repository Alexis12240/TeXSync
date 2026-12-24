namespace TeXSync.Model;

public enum PageOrientation
{
    Portrait,
    Landscape,
}

/// <summary>Dónde queda el texto de una página que no la llena, entre sus márgenes (<c>w:vAlign</c>).</summary>
public enum PageAlignment
{
    Top,
    Center,

    /// <summary>Las páginas llenas reparten entre los párrafos lo que les sobra.</summary>
    Justify,
    Bottom,
}

/// <summary>Márgenes de página. Arriba y abajo pueden ser negativos (el texto no empuja el encabezado).</summary>
public readonly record struct PageMargins(Length Top, Length Right, Length Bottom, Length Left, Length Header, Length Footer, Length Gutter);

/// <summary>A qué parte del documento se aplica un cambio de página, como Aplicar a de Word.</summary>
public enum PageScope
{
    Section,

    /// <summary>Del cursor en adelante, que pasa a ser otra sección.</summary>
    Onwards,
    Document,
}

/// <summary>Cómo se encuadernan las páginas: un ajuste de todo el documento, como en Word.</summary>
/// <param name="Mirrored">
/// Márgenes simétricos (<c>w:mirrorMargins</c>), para imprimir a dos caras: el izquierdo es el interior y el derecho, el
/// exterior, así que en las páginas pares se cambian de lado, también el de encuadernación.
/// </param>
/// <param name="GutterAtTop">El margen de encuadernación va arriba (<c>w:gutterAtTop</c>) y no en el lado interior.</param>
public readonly record struct PageBinding(bool Mirrored = false, bool GutterAtTop = false)
{
    /// <summary>En esta página el margen interior está a la derecha.</summary>
    public bool Swaps(int page) => Mirrored && page % 2 == 0;
}

/// <summary>
/// Borde de página. Cada lado está a <c>Space</c> puntos del borde del papel si <see cref="FromPageEdge"/>, o
/// por fuera del texto (desde el margen) si no.
/// </summary>
public sealed record PageBorders(BorderSet Sides, bool FromPageEdge, double TopSpace, double RightSpace, double BottomSpace, double LeftSpace);

/// <summary>Cuándo vuelven a empezar los números de línea.</summary>
public enum LineNumberRestart
{
    NewPage,
    NewSection,
    Continuous,
}

/// <summary>
/// Números de línea de una sección (<c>w:lnNumType</c>), en el margen izquierdo junto a cada línea del cuerpo.
/// </summary>
/// <param name="CountBy">Se muestra uno de cada tantos (1 = todos).</param>
/// <param name="Start">Primer número.</param>
/// <param name="Distance">Distancia del número al texto; <c>null</c> = automática (0,25 in).</param>
public sealed record LineNumbering(int CountBy = 1, int Start = 1, LineNumberRestart Restart = LineNumberRestart.NewPage, Length? Distance = null);

/// <summary>
/// Columnas de texto de una sección, como Disposición › Columnas de Word: el texto llena una antes de pasar a la
/// siguiente.
/// </summary>
/// <param name="Count">Número de columnas, de 2 en adelante.</param>
/// <param name="Spacing">Espacio entre columnas.</param>
/// <param name="Separator">Línea entre columnas.</param>
public sealed record TextColumns(int Count, Length Spacing, bool Separator = false)
{
    /// <summary>Ancho y espacio posterior de cada columna cuando no son iguales; vacío si lo son.</summary>
    public System.Collections.Immutable.ImmutableArray<(Length Width, Length Space)> Widths { get; init; } = [];

    /// <summary>El espacio entre columnas que pone Word: 0,5 in.</summary>
    public static Length DefaultSpacing => Length.FromInches(0.5);

    public bool Equals(TextColumns? other) => other is not null && Count == other.Count && Spacing == other.Spacing && Separator == other.Separator && Widths.SequenceEqual(other.Widths);

    public override int GetHashCode() => HashCode.Combine(Count, Spacing, Separator, Widths.Length);
}

/// <summary>Lo que separa el número del capítulo del de la página.</summary>
public enum ChapterSeparator
{
    Hyphen,
    Period,
    Colon,
    EmDash,
    EnDash,
}

/// <summary>
/// Numeración de las páginas de una sección (<c>w:pgNumType</c>), como Formato de los números de página de Word.
/// </summary>
/// <param name="Format">Cómo se escribe el número.</param>
/// <param name="Start">Número de su primera página; <c>null</c> continúa desde la sección anterior.</param>
/// <param name="ChapterLevel">Nivel del título (1 a 9) cuyo número va delante, como 2-1; <c>null</c> si no se incluye el capítulo.</param>
public sealed record PageNumbering(NumberFormat Format = NumberFormat.Arabic, int? Start = null, int? ChapterLevel = null, ChapterSeparator Separator = ChapterSeparator.Hyphen)
{
    /// <summary>La de Word si la sección no dice nada: 1, 2, 3..., a continuación de la anterior.</summary>
    public static PageNumbering Default { get; } = new();

    /// <summary>El número de una página con su formato y, si se incluye, el del capítulo.</summary>
    public string Text(int page, string? chapter = null) =>
        ChapterLevel is not null && !string.IsNullOrEmpty(chapter)
            ? chapter + Separator switch { ChapterSeparator.Period => ".", ChapterSeparator.Colon => ":", ChapterSeparator.EmDash => "\u2014", ChapterSeparator.EnDash => "\u2013", _ => "-" } + ListCounter.Format(Format, page)
            : ListCounter.Format(Format, page);
}

/// <summary>Cuándo vuelve a empezar la cuenta de las notas.</summary>
public enum NoteRestart
{
    Continuous,
    EachSection,
    EachPage,
}

/// <summary>
/// Numeración de las notas al pie o al final de una sección (<c>w:footnotePr</c>, <c>w:endnotePr</c>), como el cuadro Notas
/// al pie y notas al final de Word.
/// </summary>
/// <param name="Format">Cómo se escribe el número.</param>
/// <param name="Start">Número de la primera nota, o de la primera de la sección si reinicia en ella. Por página siempre es 1.</param>
public sealed record NoteNumbering(NumberFormat Format, int Start = 1, NoteRestart Restart = NoteRestart.Continuous)
{
    /// <summary>Las del pie si el archivo no dice nada: 1, 2, 3...</summary>
    public static NoteNumbering Footnotes { get; } = new(NumberFormat.Arabic);

    /// <summary>Las del final si el archivo no dice nada: i, ii, iii...</summary>
    public static NoteNumbering Endnotes { get; } = new(NumberFormat.LowerRoman);

    /// <summary>
    /// Por dónde va la cuenta antes de la primera nota de la sección. Como en Word, sin reinicio cuenta el orden de la nota en
    /// todo el documento, aunque una sección de en medio haya empezado de nuevo.
    /// </summary>
    /// <param name="earlier">Las notas de las secciones anteriores.</param>
    public int CountBefore(int earlier) => Restart switch
    {
        NoteRestart.EachSection => Start - 1,
        NoteRestart.EachPage => 0,
        _ => earlier + Start - 1,
    };
}

/// <summary>Configuración de la página del documento (la de su última sección).</summary>
public sealed record PageSetup(Length Width, Length Height, PageOrientation Orientation, PageMargins Margins) : Node
{
    /// <summary>Borde de página; <c>null</c> si no tiene. Aún no se edita: al guardar se conserva el original.</summary>
    public PageBorders? Borders { get; init; }

    /// <summary>Números de línea de la sección; <c>null</c> si no tiene.</summary>
    public LineNumbering? LineNumbers { get; init; }

    /// <summary>Columnas de texto de la sección; <c>null</c> si tiene una sola.</summary>
    public TextColumns? Columns { get; init; }

    /// <summary>Alineación vertical del texto en las páginas de la sección, como la de una portada centrada.</summary>
    public PageAlignment VerticalAlignment { get; init; }

    /// <summary>Formato y comienzo de los números de página de la sección.</summary>
    public PageNumbering Numbering { get; init; } = PageNumbering.Default;

    /// <summary>Numeración de las notas al pie de la sección.</summary>
    public NoteNumbering Footnotes { get; init; } = NoteNumbering.Footnotes;

    /// <summary>Numeración de las notas al final a las que llama la sección.</summary>
    public NoteNumbering Endnotes { get; init; } = NoteNumbering.Endnotes;

    /// <summary>
    /// Fondo y maqueta de la diapositiva que es esta página; <c>null</c> en una página de texto. No forma parte de la
    /// huella: se ve, pero no se edita aquí.
    /// </summary>
    public SlideSheet? Slide { get; init; }

    /// <summary>Carta (8,5 × 11 in) con márgenes de 1 in: lo que usa Word si el archivo no dice nada.</summary>
    public static PageSetup Default { get; } = new(
        Length.FromInches(8.5),
        Length.FromInches(11),
        PageOrientation.Portrait,
        new PageMargins(Length.FromInches(1), Length.FromInches(1), Length.FromInches(1), Length.FromInches(1),
            Length.FromInches(0.5), Length.FromInches(0.5), Length.Zero));

    /// <summary>Países que usan papel Carta en lugar de A4 (códigos ISO 3166 de dos letras).</summary>
    private static readonly HashSet<string> LetterRegions = new(StringComparer.OrdinalIgnoreCase)
    {
        "US", "CA", "MX", "PR", "PH", "CL", "CO", "VE", "CR", "GT", "SV", "NI", "PA", "DO", "BZ",
    };

    /// <summary>
    /// Página de un documento nuevo en una región: Carta en América del Norte y parte de Latinoamérica, A4 en el
    /// resto; con los márgenes de Word (1 in, encabezado y pie a 0,5 in).
    /// </summary>
    /// <param name="region">Código ISO 3166 de dos letras (por ejemplo <c>MX</c> o <c>ES</c>).</param>
    public static PageSetup ForRegion(string region) =>
        LetterRegions.Contains(region) ? Default : Default.WithPaper(Length.FromPoints(595.3), Length.FromPoints(841.9)); // A4 en veinteavos de punto, como Word.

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

    /// <summary>Ancho del texto: el de la página sin los márgenes ni el de encuadernación.</summary>
    public Length TextWidth(PageBinding binding = default) => Width - Margins.Left - Margins.Right - (binding.GutterAtTop ? Length.Zero : Margins.Gutter);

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
            var hash = new Fnv64().Add("page").Add((ulong)Width.Emu).Add((ulong)Height.Emu).Add((ulong)Orientation)
                .Add((ulong)m.Top.Emu).Add((ulong)m.Right.Emu).Add((ulong)m.Bottom.Emu).Add((ulong)m.Left.Emu)
                .Add((ulong)m.Header.Emu).Add((ulong)m.Footer.Emu).Add((ulong)m.Gutter.Emu);
            if (Borders is { } b)
            {
                hash = b.Sides.AddTo(hash).Add(b.FromPageEdge ? 1UL : 0UL)
                    .Add(BitConverter.DoubleToUInt64Bits(b.TopSpace)).Add(BitConverter.DoubleToUInt64Bits(b.RightSpace))
                    .Add(BitConverter.DoubleToUInt64Bits(b.BottomSpace)).Add(BitConverter.DoubleToUInt64Bits(b.LeftSpace));
            }

            if (LineNumbers is { } n)
            {
                hash = hash.Add("lnNum").Add((ulong)n.CountBy).Add((ulong)n.Start).Add((ulong)n.Restart).Add((ulong)(n.Distance?.Emu ?? -1));
            }

            if (Columns is { } c)
            {
                hash = hash.Add("cols").Add((ulong)c.Count).Add((ulong)c.Spacing.Emu).Add(c.Separator ? 1UL : 0UL);
                foreach (var (width, space) in c.Widths)
                {
                    hash = hash.Add((ulong)width.Emu).Add((ulong)space.Emu);
                }
            }

            if (VerticalAlignment != PageAlignment.Top)
            {
                hash = hash.Add("vAlign").Add((ulong)VerticalAlignment);
            }

            if (Numbering != PageNumbering.Default)
            {
                hash = hash.Add("pgNum").Add((ulong)Numbering.Format).Add((ulong)(Numbering.Start ?? -1)).Add((ulong)(Numbering.ChapterLevel ?? 0)).Add((ulong)Numbering.Separator);
            }

            foreach (var (name, notes, usual) in new[] { ("footnotePr", Footnotes, NoteNumbering.Footnotes), ("endnotePr", Endnotes, NoteNumbering.Endnotes) })
            {
                if (notes != usual)
                {
                    hash = hash.Add(name).Add((ulong)notes.Format).Add((ulong)notes.Start).Add((ulong)notes.Restart);
                }
            }

            return hash.Value;
        }
    }
}
