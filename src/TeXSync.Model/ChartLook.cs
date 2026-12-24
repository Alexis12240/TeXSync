using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>Clases de gráfico que se dibujan de otro modo que su <see cref="ChartKind"/>, con la que se editan sus datos.</summary>
public enum ChartVariant
{
    None,
    Radar,
    FilledRadar,
    Bubble,
    Stock,
    SolidPie,
    Waterfall,
    Funnel,
    Treemap,
    Sunburst,
    BoxWhisker,
    Histogram,
    Pareto,
}

/// <summary>Letra de una parte de un gráfico, en puntos; <paramref name="Angle"/> es su giro en grados, <c>null</c> si lo decide lo que quepa.</summary>
public sealed record ChartText(double Size = 10, string? Font = null, string? Color = null, bool Bold = false, bool Italic = false, double? Angle = null);

/// <summary>Sitio de una parte puesta a mano, en fracciones del gráfico; sin tamaño, el suyo.</summary>
public sealed record ChartPlace(double X, double Y, double Width = 0, double Height = 0)
{
    /// <summary>En el área de trazado: la caja es la de los ejes, sin sus etiquetas.</summary>
    public bool Inner { get; init; }
}

public enum ChartMarker
{
    None,
    Diamond,
    Square,
    Triangle,
    Cross,
    Star,
    Circle,
    Plus,
    Dot,
    Dash,
}

public enum ChartSide
{
    Right,
    Left,
    Top,
    Bottom,
    Corner,
}

/// <summary>Sitio de las etiquetas de un eje.</summary>
public enum ChartAxisLabels
{
    NextTo,
    Low,
    High,
    None,
}

/// <summary>Rayitas de un eje.</summary>
public enum ChartTicks
{
    None,
    Out,
    In,
    Cross,
}

/// <summary>Sitio de la etiqueta de un dato.</summary>
public enum ChartLabelPlace
{
    Automatic,
    OutsideEnd,
    InsideEnd,
    InsideBase,
    Center,
    Above,
    Below,
    Left,
    Right,
}

/// <summary>Etiquetas de los datos de una serie, o la de uno de ellos.</summary>
public sealed record ChartLabels
{
    public bool Value { get; init; }

    public bool Category { get; init; }

    public bool Series { get; init; }

    public bool Percent { get; init; }

    public ChartLabelPlace Place { get; init; }

    public string? Format { get; init; }

    public string Separator { get; init; } = ", ";

    public ChartText Text { get; init; } = new();

    /// <summary>Texto escrito a mano en vez de los datos.</summary>
    public string? Own { get; init; }

    /// <summary>Lo que se aparta de su sitio, en fracciones del gráfico.</summary>
    public (double X, double Y) Shift { get; init; }

    /// <summary>Las de los datos que llevan la suya; <c>null</c> si está quitada.</summary>
    public ImmutableDictionary<int, ChartLabels?> Points { get; init; } = ImmutableDictionary<int, ChartLabels?>.Empty;

    public bool Shown => Value || Category || Series || Percent || Own is not null;
}

/// <summary>Un eje. Los aspectos (<see cref="Shape"/>) solo cuentan por su relleno y su línea.</summary>
public sealed record ChartAxis
{
    public bool Deleted { get; init; }

    public double? Min { get; init; }

    public double? Max { get; init; }

    public double? Step { get; init; }

    public bool Reversed { get; init; }

    /// <summary>Base de la escala logarítmica; 0 si es lineal.</summary>
    public double Logarithm { get; init; }

    /// <summary>Formato de sus números; <c>null</c> = el de los datos.</summary>
    public string? Format { get; init; }

    public ChartAxisLabels Labels { get; init; }

    public ChartTicks Ticks { get; init; } = ChartTicks.Out;

    public string? Title { get; init; }

    public ChartText TitleText { get; init; } = new();

    public ChartText Text { get; init; } = new();

    public Shape? Line { get; init; }

    public Shape? Grid { get; init; }

    public Shape? MinorGrid { get; init; }

    /// <summary>Valor de este eje por el que lo corta el otro; <c>null</c> = el cero.</summary>
    public double? Crosses { get; init; }

    /// <summary>El otro lo corta por su final.</summary>
    public bool CrossesAtEnd { get; init; }

    /// <summary>Las categorías caen entre las rayas del eje, no sobre ellas.</summary>
    public bool Between { get; init; } = true;

    /// <summary>Cada cuántas categorías se escribe una; 0 si lo decide lo que quepa.</summary>
    public int LabelEvery { get; init; }

    /// <summary>Por cuánto se dividen los números que se escriben (miles, millones...).</summary>
    public double Unit { get; init; } = 1;
}

/// <summary>Qué se ve de un gráfico de cajas: la línea que une las medias, su marca, los datos atípicos y los demás.</summary>
/// <param name="Inclusive">Los cuartiles cuentan los extremos.</param>
public sealed record ChartBox(bool Inclusive = false, bool MeanLine = false, bool MeanMarker = true, bool Outliers = true, bool Inside = false);

/// <summary>Cómo se ve una serie.</summary>
public sealed record ChartSeriesLook
{
    /// <summary>Clase de esta serie si el gráfico combina varias; <c>null</c> = la del gráfico.</summary>
    public ChartKind? Kind { get; init; }

    /// <summary>Va con los ejes secundarios.</summary>
    public bool Secondary { get; init; }

    public Shape Paint { get; init; } = new(default, default, []);

    public ChartMarker Marker { get; init; }

    /// <summary>Tamaño del marcador, en puntos.</summary>
    public double MarkerSize { get; init; } = 5;

    public Shape? MarkerPaint { get; init; }

    public bool Smooth { get; init; }

    /// <summary>Las barras negativas van en blanco.</summary>
    public bool Inverted { get; init; }

    public ImmutableDictionary<int, Shape> Points { get; init; } = ImmutableDictionary<int, Shape>.Empty;

    /// <summary>Cuánto se separa del centro cada sector, en fracciones del radio; el de -1, los que no lo dicen.</summary>
    public ImmutableDictionary<int, double> Explosions { get; init; } = ImmutableDictionary<int, double>.Empty;

    public ChartLabels? Labels { get; init; }

    /// <summary>Formato de sus números.</summary>
    public string? Format { get; init; }

    /// <summary>Lo que se ve de sus cajas.</summary>
    public ChartBox? Box { get; init; }

    /// <summary>Los X de una serie de puntos, si no son los de la primera.</summary>
    public ImmutableArray<double?> X { get; init; } = [];

    /// <summary>Tamaños de las burbujas.</summary>
    public ImmutableArray<double?> Sizes { get; init; } = [];
}

/// <summary>Una rama de los datos de un gráfico jerárquico (rectángulos o proyección solar).</summary>
public sealed record ChartBranch(string Name, double Value, int Color, ImmutableArray<ChartBranch> Parts);

/// <summary>
/// Cómo se ve un gráfico: letras, ejes, leyenda, colores y sitios. Lo conserva el formato del que viene, así que no forma
/// parte de su huella; sin él se dibuja como uno nuevo.
/// </summary>
public sealed record ChartLook
{
    /// <summary>Clase del gráfico del que se leyó; si ya no es la suya, las series conservan solo su color.</summary>
    public ChartKind Kind { get; init; }

    public ChartVariant Variant { get; init; }

    public Shape? Background { get; init; }

    public Shape? Plot { get; init; }

    public ChartPlace? PlotPlace { get; init; }

    public ChartText TitleText { get; init; } = new(18);

    public ChartPlace? TitlePlace { get; init; }

    public bool TitleOver { get; init; }

    public ChartSide Legend { get; init; }

    public ChartText LegendText { get; init; } = new();

    public ChartPlace? LegendPlace { get; init; }

    public bool LegendOver { get; init; }

    /// <summary>Entradas quitadas de la leyenda.</summary>
    public ImmutableHashSet<int> LegendHidden { get; init; } = [];

    public ChartAxis Categories { get; init; } = new();

    public ChartAxis Values { get; init; } = new();

    public ChartAxis? SecondValues { get; init; }

    public ImmutableArray<ChartSeriesLook> Series { get; init; } = [];

    /// <summary>Colores de las series y los sectores que no están en <see cref="Series"/>, en orden.</summary>
    public ImmutableArray<string> Palette { get; init; } = [];

    /// <summary>Formato de las categorías que son números (fechas).</summary>
    public string? CategoryFormat { get; init; }

    /// <summary>Hueco entre grupos de barras, en fracciones del ancho de una.</summary>
    public double Gap { get; init; } = 1.5;

    /// <summary>Lo que se montan las barras de un grupo, en fracciones de su ancho; negativo si se separan.</summary>
    public double Overlap { get; init; }

    /// <summary>Hueco de un anillo, en fracciones de su radio.</summary>
    public double Hole { get; init; } = 0.5;

    /// <summary>Dónde empieza el primer sector, en grados desde arriba.</summary>
    public double Start { get; init; }

    /// <summary>Inclinación de un circular con volumen, en grados.</summary>
    public double Tilt { get; init; } = 30;

    /// <summary>Línea del máximo al mínimo de cada categoría.</summary>
    public Shape? HighLow { get; init; }

    /// <summary>Barras entre la primera y la última serie: las que suben y las que bajan.</summary>
    public Shape? UpBars { get; init; }

    public Shape? DownBars { get; init; }

    /// <summary>Categorías de una cascada que son totales y no diferencias.</summary>
    public ImmutableHashSet<int> Subtotals { get; init; } = [];

    /// <summary>Datos de un gráfico jerárquico.</summary>
    public ImmutableArray<ChartBranch> Branches { get; init; } = [];

    /// <summary>En los rectángulos, el nombre de cada rama va en una franja sobre las suyas.</summary>
    public bool Banners { get; init; }

    /// <summary>Es de una clase que no se puede volver a escribir con otros datos.</summary>
    public bool Fixed => Variant >= ChartVariant.Waterfall;
}
