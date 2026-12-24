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

    /// <summary>Cómo se ve; <c>null</c> en un gráfico nuevo. No forma parte de la huella: lo conserva el formato del que viene.</summary>
    public ChartLook? Look { get; init; }

    /// <summary>Huella de lo que se ve del gráfico: cambia en cuanto se edita su clase, su título o sus datos.</summary>
    public ulong Fingerprint
    {
        get
        {
            var hash = new Fnv64().Add("chart").Add((ulong)Kind).Add(Title).Add(Stacked).Add(PercentStacked).Add(Legend).Add(VaryColors);
            foreach (var category in Categories)
            {
                hash = hash.Add(category);
            }

            foreach (var series in Series)
            {
                hash = hash.Add("ser").Add(series.Name).Add(series.Color);
                foreach (var value in series.Values)
                {
                    hash = value is { } number ? hash.Add(BitConverter.DoubleToUInt64Bits(number)) : hash.Add("-");
                }
            }

            return hash.Value;
        }
    }

    /// <summary>
    /// Un gráfico nuevo de la clase dada con los datos de ejemplo de Word: cuatro categorías y tres series (una sola,
    /// de ventas por trimestre, en un circular o un anillo).
    /// </summary>
    public static Chart Sample(ChartKind kind) => kind is ChartKind.Pie or ChartKind.Doughnut
        ? new Chart(kind, ["1er trim.", "2.º trim.", "3er trim.", "4.º trim."], [new ChartSeries("Ventas", [8.2, 3.2, 1.4, 1.2])]) { Title = "Ventas", VaryColors = true }
        : new Chart(kind, ["Categoría 1", "Categoría 2", "Categoría 3", "Categoría 4"],
        [
            new ChartSeries("Serie 1", [4.3, 2.5, 3.5, 4.5]),
            new ChartSeries("Serie 2", [2.4, 4.4, 1.8, 2.8]),
            new ChartSeries("Serie 3", [2, 2, 3, 5]),
        ]) { Title = "Título del gráfico" };

    /// <summary>
    /// El mismo gráfico con otros datos: una fila por categoría (su nombre y un texto por serie) y los nombres de las
    /// series. Un texto que no es un número deja el punto vacío; las series que siguen guardan su color.
    /// </summary>
    public Chart WithData(IReadOnlyList<string> seriesNames, IReadOnlyList<(string Category, IReadOnlyList<string> Values)> rows)
    {
        ArgumentNullException.ThrowIfNull(seriesNames);
        ArgumentNullException.ThrowIfNull(rows);
        var series = seriesNames.Select((name, s) => new ChartSeries(name, [.. rows.Select(r => s < r.Values.Count ? Number(r.Values[s]) : null)])
        {
            Color = s < Series.Length ? Series[s].Color : null,
        });
        return this with { Categories = [.. rows.Select(r => r.Category)], Series = [.. series] };
    }

    /// <summary>Un número escrito con punto o con la coma decimal de la región; <c>null</c> si no lo es.</summary>
    public static double? Number(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.Contains(',', StringComparison.Ordinal) && !text.Contains('.', StringComparison.Ordinal))
        {
            text = text.Replace(',', '.');
        }

        return double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? value
            : null;
    }
}
