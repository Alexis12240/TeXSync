using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>
/// Documento de TeXSync: la única fuente de verdad que comparten todas las vistas.
/// Es inmutable; cada edición produce un documento nuevo que comparte los nodos sin cambios.
/// </summary>
/// <param name="Blocks">Bloques del cuerpo en orden de lectura.</param>
/// <param name="Source">
/// Instantánea opaca del archivo importado. Solo la entiende el formato que la creó y le permite
/// reescribir sin cambios todo lo que no se editó. Es <c>null</c> en documentos creados desde cero.
/// </param>
public sealed record Document(ImmutableArray<Block> Blocks, object? Source = null)
{
    public static Document Empty { get; } = new([]);

    /// <summary>Artículo o presentación. No depende de la página: <see cref="DocumentKind"/>.</summary>
    public DocumentKind Kind { get; init; }

    /// <summary>Tamaño, orientación y márgenes de la página; <c>null</c> si el archivo no los define.</summary>
    public PageSetup? Page { get; init; }

    /// <summary>Encabezados y pies de la última sección (solo lectura por ahora).</summary>
    public HeaderSet Headers { get; init; } = HeaderSet.Empty;

    /// <summary>Dónde empieza la última sección respecto a la anterior.</summary>
    public SectionStart LastSectionStart { get; init; }

    /// <summary>Encabezados y pies distintos en páginas pares e impares (ajuste del documento).</summary>
    public bool EvenAndOddHeaders { get; init; }

    /// <summary>Márgenes simétricos y lado del margen de encuadernación (ajuste del documento).</summary>
    public PageBinding Binding { get; init; }

    /// <summary>Control de cambios activado: lo que se escribe y se borra queda marcado como revisión (ajuste del documento).</summary>
    public bool TrackRevisions { get; init; }

    /// <summary>División automática de palabras con guiones (ajuste del documento).</summary>
    public Hyphenation Hyphenation { get; init; } = Hyphenation.Off;

    /// <summary>
    /// La numeración, las referencias y el índice se recalculan con cada edición (<see cref="Fields.Update"/>), como al
    /// compilar LaTeX. Si no, se muestran como se guardaron, igual que Word hasta que se actualizan.
    /// </summary>
    public bool LiveFields { get; init; }

    /// <summary>Obras que se citan: la fuente de las citas y de la bibliografía (<see cref="Citations"/>).</summary>
    public ImmutableArray<Work> Works { get; init; } = [];

    /// <summary>Estilo de las citas y de la bibliografía, que se cambia sin tocar las citas.</summary>
    public CitationStyle CitationStyle { get; init; }

    /// <summary>Estilos ya resueltos (herencia incluida). Solo lectura: sirven para mostrar el documento.</summary>
    public StyleSheet Styles { get; init; } = StyleSheet.Empty;

    /// <summary>Maquetas para las diapositivas nuevas; vacío si no es una presentación con objetos en posición fija.</summary>
    public ImmutableArray<SlideLayout> SlideLayouts { get; init; } = [];

    /// <summary>Color de fondo de todas las páginas, RRGGBB; <c>null</c> = blanco. Solo lectura por ahora.</summary>
    public string? PageColor { get; init; }

    /// <summary>Recursos binarios (imágenes) a los que apuntan los nodos por identificador.</summary>
    public ResourceSet Resources { get; init; } = ResourceSet.Empty;

    /// <summary>De dónde salió, si se dedujo de un PDF.</summary>
    public DocumentOrigin? Origin { get; init; }

    /// <summary>Título, autor, asunto y palabras clave del archivo.</summary>
    public DocumentInfo Info { get; init; } = DocumentInfo.Empty;

    /// <summary>Texto plano del documento, un párrafo por línea.</summary>
    public string PlainText => string.Join('\n', Blocks.Select(b => b.PlainText));

    /// <summary>Sustituye un bloque y conserva el resto, incluida la instantánea de origen.</summary>
    public Document ReplaceBlock(int index, Block block) => this with { Blocks = Blocks.SetItem(index, block) };
}

/// <summary>
/// Marca un nodo importado de un archivo. <see cref="Key"/> identifica el fragmento original dentro de
/// <see cref="Document.Source"/> y <see cref="Fingerprint"/> es la huella del contenido modelado al importar.
/// Si la huella actual del nodo coincide, el formato escribe el fragmento original byte a byte.
/// </summary>
public sealed record Origin(int Key, ulong Fingerprint);

/// <summary>Nodo importable: bloques, elementos en línea, filas y celdas de tabla, y la página.</summary>
public abstract record Node
{
    public Origin? Origin { get; init; }

    /// <summary>
    /// Envoltorio al que pertenece: hipervínculo, cambio controlado, campo, control de contenido... Los nodos
    /// hermanos consecutivos con el mismo envoltorio forman su contenido.
    /// </summary>
    public Wrapper? Wrapper { get; init; }

    /// <summary>Huella del contenido modelado (envoltorio incluido); cambia en cuanto cambia algo editable.</summary>
    public ulong Fingerprint =>
        Wrapper is null ? ContentFingerprint : new Fnv64().Add(ContentFingerprint).Add(Wrapper.Fingerprint).Value;

    /// <summary>Huella del contenido propio, sin el envoltorio.</summary>
    protected abstract ulong ContentFingerprint { get; }

    /// <summary>Verdadero si el nodo sigue igual que cuando se importó.</summary>
    public bool IsUnchanged => Origin is { } origin && origin.Fingerprint == Fingerprint;
}

public abstract record Block : Node
{
    public abstract string PlainText { get; }

    /// <summary>
    /// Instrucción del campo que generó el bloque (<c>TOC \o "1-3"</c> en un índice, <c>BIBLIOGRAPHY</c>), o <c>null</c>.
    /// Los bloques seguidos con la misma instrucción son el resultado de un solo campo. No forma parte de la huella.
    /// </summary>
    public string? Field { get; init; }

    /// <summary>La columna de la diapositiva en la que está; <c>null</c> si ocupa todo el ancho. No forma parte de la huella.</summary>
    public SlideColumn? Column { get; init; }
}

/// <summary>Una de varias columnas que van una al lado de otra en una diapositiva (<c>columns</c> de Beamer).</summary>
/// <param name="Group">Las que van juntas llevan el mismo.</param>
/// <param name="Left">Dónde empieza, en fracciones del ancho del texto.</param>
/// <param name="Width">Su ancho, igual.</param>
public sealed record SlideColumn(int Group, int Index, double Left, double Width);

/// <summary>Alineación horizontal de un párrafo.</summary>
public enum ParagraphAlignment
{
    Left,
    Center,
    Right,
    Justify,
}

/// <summary>Párrafo editable: estilo, alineación directa y una secuencia de elementos en línea.</summary>
public sealed record Paragraph(string? StyleId, ImmutableArray<Inline> Inlines) : Block
{
    /// <summary>Alineación aplicada directamente al párrafo; <c>null</c> usa la del estilo.</summary>
    public ParagraphAlignment? Alignment { get; init; }

    /// <summary>Espaciado y sangría directos; <see cref="ParagraphFormat.None"/> usa los del estilo.</summary>
    public ParagraphFormat Format { get; init; } = ParagraphFormat.None;

    /// <summary>Lista y nivel propios; <c>null</c> usa los del estilo y <see cref="ListItem.None"/> los quita.</summary>
    public ListItem? List { get; init; }

    /// <summary>Sección que termina en este párrafo; <c>null</c> si no hay salto de sección.</summary>
    public Section? Section { get; init; }

    /// <summary>Título que no sale en el índice (<c>\section*</c>). No forma parte de la huella.</summary>
    public bool Unlisted { get; init; }

    /// <summary>
    /// Final de párrafo insertado o eliminado con el control de cambios (<see cref="Wrapper.Insertion"/> o
    /// <see cref="Wrapper.Deletion"/>, con autor y fecha); <c>null</c> si no lo hay. Aceptar una eliminación o rechazar
    /// una inserción une el párrafo con el siguiente.
    /// </summary>
    public Wrapper? MarkRevision { get; init; }

    /// <summary>
    /// Letra de la marca de párrafo, que da su alto a un párrafo vacío. No forma parte de la huella: se ve, pero aún no se edita.
    /// </summary>
    public RunFormat Mark { get; init; }

    /// <summary>
    /// Marco en el que flota el párrafo, al lado del texto que lo sigue, como el número de página de muchos pies de Word;
    /// <c>null</c> si no lo tiene. No forma parte de la huella: se ve, pero aún no se edita.
    /// </summary>
    public ParagraphFrame? Frame { get; init; }

    /// <summary>Dónde cortaba sus renglones el archivo original; <c>null</c> si no lo dice. No forma parte de la huella.</summary>
    public LineBreaks? Breaks { get; init; }

    /// <summary>
    /// Notas del orador de la diapositiva que empieza en este párrafo: su ancla en PowerPoint y su título en Beamer; <c>null</c>
    /// si no tiene. Son texto, con un párrafo por línea. No forman parte de la huella: cada formato las guarda fuera de la diapositiva.
    /// </summary>
    public string? Notes { get; init; }

    /// <summary>Cambio de formato de párrafo controlado: el estilo y formato de antes, quién y cuándo; <c>null</c> si no lo hay.</summary>
    public ParagraphRevision? FormatChange { get; init; }

    /// <summary>Estilo y formato propios del párrafo, para compararlos o devolverlos al rechazar un cambio.</summary>
    public ParagraphRevision Formatting => new(StyleId, Alignment, Format, List);

    /// <summary>El párrafo con el estilo y el formato de <paramref name="formatting"/>.</summary>
    public Paragraph WithFormatting(ParagraphRevision formatting)
    {
        ArgumentNullException.ThrowIfNull(formatting);
        return this with { StyleId = formatting.StyleId, Alignment = formatting.Alignment, Format = formatting.Format, List = formatting.List };
    }

    public override string PlainText => string.Concat(Inlines.Select(i => i.PlainText));

    protected override ulong ContentFingerprint
    {
        get
        {
            var hash = new Fnv64().Add("p").Add(StyleId).Add(Alignment is { } a ? (ulong)a + 1 : 0).Add(Format == ParagraphFormat.None ? 0 : Format.Fingerprint)
                .Add(List is { } item ? ((ulong)(uint)item.List << 8) | (uint)item.Level + 1 : 0).Add(Section?.Fingerprint ?? 0);
            if (MarkRevision is { } mark)
            {
                hash = hash.Add("mark").Add(mark.Fingerprint);
            }

            if (FormatChange is { } change)
            {
                hash = hash.Add("pfc").Add(change.StyleId).Add(change.Alignment is { } was ? (ulong)was + 1 : 0).Add(change.Format.Fingerprint)
                    .Add(change.List is { } old ? ((ulong)(uint)old.List << 8) | (uint)old.Level + 1 : 0);
            }

            foreach (var inline in Inlines)
            {
                hash = hash.Add(inline.Fingerprint);
            }

            return hash.Value;
        }
    }

    public Paragraph ReplaceInline(int index, Inline inline) => this with { Inlines = Inlines.SetItem(index, inline) };
}

/// <summary>
/// Bloque que TeXSync todavía no sabe editar (índice, control de contenido, tabla irregular...).
/// Se muestra y se conserva intacto al guardar.
/// </summary>
public sealed record PreservedBlock(string Kind, string Text) : Block
{
    public override string PlainText => Text;

    /// <summary>Solo señala un sitio (un marcador entre dos bloques): no se ve ni ocupa.</summary>
    public bool IsMark { get; init; }

    protected override ulong ContentFingerprint => new Fnv64().Add("pb").Add(Kind).Add(Text).Value;
}

public abstract record Inline : Node
{
    public abstract string PlainText { get; }

    /// <summary>
    /// Instrucción del campo cuyo resultado muestra este elemento (<c>PAGE</c>, <c>REF</c>, <c>SEQ</c>...), o <c>null</c>.
    /// Se deduce al importar y no forma parte de la huella: sirve para calcular el resultado al mostrarlo.
    /// </summary>
    public string? Field { get; init; }
}

/// <summary>
/// Elemento que envuelve contenido sin ser contenido: hipervínculo, inserción o eliminación controlada, campo,
/// control de contenido, etiqueta... Envuelve texto, bloques, filas o celdas. Sus atributos se conservan;
/// el contenido se edita como el resto.
/// </summary>
/// <param name="Kind">Clase: <see cref="Link"/>, <see cref="Insertion"/>, <see cref="Deletion"/>, <see cref="Field"/>, <see cref="Control"/> u otra.</param>
/// <param name="Outer">Envoltorio que contiene a este, si lo hay.</param>
public sealed record Wrapper(string Kind, Wrapper? Outer = null) : Node
{
    public const string Link = "link";
    public const string Insertion = "insertion";
    public const string Deletion = "deletion";

    /// <summary>Cambio de formato controlado. No envuelve texto: es la clase con que se recorren los <see cref="FormatRevision"/>.</summary>
    public const string Formatting = "formatting";
    public const string Field = "field";
    public const string Control = "control";

    /// <summary>
    /// A dónde lleva un vínculo: una dirección o, si empieza por <c>#</c>, un marcador (<see cref="Bookmark"/>) del
    /// documento. Se deduce al importar y no forma parte de la huella.
    /// </summary>
    public string? Target { get; init; }

    /// <summary>Un vínculo que se ve como el texto de al lado, sin color ni subrayado. No forma parte de la huella.</summary>
    public bool IsPlain { get; init; }

    /// <summary>Autor de una inserción o eliminación controlada. No forma parte de la huella.</summary>
    public string? Author { get; init; }

    /// <summary>Fecha de una inserción o eliminación controlada, ISO 8601 (<c>2026-12-21T10:30:00Z</c>). No forma parte de la huella.</summary>
    public string? Date { get; init; }

    protected override ulong ContentFingerprint => new Fnv64().Add("w").Add(Kind).Add(Outer?.Fingerprint ?? 0).Value;

    /// <summary>Verdadero si este envoltorio o uno exterior es de la clase indicada.</summary>
    public bool Is(string kind) => Kind == kind || (Outer?.Is(kind) ?? false);
}

/// <summary>Formato directo de un fragmento de texto.</summary>
/// <param name="Font">Tipo de letra aplicado directamente; <c>null</c> usa el del estilo.</param>
/// <param name="Size">Tamaño en puntos aplicado directamente; <c>null</c> usa el del estilo.</param>
/// <param name="Color">Color del texto en RGB hexadecimal (<c>1F4E79</c>); <c>null</c> = el del estilo o automático.</param>
/// <param name="Strike">Tachado con una línea.</param>
/// <param name="Highlight">Color de resaltado detrás del texto, en RGB hexadecimal; <c>null</c> = sin resaltar.</param>
/// <param name="Script">Subíndice o superíndice.</param>
/// <param name="SmallCaps">Versalitas: las minúsculas, como mayúsculas pequeñas.</param>
/// <param name="UnderlineKind">Tipo de subrayado cuando <paramref name="Underline"/> está activo.</param>
/// <param name="DoubleStrike">Tachado con dos líneas.</param>
/// <param name="AllCaps">Todo en mayúsculas al verse, sin cambiar las letras escritas.</param>
/// <param name="Outline">Contorno de las letras en RGB hexadecimal, como en los WordArt; <c>null</c> = sin contorno.</param>
/// <param name="Gradient">
/// Relleno degradado de las letras, de arriba abajo: de <paramref name="Color"/> (o negro) a este color; <c>null</c> = liso.
/// </param>
/// <param name="Effects">Sombra, reflejo y bisel de las letras, como los efectos de texto de los WordArt.</param>
/// <param name="Glow">Iluminado alrededor de las letras en RGB hexadecimal; <c>null</c> = sin iluminado.</param>
public readonly record struct RunFormat(
    bool Bold = false,
    bool Italic = false,
    bool Underline = false,
    string? Font = null,
    double? Size = null,
    string? Color = null,
    bool Strike = false,
    string? Highlight = null,
    ScriptPosition Script = ScriptPosition.Normal,
    bool SmallCaps = false,
    UnderlineKind UnderlineKind = UnderlineKind.Line,
    bool DoubleStrike = false,
    bool AllCaps = false,
    string? Outline = null,
    string? Gradient = null,
    TextEffects Effects = TextEffects.None,
    string? Glow = null)
{
    /// <summary>Estilo de carácter de Word (<c>w:rStyle</c>); <c>null</c> si no tiene.</summary>
    public string? Style { get; init; }

    /// <summary>Detalle del relleno, el contorno y los efectos de un WordArt; <c>null</c> si son los sencillos.</summary>
    public TextPaint? Paint { get; init; }

    /// <summary>Texto oculto (<c>w:vanish</c>): está en el documento, pero no se ve ni ocupa sitio.</summary>
    public bool Hidden { get; init; }

    /// <summary>Atributos que quita aunque los dé su estilo.</summary>
    public RunToggles Off { get; init; }

    /// <summary>
    /// Espacio en puntos que se añade detrás de cada letra (<c>w:spacing</c>); negativo las junta; <c>null</c> = el del
    /// estilo.
    /// </summary>
    public double? LetterSpacing { get; init; }

    /// <summary>Ancho de las letras respecto al suyo (<c>w:w</c>; 1 = sin cambiar); <c>null</c> = el del estilo.</summary>
    public double? LetterScale { get; init; }

    /// <summary>Puntos que el texto sube de la línea base, o baja si es negativo (<c>w:position</c>); <c>null</c> = los del estilo.</summary>
    public double? Raise { get; init; }

    /// <summary>
    /// Tamaño en puntos desde el que se ajusta el espacio entre pares de letras (<c>w:kern</c>); 0 no lo ajusta; <c>null</c> = el
    /// del estilo.
    /// </summary>
    public double? KernFrom { get; init; }

    /// <summary>Huella del formato. Los atributos sin valor no cuentan, para que no cambie la de lo ya existente.</summary>
    internal Fnv64 AddTo(Fnv64 hash)
    {
        hash = hash.Add(Bold).Add(Italic).Add(Underline).Add(Font).Add(Size is { } size ? BitConverter.DoubleToUInt64Bits(size) : 0).Add(Color);
        if (Strike)
        {
            hash = hash.Add("s");
        }

        if (Highlight is { } highlight)
        {
            hash = hash.Add("h").Add(highlight);
        }

        if (SmallCaps)
        {
            hash = hash.Add("c");
        }

        if (UnderlineKind != UnderlineKind.Line)
        {
            hash = hash.Add("uk").Add((ulong)UnderlineKind);
        }

        if (DoubleStrike)
        {
            hash = hash.Add("ds");
        }

        if (AllCaps)
        {
            hash = hash.Add("C");
        }

        if (Outline is { } outline)
        {
            hash = hash.Add("ol").Add(outline);
        }

        if (Gradient is { } gradient)
        {
            hash = hash.Add("gr").Add(gradient);
        }

        if (Effects != TextEffects.None)
        {
            hash = hash.Add("fx").Add((ulong)Effects);
        }

        if (Glow is { } glow)
        {
            hash = hash.Add("gl").Add(glow);
        }

        if (Paint is { } paint)
        {
            hash = hash.Add("tp").Add(paint.Key);
        }

        if (Style is { } style)
        {
            hash = hash.Add("rs").Add(style);
        }

        if (Hidden)
        {
            hash = hash.Add("hid");
        }

        if (Off != RunToggles.None)
        {
            hash = hash.Add("off").Add((ulong)Off);
        }

        foreach (var (name, value) in new[] { ("ls", LetterSpacing), ("lw", LetterScale), ("up", Raise), ("kf", KernFrom) })
        {
            hash = value is { } own ? hash.Add(name).Add(BitConverter.DoubleToUInt64Bits(own)) : hash;
        }

        return Script == ScriptPosition.Normal ? hash : hash.Add("v").Add((ulong)Script);
    }
}

/// <summary>Efectos de texto de los WordArt que se activan o no (el iluminado lleva color: <see cref="RunFormat.Glow"/>).</summary>
[Flags]
public enum TextEffects
{
    None = 0,

    /// <summary>Sombra desplazada abajo a la derecha.</summary>
    Shadow = 1 << 0,

    /// <summary>Reflejo que se desvanece bajo las letras.</summary>
    Reflection = 1 << 1,

    /// <summary>Bisel redondeado: las letras con relieve.</summary>
    Bevel = 1 << 2,
}

/// <summary>Tipo de subrayado, como los de Word.</summary>
public enum UnderlineKind
{
    Line,
    DoubleLine,
    Thick,
    Dotted,
    Dashed,
    Wave,

    /// <summary>Solo las palabras, sin los espacios.</summary>
    Words,
}

/// <summary>Posición vertical del texto respecto a la línea.</summary>
public enum ScriptPosition
{
    Normal,
    Superscript,
    Subscript,
}

/// <summary>Fragmento de texto editable con formato directo.</summary>
public sealed record TextRun(string Text, RunFormat Format = default) : Inline
{
    public override string PlainText => Text;

    /// <summary>Cambio de formato controlado: el formato que tenía antes, quién lo cambió y cuándo; <c>null</c> si no lo hay.</summary>
    public FormatRevision? FormatChange { get; init; }

    protected override ulong ContentFingerprint
    {
        get
        {
            var hash = Format.AddTo(new Fnv64().Add("r").Add(Text));
            return FormatChange is { Previous: var previous } ? previous.AddTo(hash.Add("fc")).Value : hash.Value;
        }
    }
}

/// <summary>
/// Estilo y formato propios de un párrafo. Como cambio controlado (<see cref="Paragraph.FormatChange"/>) es el de antes:
/// aceptarlo deja el nuevo y rechazarlo vuelve a este.
/// </summary>
public sealed record ParagraphRevision(string? StyleId, ParagraphAlignment? Alignment, ParagraphFormat Format, ListItem? List)
{
    /// <summary>Quién cambió el formato.</summary>
    public string? Author { get; init; }

    /// <summary>Cuándo, ISO 8601.</summary>
    public string? Date { get; init; }

    /// <summary>El mismo estilo y formato, sin fijarse en quién ni cuándo.</summary>
    public bool SameAs(ParagraphRevision other) =>
        other is not null && StyleId == other.StyleId && Alignment == other.Alignment && List == other.List
        && Format with { Tabs = [] } == other.Format with { Tabs = [] } && Format.Tabs.SequenceEqual(other.Format.Tabs);
}

/// <summary>Cambio de formato hecho con el control de cambios activado: se acepta (se queda el nuevo) o se rechaza (vuelve este).</summary>
/// <param name="Previous">El formato de antes del cambio.</param>
public sealed record FormatRevision(RunFormat Previous)
{
    /// <summary>Quién cambió el formato.</summary>
    public string? Author { get; init; }

    /// <summary>Cuándo, ISO 8601.</summary>
    public string? Date { get; init; }
}

/// <summary>
/// Elemento en línea que todavía no se edita (hipervínculo, campo, ecuación, cambio controlado, forma...).
/// Se conserva intacto; <see cref="Text"/> es su texto visible.
/// </summary>
public sealed record PreservedInline(string Kind, string Text) : Inline
{
    /// <summary>Clase de los corchetes y comas de una cita, que rodean los números de sus referencias.</summary>
    public const string Citation = "cite";

    public override string PlainText => Text;

    /// <summary>
    /// Si es un cuadro de texto, una forma o un grupo de formas, en línea o flotante, lo necesario para mostrarlo
    /// como en Word. Se pueden cambiar su tamaño, posición, ajuste y orden; el resto sale de los mismos bytes
    /// que se conservan.
    /// </summary>
    public Shape? Shape { get; init; }

    /// <summary>
    /// Dibujo con el que se ve, en línea o flotante, si no se puede ni mover (la imagen de un objeto incrustado, lo dibujado en VML,
    /// una línea horizontal, de ancho cero porque ocupa el del texto). No forma parte de la huella.
    /// </summary>
    public Shape? View { get; init; }

    /// <summary>
    /// Si es una tabulación que va a un lado o al centro del texto, sin contar las del párrafo (<c>w:ptab</c>), a cuál. No forma
    /// parte de la huella.
    /// </summary>
    public TabAlignment? MarginTab { get; init; }

    /// <summary>Si es una casilla de formulario, cómo está. No forma parte de la huella.</summary>
    public FormCheckBox? CheckBox { get; init; }

    /// <summary>Guía de pronunciación encima de <see cref="Text"/>. No forma parte de la huella.</summary>
    public Ruby? Ruby { get; init; }

    /// <summary>Formato con el que se ve su texto. No forma parte de la huella.</summary>
    public RunFormat Format { get; init; }

    protected override ulong ContentFingerprint
    {
        get
        {
            var hash = new Fnv64().Add("pi").Add(Kind).Add(Text);
            if (Shape is not { } s)
            {
                return hash.Value;
            }

            hash = hash.Add((ulong)s.Width.Emu).Add((ulong)s.Height.Emu).Add(s.TextFingerprint).Add(ShapePaint.Fingerprint(s));
            hash = s.Chart is { } chart ? hash.Add(chart.Fingerprint) : hash;
            hash = s is { Picture: not null, Crop: { } crop } ? crop.Add(hash) : hash;
            hash = s.Picture is null ? hash : hash.Add(s.Effects?.Shadow is not null);
            foreach (var part in s.Diagram)
            {
                hash = hash.Add(part.TextFingerprint);
            }
            return FloatingPlacement.Add(s.Warp == TextWarp.None ? hash : hash.Add("warp").Add((ulong)s.Warp), s.Floating).Value;
        }
    }
}
