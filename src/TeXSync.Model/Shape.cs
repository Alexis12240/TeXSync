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

    // Las que siguen se dibujan y se escriben con su contorno de ShapeOutlines.
    Pentagon,
    Hexagon,
    Octagon,
    Parallelogram,
    Trapezoid,
    Plus,
    Star4,
    Star5,
    Star6,
    Heart,
    RectangularCallout,
    RoundedCallout,
    OvalCallout,
    FlowchartTerminator,
    FlowchartDocument,
    FlowchartPredefinedProcess,
    FlowchartManualInput,
    FlowchartData,
}

/// <summary>Cómo se curva el texto de una forma, como el «Transformar» de los WordArt de Word.</summary>
public enum TextWarp
{
    None,
    ArchUp,
    ArchDown,
    Wave,
    SlantUp,
    SlantDown,
    Plain,
    Stop,
    Triangle,
    TriangleInverted,
    Chevron,
    ChevronInverted,
    RingInside,
    RingOutside,
    Circle,
    Button,
    ArchUpPour,
    ArchDownPour,
    CirclePour,
    ButtonPour,
    CurveUp,
    CurveDown,
    CanUp,
    CanDown,
    Wave2,
    DoubleWave1,
    Wave4,
    Inflate,
    Deflate,
    InflateBottom,
    DeflateBottom,
    InflateTop,
    DeflateTop,
    DeflateInflate,
    DeflateInflateDeflate,
    FadeRight,
    FadeLeft,
    FadeUp,
    FadeDown,
    CascadeUp,
    CascadeDown,
}

/// <summary>Papel de un objeto de una diapositiva: qué marcador de posición ocupa.</summary>
public enum SlideRole
{
    /// <summary>Un objeto cualquiera.</summary>
    None,
    Title,
    Subtitle,

    /// <summary>El contenido: texto con viñetas, una imagen, una tabla...</summary>
    Body,

    /// <summary>Fecha, pie o número de diapositiva.</summary>
    Footer,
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

    /// <summary>Curvado del texto de dentro (<c>a:prstTxWarp</c>); <see cref="TextWarp.None"/> lo deja recto.</summary>
    public TextWarp Warp { get; init; }

    /// <summary>
    /// Curvas del <see cref="Warp"/>, en fracciones de la caja: una (o tres) que siguen las letras, o parejas entre las que se
    /// estiran. Vacío si son las de siempre (<see cref="ShapeOutlines.Curves"/>).
    /// </summary>
    public ImmutableArray<ShapePath> WarpCurves { get; init; } = [];

    /// <summary>Ajustes del curvado con las unidades de Office; vacío si son los de siempre.</summary>
    public ImmutableArray<long> WarpAdjusts { get; init; } = [];

    /// <summary>La forma con el formato de todo su texto (y el de las formas de su grupo) cambiado por <paramref name="change"/>.</summary>
    public Shape RestyleText(Func<RunFormat, RunFormat> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        Block Restyle(Block block) => block switch
        {
            Paragraph paragraph => paragraph with { Inlines = [.. paragraph.Inlines.Select(i => i is TextRun run ? run with { Format = change(run.Format) } : i)] },
            Table table => table with { Rows = [.. table.Rows.Select(r => r with { Cells = [.. r.Cells.Select(c => c with { Blocks = [.. c.Blocks.Select(Restyle)] })] })] },
            _ => block,
        };
        return this with { Blocks = [.. Blocks.Select(Restyle)], Children = [.. Children.Select(c => c.RestyleText(change))] };
    }

    /// <summary>Contorno libre (<c>a:custGeom</c>), que sustituye a <see cref="Geometry"/>; vacío si es una predefinida.</summary>
    public ImmutableArray<ShapePath> Paths { get; init; } = [];

    /// <summary>Giro alrededor del centro de su caja, en grados en el sentido del reloj. La caja es la de sin girar.</summary>
    public double Rotation { get; init; }

    /// <summary>Colocación si flota; <c>null</c> si va en línea con el texto o dentro de un grupo.</summary>
    public FloatingPlacement? Floating { get; init; }

    /// <summary>Posición dentro de su grupo, desde la esquina superior izquierda del grupo.</summary>
    public Length X { get; init; }

    /// <summary>Posición dentro de su grupo, desde la esquina superior izquierda del grupo.</summary>
    public Length Y { get; init; }

    /// <summary>
    /// Formas de un grupo, que pueden ser a su vez grupos; vacío si es una sola forma. Su posición y su tamaño
    /// van en la caja del grupo.
    /// </summary>
    public ImmutableArray<Shape> Children { get; init; } = [];

    /// <summary>
    /// Recurso con la imagen si la forma es una imagen dentro de un grupo; <c>null</c> si es una forma. Vacío si
    /// la imagen no se encontró.
    /// </summary>
    public string? Picture { get; init; }

    /// <summary>Recorte de la imagen de <see cref="Picture"/>; <c>null</c> si se muestra entera.</summary>
    public ImageCrop? Crop { get; init; }

    /// <summary>Es una imagen sola en su rectángulo: sin giro, volteo, línea, contorno, relleno, efectos ni correcciones de color.</summary>
    public bool IsPlainPicture => Picture is not null && Rotation == 0 && !FlipHorizontal && !FlipVertical && Line is null && Fill is null && FillPicture is null
        && Geometry == ShapeGeometry.Rectangle && Paths.IsEmpty && Effects is null && PictureLook is null;

    /// <summary>Gráfico que se dibuja en la caja; <c>null</c> si no es un gráfico.</summary>
    public Chart? Chart { get; init; }

    /// <summary>
    /// Formas de un diagrama (SmartArt), en su sitio dentro de la caja: se ven y su texto se cambia con
    /// <see cref="WithDiagramText"/> (salvo el de las marcadas con <see cref="TextLocked"/>); el diagrama lo conserva el
    /// formato del que viene. Vacío si no es un diagrama.
    /// </summary>
    public ImmutableArray<Shape> Diagram { get; init; } = [];

    /// <summary>
    /// El texto de esta forma de un diagrama no se puede cambiar: el formato no sabe de qué elementos del diagrama
    /// sale cada párrafo.
    /// </summary>
    public bool TextLocked { get; init; }

    /// <summary>
    /// En una forma de un diagrama, el elemento del que es (su forma, su fondo, su conector o la flecha que lo sigue),
    /// en el orden de <see cref="DiagramOutline"/>, si el formato sabe añadir y quitar elementos; <c>null</c> si no.
    /// </summary>
    public int? DiagramItem { get; init; }

    /// <summary>En una forma de un diagrama, la línea que une su elemento con el de encima (en las jerarquías).</summary>
    public bool DiagramConnector { get; init; }

    /// <summary>
    /// Los elementos del diagrama en el orden de su panel de texto de Word (cada uno tras el de encima), con su nivel;
    /// vacío si el formato no sabe añadirlos ni quitarlos.
    /// </summary>
    public ImmutableArray<DiagramNode> DiagramOutline { get; init; } = [];

    /// <summary>Se pueden añadir, quitar y cambiar de nivel elementos del diagrama: cada uno tiene una sola forma con texto, de un párrafo.</summary>
    public bool CanChangeDiagramItems => DiagramItems.CanChange(this);

    /// <summary>Los elementos del diagrama como en su panel de texto: su texto y su nivel. Vacío si no se pueden cambiar.</summary>
    public ImmutableArray<DiagramLine> DiagramLines => DiagramItems.Lines(this);

    /// <summary>
    /// El diagrama con estos elementos (<see cref="DiagramLine.Item"/> dice cuál era; <c>null</c> en uno nuevo). Los
    /// nuevos copian el aspecto de otro de su nivel y las formas se recolocan en el marco, como Word. Si no se pueden
    /// cambiar (o las líneas no forman un esquema: la primera de nivel 0 y cada una a lo más un nivel bajo la anterior),
    /// queda igual.
    /// </summary>
    public Shape WithDiagramLines(IReadOnlyList<DiagramLine> lines) => DiagramItems.Change(this, lines);

    /// <summary>Los textos de un diagrama que se pueden cambiar: un párrafo de sus formas cada uno, en su orden.</summary>
    public ImmutableArray<string> DiagramText =>
        [.. Diagram.Where(s => !s.TextLocked).SelectMany(s => s.Blocks.OfType<Paragraph>()).Select(p => p.PlainText)];

    /// <summary>
    /// El diagrama con otros textos, en el orden de <see cref="DiagramText"/>: cada párrafo toma el suyo con el formato
    /// de su primer tramo. Los que faltan se quedan como estaban.
    /// </summary>
    public Shape WithDiagramText(IReadOnlyList<string> texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        var next = 0;
        Block Replace(Block block)
        {
            if (block is not Paragraph paragraph || next >= texts.Count)
            {
                return block;
            }

            var text = texts[next++];
            var format = paragraph.Inlines.OfType<TextRun>().FirstOrDefault()?.Format ?? default;
            return text == paragraph.PlainText ? paragraph : paragraph with { Inlines = [new TextRun(text, format)] };
        }

        return this with { Diagram = [.. Diagram.Select(s => s.TextLocked ? s : s with { Blocks = [.. s.Blocks.Select(Replace)] })] };
    }

    /// <summary>Gráfico o diagrama: se mueve y cambia de tamaño entero, pero no se agrupa ni se edita por dentro.</summary>
    public bool IsDrawnWhole => Chart is not null || !Diagram.IsEmpty;

    /// <summary>Color de relleno; <c>null</c> = sin relleno. Con <see cref="Gradient"/>, su primer color.</summary>
    public string? Fill { get; init; }

    /// <summary>Relleno degradado; <c>null</c> si es de un color.</summary>
    public ShapeGradient? Gradient { get; init; }

    /// <summary>Recurso con la imagen que rellena la forma; <c>null</c> si no es un relleno de imagen.</summary>
    public string? FillPicture { get; init; }

    /// <summary>La imagen de <see cref="FillPicture"/> se repite a su tamaño en vez de estirarse a toda la caja.</summary>
    public bool FillTiled { get; init; }

    /// <summary>Opacidad del relleno de un color: 1 = opaco.</summary>
    public double FillOpacity { get; init; } = 1;

    /// <summary>Relleno de trama; <c>null</c> si no lo es.</summary>
    public ShapePattern? Pattern { get; init; }

    /// <summary>Cómo se repite la imagen de <see cref="FillPicture"/> si va en mosaico; <c>null</c> = a su tamaño desde la esquina.</summary>
    public PictureTile? Tile { get; init; }

    /// <summary>Parte de la caja que la imagen de <see cref="FillPicture"/> deja libre por cada lado si se estira.</summary>
    public ImageCrop? FillInsets { get; init; }

    /// <summary>Recorte de la imagen de <see cref="FillPicture"/>; <c>null</c> si se usa entera.</summary>
    public ImageCrop? FillCrop { get; init; }

    /// <summary>Correcciones de color de <see cref="Picture"/> o de <see cref="FillPicture"/>.</summary>
    public PictureLook? PictureLook { get; init; }

    /// <summary>Sombra, reflejo, iluminado, bordes suaves y bisel; <c>null</c> si no tiene ninguno.</summary>
    public ShapeEffects? Effects { get; init; }

    /// <summary>Radio de las esquinas de un rectángulo redondeado, en fracción de su lado corto.</summary>
    public double Corner { get; init; } = DefaultCorner;

    /// <summary>El radio de las esquinas de Office si no se dice otro.</summary>
    public const double DefaultCorner = 0.16667;

    /// <summary>Rectángulo del texto dentro de la caja, si no es la caja entera.</summary>
    public InnerBox? TextBox { get; init; }

    /// <summary>Color del contorno; <c>null</c> = sin contorno.</summary>
    public string? Line { get; init; }

    /// <summary>Grosor del contorno, en puntos.</summary>
    public double LineWidth { get; init; } = 0.75;

    /// <summary>Opacidad del contorno: 1 = opaco.</summary>
    public double LineOpacity { get; init; } = 1;

    /// <summary>Degradado del contorno; <see cref="Line"/> es entonces su primer color.</summary>
    public ShapeGradient? LineGradient { get; init; }

    public LineDash Dash { get; init; }

    /// <summary>Rayas paralelas que forman el contorno, de fuera a dentro: el ancho de cada raya y de cada hueco, en fracciones del grosor. Vacío = una.</summary>
    public ImmutableArray<double> LineBands { get; init; } = [];

    /// <summary>Las esquinas del contorno son redondas.</summary>
    public bool RoundJoin { get; init; }

    /// <summary>Punta de flecha al principio de una línea.</summary>
    public bool HeadArrow { get; init; }

    /// <summary>Punta de flecha al final de una línea.</summary>
    public bool TailArrow { get; init; }

    /// <summary>Figura y tamaño de la punta del principio, si no son los corrientes.</summary>
    public LineEnd? HeadEnd { get; init; }

    /// <summary>Figura y tamaño de la punta del final, si no son los corrientes.</summary>
    public LineEnd? TailEnd { get; init; }

    /// <summary>Volteada en horizontal (una línea va de la esquina superior derecha a la inferior izquierda).</summary>
    public bool FlipHorizontal { get; init; }

    /// <summary>Volteada en vertical.</summary>
    public bool FlipVertical { get; init; }

    /// <summary>Color del texto que no dice el suyo (el del estilo de la forma); <c>null</c> = el del documento.</summary>
    public string? TextColor { get; init; }

    public ShapeTextAnchor TextAnchor { get; init; }

    /// <summary>Qué marcador de posición ocupa en su diapositiva.</summary>
    public SlideRole Role { get; init; }

    /// <summary>
    /// Escala con la que se ve el texto: PowerPoint lo reduce para que quepa sin cambiar sus tamaños. 1 = tal cual.
    /// </summary>
    public double TextScale { get; init; } = 1;

    /// <summary>
    /// En una forma de un <see cref="Diagram"/> cuyo dibujo no se guardó: su texto toma el mayor tamaño con el que cabe el de
    /// todas las de su grupo, como en un SmartArt.
    /// </summary>
    public TextFit? Fit { get; init; }

    /// <summary>Lo que ese mismo ajuste quita al interlineado: 0,2 deja uno sencillo en 0,8.</summary>
    public double LineReduction { get; init; }

    /// <summary>Giro del texto dentro de la forma, en grados en el sentido del reloj: 90 y 270 si va en vertical.</summary>
    public double TextAngle { get; init; }

    /// <summary>El texto no se parte al llegar al borde: solo en sus saltos.</summary>
    public bool NoWrap { get; init; }

    /// <summary>Columnas en las que corre el texto dentro de la forma.</summary>
    public int Columns { get; init; } = 1;

    /// <summary>Separación entre las columnas del texto.</summary>
    public Length ColumnGap { get; init; }

    /// <summary>El bloque de texto se centra a lo ancho de la forma, sin cambiar la alineación de sus líneas.</summary>
    public bool CentersText { get; init; }

    /// <summary>El espacio antes del primer párrafo y el de después del último también se dejan.</summary>
    public bool KeepsOuterSpacing { get; init; }

    public Length PaddingLeft { get; init; } = Length.FromInches(0.1);

    public Length PaddingTop { get; init; } = Length.FromInches(0.05);

    public Length PaddingRight { get; init; } = Length.FromInches(0.1);

    public Length PaddingBottom { get; init; } = Length.FromInches(0.05);

    /// <summary>
    /// Instantánea opaca del formato del que viene la forma; le permite reescribirla al editar su texto,
    /// agruparla o desagruparla. Es <c>null</c> en un grupo, que se rehace con las de sus formas.
    /// </summary>
    public object? Source { get; init; }

    /// <summary>
    /// Formas sueltas (sin grupo) de dentro, en el orden del documento y entrando en los grupos anidados; la
    /// forma misma si no es un grupo. Su índice es el de la forma en las rutas de su texto.
    /// </summary>
    public ImmutableArray<Shape> Leaves() => Children.IsEmpty ? [this] : [.. Children.SelectMany(c => c.Leaves())];

    /// <summary>Cambia la forma suelta número <paramref name="index"/> de <see cref="Leaves"/>.</summary>
    internal Shape WithLeaf(int index, Func<Shape, Shape> update)
    {
        if (Children.IsEmpty)
        {
            return index == 0 ? update(this) : throw new ArgumentOutOfRangeException(nameof(index));
        }

        for (var k = 0; k < Children.Length; k++)
        {
            var count = Children[k].Leaves().Length;
            if (index < count)
            {
                return this with { Children = Children.SetItem(k, Children[k].WithLeaf(index, update)) };
            }

            index -= count;
        }

        throw new ArgumentOutOfRangeException(nameof(index));
    }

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

/// <summary>Cómo se elige el tamaño del texto de un grupo de formas (<see cref="Shape.Fit"/>).</summary>
/// <param name="Group">Las que llevan el mismo comparten tamaño.</param>
/// <param name="Largest">El mayor que se prueba, en puntos.</param>
/// <param name="Margin">Margen del texto a cada lado, por punto de tamaño.</param>
/// <param name="Inset">Margen fijo que se añade a cada lado, en puntos: el que quitan unas esquinas redondeadas.</param>
public sealed record TextFit(string Group, double Largest, double Margin, double Inset);

/// <summary>
/// Un <see cref="Shape.Source"/> con su propia instantánea del texto: los orígenes de sus párrafos solo valen dentro de él, no en
/// el resto del documento.
/// </summary>
public interface IOwnText;
