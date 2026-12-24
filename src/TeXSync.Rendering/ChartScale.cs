using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Límites y paso de un eje de valores.</summary>
/// <param name="Logarithm">Base de la escala; 0 si es lineal.</param>
internal readonly record struct ChartScale(double Low, double High, double Step, double Logarithm = 0)
{
    /// <summary>Los valores con raya, del primero al último.</summary>
    public IEnumerable<double> Ticks
    {
        get
        {
            var count = Logarithm > 1 ? (int)Math.Round(Math.Log(High / Low, Logarithm)) : (int)Math.Floor(((High - Low) / Step) + 1e-6);
            for (var i = 0; i <= Math.Min(count, 1000); i++)
            {
                yield return Logarithm > 1 ? Low * Math.Pow(Logarithm, i) : Math.Round(Low + (i * Step), 12);
            }
        }
    }

    /// <summary>Lugar de un valor en el eje: 0 en su principio y 1 en su final.</summary>
    public double At(double value) => Logarithm > 1
        ? value <= 0 ? 0 : Math.Log(value / Low) / Math.Log(High / Low)
        : (value - Low) / (High - Low);

    /// <summary>
    /// La escala de Office: deja un 5 % de aire sobre los datos, empieza en cero salvo que estén todos muy juntos y lejos de
    /// él, y avanza de 1, 2 o 5 en 5, el paso más corto con el que los datos no pasan de <paramref name="most"/> divisiones.
    /// </summary>
    /// <param name="axis">Los límites puestos a mano.</param>
    /// <param name="air">Deja aire; en un radar, no.</param>
    public static ChartScale For(double min, double max, int most, ChartAxis axis, bool air = true)
    {
        if (axis.Logarithm > 1)
        {
            double Power(double value, Func<double, double> round) => Math.Pow(axis.Logarithm, round(Math.Log(value, axis.Logarithm) + (round(0.5) > 0 ? -1e-9 : 1e-9)));
            var bottom = axis.Min is > 0 ? axis.Min.Value : Math.Min(min > 0 ? Power(min, Math.Floor) : 1, 1);
            var top = axis.Max is { } fixedTop && fixedTop > bottom ? fixedTop : Math.Max(max > 0 ? Power(max, Math.Ceiling) : axis.Logarithm, bottom * axis.Logarithm);
            return new ChartScale(bottom, top, 1, axis.Logarithm);
        }

        if (max < min)
        {
            (min, max) = (0, 0);
        }

        var (low, high) = (Math.Min(min, 0), Math.Max(max, 0));
        if (min > 0 && max > min && (max - min) / max <= 1 / 6.0)
        {
            low = min - ((max - min) / 2);
        }
        else if (max < 0 && max > min && (max - min) / -min <= 1 / 6.0)
        {
            high = max + ((max - min) / 2);
        }

        low = axis.Min ?? low;
        high = axis.Max ?? high;
        if (high <= low)
        {
            (low, high) = axis.Min is null && axis.Max is { } top ? (top - 1, top) : (low, low + 1);
        }
        else if (air)
        {
            var margin = (high - low) * 0.05;
            high += axis.Max is null && max > 0 ? margin : 0;
            low -= axis.Min is null && min < 0 ? margin : 0;
        }

        most = Math.Clamp(most, 1, 10);
        var least = (high - low) / most;
        var power = Math.Pow(10, Math.Floor(Math.Log10(least)));
        var step = axis.Step is > 0 ? axis.Step.Value : new[] { 1d, 2, 5, 10 }.Select(m => m * power).First(s => s >= least * (1 - 1e-9));
        return new ChartScale(axis.Min ?? Down(step), axis.Max ?? Up(step), step);

        double Down(double s) => Math.Floor((low / s) + 1e-9) * s;
        double Up(double s) => axis.Min is { } from ? from + (Math.Ceiling(((high - from) / s) - 1e-9) * s) : Math.Ceiling((high / s) - 1e-9) * s;
    }
}
