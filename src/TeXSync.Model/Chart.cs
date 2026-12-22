using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>Clase de un gráfico.</summary>
public enum ChartKind
{
    /// <summary>Barras verticales.</summary>
    Column,

    /// <summary>Barras horizontales.</summary>
    Bar,
    Line,
    Area,
    Pie,
    Doughnut,

    /// <summary>Puntos X-Y.</summary>
    Scatter,
}

/// <summary>Una serie de un gráfico: su nombre, un valor por categoría (<c>null</c> si falta) y su color en RGB hexadecimal.</summary>
public sealed record ChartSeries(string Name, ImmutableArray<double?> Values)
{
    /// <summary>Color de la serie; <c>null</c> = el de su lugar en la paleta.</summary>
    public string? Color { get; init; }
}

/// <summary>
/// Gráfico con los datos que guarda el archivo (los últimos calculados), para dibujarlo. El gráfico mismo, con su
/// hoja de datos y su formato, lo conserva el formato del que viene.
/// </summary>
public sealed record Chart(ChartKind Kind, ImmutableArray<string> Categories, ImmutableArray<ChartSeries> Series)
{
    public string? Title { get; init; }

    /// <summary>Las series se apilan (barras o áreas) en vez de ir lado a lado.</summary>
    public bool Stacked { get; init; }

    /// <summary>Se apilan al 100 %.</summary>
    public bool PercentStacked { get; init; }

    public bool Legend { get; init; } = true;

    /// <summary>Colores por categoría en vez de por serie (los sectores de un circular).</summary>
    public bool VaryColors { get; init; }
}
