using System.Collections.Immutable;
using System.Runtime.CompilerServices;

namespace TeXSync.Model;

/// <summary>
/// Propiedades básicas de un estilo de párrafo, ya resueltas con su herencia y los valores por defecto
/// del documento. Las medidas van en puntos.
/// </summary>
/// <param name="Id">Identificador del estilo; <c>null</c> para los valores por defecto del documento.</param>
/// <param name="Name">Nombre visible.</param>
/// <param name="FontFamily">Familia tipográfica, si el documento la define.</param>
/// <param name="FontSize">Tamaño de letra.</param>
/// <param name="Bold">Negritas.</param>
/// <param name="Italic">Cursiva.</param>
/// <param name="Color">Color RGB hexadecimal; <c>null</c> = automático.</param>
/// <param name="HeadingLevel">Nivel de título (1 = principal); <c>null</c> si no es un título.</param>
/// <param name="Alignment">Alineación.</param>
/// <param name="SpaceBefore">Espacio antes del párrafo.</param>
/// <param name="SpaceAfter">Espacio después del párrafo.</param>
/// <param name="LineSpacing">Interlineado proporcional (1 = sencillo).</param>
/// <param name="ExactLineHeight">Altura de línea fija, si el estilo la define en puntos.</param>
public sealed record ParagraphStyle(
    string? Id,
    string? Name,
    string? FontFamily,
    double FontSize,
    bool Bold,
    bool Italic,
    string? Color,
    int? HeadingLevel,
    ParagraphAlignment Alignment,
    double SpaceBefore,
    double SpaceAfter,
    double LineSpacing,
    double? ExactLineHeight)
{
    /// <summary>Estilo rápido (<c>w:qFormat</c>): aparece en la galería de estilos.</summary>
    public bool Quick { get; init; }

    /// <summary>Estilo del que hereda (<c>w:basedOn</c>): al modificar aquel, este cambia en lo que no redefine.</summary>
    public string? BasedOn { get; init; }

    /// <summary>Orden en la galería (<c>w:uiPriority</c>); menor va antes.</summary>
    public int Priority { get; init; } = 99;

    /// <summary>
    /// Nivel del título que imita sin serlo: se ve igual, pero no sale en el índice (<c>\section*</c>, o un estilo de Word
    /// basado en un título con esquema de texto independiente). <c>null</c> en los demás.
    /// </summary>
    public int? UnlistedLevel { get; init; }

    /// <summary>Sangría izquierda.</summary>
    public double LeftIndent { get; init; }

    /// <summary>Sangría derecha.</summary>
    public double RightIndent { get; init; }

    /// <summary>Sangría de la primera línea respecto a la izquierda; negativa = francesa.</summary>
    public double FirstLineIndent { get; init; }

    /// <summary>Donde empieza el texto por la izquierda: con sangría francesa, su primera línea.</summary>
    public double TextLeft => LeftIndent + Math.Min(FirstLineIndent, 0);

    /// <summary>Posiciones de tabulación, ordenadas.</summary>
    public ImmutableArray<TabStop> Tabs { get; init; } = [];

    /// <summary>Altura mínima de línea ("Como mínimo"), en puntos; excluye las otras dos formas de interlineado.</summary>
    public double? MinimumLineHeight { get; init; }

    /// <summary>No agregar espacio entre párrafos del mismo estilo (<c>w:contextualSpacing</c>).</summary>
    public bool ContextualSpacing { get; init; }

    /// <summary>Conservar con el siguiente (<c>w:keepNext</c>).</summary>
    public bool KeepWithNext { get; init; }

    /// <summary>Conservar líneas juntas (<c>w:keepLines</c>).</summary>
    public bool KeepLinesTogether { get; init; }

    /// <summary>Control de líneas viudas y huérfanas (<c>w:widowControl</c>); Word lo activa si nada lo quita.</summary>
    public bool WidowControl { get; init; } = true;

    /// <summary>Salto de página anterior (<c>w:pageBreakBefore</c>).</summary>
    public bool PageBreakBefore { get; init; }

    /// <summary>Suprimir números de línea (<c>w:suppressLineNumbers</c>).</summary>
    public bool SuppressLineNumbers { get; init; }

    /// <summary>No dividir con guiones (<c>w:suppressAutoHyphens</c>).</summary>
    public bool SuppressHyphenation { get; init; }

    /// <summary>De derecha a izquierda (<c>w:bidi</c>).</summary>
    public bool RightToLeft { get; init; }

    /// <summary>Idioma del texto (<c>w:lang</c>, como <c>es-ES</c>), para dividir palabras; <c>null</c> = sin indicar.</summary>
    public string? Language { get; init; }

    /// <summary>Lista a la que pertenecen los párrafos de este estilo (títulos numerados), si la hay.</summary>
    public ListItem? List { get; init; }

    /// <summary>
    /// Bordes del párrafo (<c>w:pBdr</c>); <see cref="BorderSet.InsideHorizontal"/> es el de entre párrafos seguidos con
    /// los mismos bordes, que Word dibuja como uno solo.
    /// </summary>
    public BorderSet Borders { get; init; }

    /// <summary>Sombreado del párrafo en RGB hexadecimal; <c>null</c> sin sombreado.</summary>
    public string? Shading { get; init; }

    /// <summary>
    /// Las propiedades editables a las que el estilo da valor propio en vez de heredarlo: al modificar el estilo del que
    /// hereda, estas no cambian, como en Word.
    /// </summary>
    public StyleProperties Own { get; init; }

    /// <summary>Tamaño en puntos desde el que se ajusta el espacio entre pares de letras como «AV» (<c>w:kern</c>); <c>null</c> si no se ajusta.</summary>
    public double? KernFrom { get; init; }

    /// <summary>
    /// Espacio antes en líneas de la letra más alta de la primera, como lo da PowerPoint; manda sobre <see cref="SpaceBefore"/>,
    /// que guarda lo que mide con la letra del estilo. <c>null</c> si va en puntos.
    /// </summary>
    public double? SpaceBeforeShare { get; init; }

    /// <summary>Espacio después en líneas de la letra más alta de la última; como <see cref="SpaceBeforeShare"/>.</summary>
    public double? SpaceAfterShare { get; init; }

    /// <summary>Distancia entre las tabulaciones predeterminadas del párrafo, en puntos; <c>null</c> usa la del documento.</summary>
    public double? DefaultTabStop { get; init; }

    /// <summary>Nivel del texto en una diapositiva, de 0 a 8: uno sin número corta la numeración del suyo y de los inferiores.</summary>
    public int Depth { get; init; }

    /// <summary>Subrayado, tachado, versalitas y mayúsculas del estilo; <c>null</c> si no tiene.</summary>
    public CharacterLook? Text { get; init; }

    /// <summary>Lo que aplica Word cuando el documento no define estilos.</summary>
    public static ParagraphStyle Default { get; } =
        new(null, null, null, 10, false, false, null, null, ParagraphAlignment.Left, 0, 0, 1, null);

    /// <summary>Las propiedades editables en que <paramref name="a"/> y <paramref name="b"/> difieren.</summary>
    public static StyleProperties Differences(ParagraphStyle a, ParagraphStyle b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var line = !(a.LineSpacing.Equals(b.LineSpacing) && a.ExactLineHeight == b.ExactLineHeight);
        return (a.FontFamily != b.FontFamily ? StyleProperties.Font : 0)
            | (!a.FontSize.Equals(b.FontSize) ? StyleProperties.Size : 0)
            | (a.Bold != b.Bold ? StyleProperties.Bold : 0)
            | (a.Italic != b.Italic ? StyleProperties.Italic : 0)
            | (a.Color != b.Color ? StyleProperties.Color : 0)
            | (a.Alignment != b.Alignment ? StyleProperties.Alignment : 0)
            | (!a.SpaceBefore.Equals(b.SpaceBefore) ? StyleProperties.SpaceBefore : 0)
            | (!a.SpaceAfter.Equals(b.SpaceAfter) ? StyleProperties.SpaceAfter : 0)
            | (line ? StyleProperties.LineSpacing : 0)
            | (!a.LeftIndent.Equals(b.LeftIndent) ? StyleProperties.LeftIndent : 0)
            | (!a.RightIndent.Equals(b.RightIndent) ? StyleProperties.RightIndent : 0)
            | (!a.FirstLineIndent.Equals(b.FirstLineIndent) ? StyleProperties.FirstLineIndent : 0);
    }
}

/// <summary>Las propiedades de un estilo de párrafo que se editan (Inicio › Estilos › Modificar).</summary>
[Flags]
public enum StyleProperties
{
    /// <summary>Ninguna.</summary>
    None = 0,

    /// <summary>Familia tipográfica.</summary>
    Font = 1 << 0,

    /// <summary>Tamaño de letra.</summary>
    Size = 1 << 1,

    /// <summary>Negritas.</summary>
    Bold = 1 << 2,

    /// <summary>Cursiva.</summary>
    Italic = 1 << 3,

    /// <summary>Color.</summary>
    Color = 1 << 4,

    /// <summary>Alineación.</summary>
    Alignment = 1 << 5,

    /// <summary>Espacio antes.</summary>
    SpaceBefore = 1 << 6,

    /// <summary>Espacio después.</summary>
    SpaceAfter = 1 << 7,

    /// <summary>Interlineado (proporcional o exacto).</summary>
    LineSpacing = 1 << 8,

    /// <summary>Sangría izquierda.</summary>
    LeftIndent = 1 << 9,

    /// <summary>Sangría derecha.</summary>
    RightIndent = 1 << 10,

    /// <summary>Sangría de primera línea o francesa.</summary>
    FirstLineIndent = 1 << 11,

    /// <summary>Todas.</summary>
    All = (1 << 12) - 1,
}

/// <summary>
/// Estilos del documento, resueltos para mostrarlo. Los estilos no se editan desde aquí; las listas sí se
/// añaden (botones Viñetas y Numeración) y el formato las guarda.
/// </summary>
public sealed record StyleSheet(
    ImmutableDictionary<string, ParagraphStyle> Paragraphs,
    ImmutableDictionary<string, BorderSet> TableBorders,
    ParagraphStyle DefaultParagraph)
{
    /// <summary>Listas del documento (<c>w:num</c>), por número.</summary>
    public ImmutableDictionary<int, ListDefinition> Lists { get; init; } = ImmutableDictionary<int, ListDefinition>.Empty;

    /// <summary>Distancia entre las tabulaciones predeterminadas (<c>w:defaultTabStop</c>), en puntos.</summary>
    public double DefaultTabStop { get; init; } = 36;

    /// <summary>
    /// Entre dos párrafos se suman el espacio posterior del primero y el anterior del segundo
    /// (<c>w:doNotUseHTMLParagraphAutoSpacing</c>). Si no, Word deja el mayor de los dos.
    /// </summary>
    public bool AddsParagraphSpacing { get; init; }

    /// <summary>
    /// Un párrafo con salto de página anterior conserva arriba su espacio anterior, como en los documentos de Word 2010
    /// y anteriores.
    /// </summary>
    public bool KeepsSpaceAfterPageBreak { get; init; }

    /// <summary>
    /// Una tabla alinea con el margen el texto de su primera celda y no su borde, que queda fuera: como en los
    /// documentos de Word 2010 y anteriores.
    /// </summary>
    public bool TablesHangOutside { get; init; }

    /// <summary>Estilos de tabla, por identificador; con la clave vacía, el de las tablas que no dicen ninguno.</summary>
    public ImmutableDictionary<string, TableStyle> Tables { get; init; } = ImmutableDictionary<string, TableStyle>.Empty;

    /// <summary>
    /// Los espacios de una línea justificada solo se ensanchan, como en los documentos de Word 2010 y anteriores; desde
    /// Word 2013 también se encogen para que quepa una palabra más.
    /// </summary>
    public bool OnlyStretchesSpaces { get; init; }

    /// <summary>
    /// El texto justificado va con la justificación baja de Word (<c>lowKashida</c>) y una sangría derecha, aunque sea mínima. Medido en
    /// Word: así tampoco encoge los espacios, sin necesitar el modo de compatibilidad con Word 2010; sin la sangría, sí los encoge.
    /// </summary>
    public bool JustifiesLow { get; init; }

    /// <summary>
    /// Una fila que sigue en otra página se corta por donde toque, sin cuidar las líneas viudas y huérfanas, como en los
    /// documentos de Word 2010 y anteriores.
    /// </summary>
    public bool SplitsRowsAnywhere { get; init; }

    /// <summary>Los vínculos del archivo solo se ven como tales si su texto lleva un estilo de carácter, como en Word.</summary>
    public bool StylesLinks { get; init; }

    /// <summary>Con qué fuente se ve el texto de una que no está en el equipo, según el documento.</summary>
    public ImmutableDictionary<string, string> FontSubstitutes { get; init; } = ImmutableDictionary<string, string>.Empty;

    /// <summary>En un párrafo justificado, un renglón que acaba en un salto de línea no se estira (<c>w:doNotExpandShiftReturn</c>).</summary>
    public bool KeepsBrokenLines { get; init; }

    /// <summary>
    /// El espacio entre pares de letras solo se ajusta en los estilos que lo piden (<see cref="ParagraphStyle.KernFrom"/>), como en
    /// Word; LaTeX y PowerPoint lo ajustan siempre.
    /// </summary>
    public bool KernsOnRequest { get; init; }

    /// <summary>Estilos de carácter, por identificador.</summary>
    public ImmutableDictionary<string, CharacterLook> Characters { get; init; } = ImmutableDictionary<string, CharacterLook>.Empty;

    /// <summary>El formato con el que se ve un texto de un párrafo de estilo <paramref name="style"/>, contando su estilo de carácter.</summary>
    public RunFormat Shown(RunFormat format, ParagraphStyle style)
    {
        ArgumentNullException.ThrowIfNull(style);
        return CharacterLook.Shown(format, style, format.Style is { } id ? Characters.GetValueOrDefault(id) : null);
    }

    /// <summary>Estilo de una tabla: el suyo o el que usan las que no lo dicen; <c>null</c> si no hay.</summary>
    public TableStyle? StyleOf(Table table) =>
        (table.StyleId is { } id ? Tables.GetValueOrDefault(id) : null) ?? Tables.GetValueOrDefault(string.Empty);

    /// <summary>Propiedades que un estilo o aquellos de los que hereda definen, en vez de dejar las del documento.</summary>
    private StyleProperties OwnOf(ParagraphStyle style)
    {
        var own = StyleProperties.None;
        for (var (depth, current) = (0, style); depth < 32; depth++)
        {
            own |= current.Own;
            if (current.BasedOn is not { } parent || !Paragraphs.TryGetValue(parent, out current!))
            {
                break;
            }
        }

        return own;
    }

    /// <summary>
    /// Espacio que un párrafo añade encima de él, tras el que ya dejó el anterior (<c>null</c> si no es un párrafo). Word
    /// no suma los dos: deja el mayor, así que solo cuenta lo que lo supera.
    /// </summary>
    public double SpaceAbove(Paragraph? previous, Paragraph paragraph, TablePart? table = null)
    {
        var style = Resolve(paragraph, table);
        if (previous is null)
        {
            return style.SpaceBefore;
        }

        if (style.SpaceBefore == ParagraphFormat.WebSpace && Listed(previous, paragraph))
        {
            return 0;
        }

        return style.ContextualSpacing && previous.StyleId == paragraph.StyleId ? 0
            : Math.Max(style.SpaceBefore - (AddsParagraphSpacing ? 0 : Resolve(previous, table).SpaceAfter), 0);
    }

    /// <summary>Espacio que un párrafo deja debajo de él: ninguno si no lo quiere entre los de su estilo y le sigue otro.</summary>
    public double SpaceBelow(Paragraph paragraph, Paragraph? next, TablePart? table = null)
    {
        var style = Resolve(paragraph, table);
        return next is not null && ((style.ContextualSpacing && next.StyleId == paragraph.StyleId) || (style.SpaceAfter == ParagraphFormat.WebSpace && Listed(paragraph, next))) ? 0 : style.SpaceAfter;
    }

    /// <summary>Verdadero si los dos párrafos son elementos de una lista.</summary>
    private bool Listed(Paragraph first, Paragraph second)
    {
        bool Item(Paragraph paragraph) => (paragraph.List ?? Resolve(paragraph.StyleId).List) is { List: not 0 };
        return Item(first) && Item(second);
    }

    public static StyleSheet Empty { get; } = new(
        ImmutableDictionary<string, ParagraphStyle>.Empty, ImmutableDictionary<string, BorderSet>.Empty, ParagraphStyle.Default);

    /// <summary>
    /// Títulos 1 a 6, Título y Subtítulo como los de Word: los estilos de lo que llega con títulos pero sin hoja de
    /// estilos (HTML, RTF). Al pegar, se usan los del documento si los tiene.
    /// </summary>
    public static ImmutableDictionary<string, ParagraphStyle> Headings { get; } = CreateHeadings();

    private static ImmutableDictionary<string, ParagraphStyle> CreateHeadings()
    {
        double[] sizes = [16, 13, 12, 11, 11, 11];
        var styles = ImmutableDictionary.CreateBuilder<string, ParagraphStyle>();
        for (var level = 1; level <= 6; level++)
        {
            styles[$"Heading{level}"] = ParagraphStyle.Default with
            {
                Id = $"Heading{level}",
                Name = $"heading {level}",
                FontSize = sizes[level - 1],
                Bold = level > 2,
                Color = "2F5496",
                HeadingLevel = level,
                SpaceBefore = level == 1 ? 12 : 2,
            };
        }

        styles["Title"] = ParagraphStyle.Default with { Id = "Title", Name = "Title", FontSize = 28 };
        styles["Subtitle"] = ParagraphStyle.Default with { Id = "Subtitle", Name = "Subtitle", FontSize = 11, Color = "5A5A5A" };
        return styles.ToImmutable();
    }

    /// <summary>Estilo efectivo de un párrafo: el suyo o, si no existe, el estilo por defecto.</summary>
    public ParagraphStyle Resolve(string? styleId) =>
        styleId is not null && Paragraphs.TryGetValue(styleId, out var style) ? style : DefaultParagraph;

    /// <summary>
    /// Formato efectivo de un párrafo: su estilo, encima la sangría de su nivel de lista y encima el espaciado
    /// y la sangría directos, en el orden de prioridad de Word.
    /// </summary>
    /// <remarks>Maquetar lo pregunta varias veces de cada párrafo con cada tecla: se guarda mientras no cambien él ni la hoja.</remarks>
    public ParagraphStyle Resolve(Paragraph paragraph)
    {
        ArgumentNullException.ThrowIfNull(paragraph);
        return Resolved.GetOrCreateValue(this).GetValue(paragraph, p => Compose(p, null));
    }

    private static readonly ConditionalWeakTable<StyleSheet, ConditionalWeakTable<Paragraph, ParagraphStyle>> Resolved = [];

    /// <inheritdoc cref="Resolve(Paragraph)"/>
    /// <param name="paragraph">El párrafo.</param>
    /// <param name="table">Aspecto que el estilo de su tabla da a la celda en la que está.</param>
    public ParagraphStyle Resolve(Paragraph paragraph, TablePart? table) => table is null ? Resolve(paragraph) : Compose(paragraph, table);

    private ParagraphStyle Compose(Paragraph paragraph, TablePart? table)
    {
        var style = Resolve(paragraph.StyleId);
        style = table?.Under(style, OwnOf(style)) ?? style;
        if (ListOf(paragraph) is { } item && Lists.GetValueOrDefault(item.List)?.Level(item.Level) is { } level)
        {
            style = style with
            {
                LeftIndent = level.LeftIndent ?? style.LeftIndent,
                FirstLineIndent = level.FirstLineIndent ?? style.FirstLineIndent,
            };
        }

        return paragraph.Format.Over(style);
    }

    /// <summary>Lista y nivel del párrafo: los suyos o los de su estilo; <c>null</c> si no está en ninguna.</summary>
    public ListItem? ListOf(Paragraph paragraph) => (paragraph.List ?? Resolve(paragraph.StyleId).List) is { List: > 0 } item ? item : null;

    /// <summary>
    /// Estilos de la galería, en el orden de Word: los rápidos visibles o, si el documento no marca ninguno, el
    /// normal, el título, el subtítulo y los títulos numerados que defina. Con la misma prioridad, los títulos van delante.
    /// </summary>
    public IEnumerable<ParagraphStyle> Gallery()
    {
        var quick = Paragraphs.Values.Where(s => s.Quick).ToList();
        var styles = quick.Count > 0
            ? quick
            : Paragraphs.Values.Where(s => s.Id == DefaultParagraph.Id || s.HeadingLevel is not null || s.Name is "Title" or "Subtitle").ToList();
        return styles.OrderBy(s => s.Priority).ThenBy(s => s.HeadingLevel ?? int.MaxValue).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Bordes efectivos de una tabla: los directos y, donde falten, los de su estilo.</summary>
    public BorderSet BordersOf(Table table) =>
        table.StyleId is not null && TableBorders.TryGetValue(table.StyleId, out var style) ? table.Borders.Or(style) : table.Borders;
}
