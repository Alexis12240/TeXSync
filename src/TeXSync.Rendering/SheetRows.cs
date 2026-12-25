using Avalonia;

namespace TeXSync.Rendering;

/// <summary>
/// Dónde va cada hoja: una debajo de otra y, al alejar el zoom hasta que sobra sitio, tantas por fila como quepan. Se sabe sin
/// crear ninguna, así que la barra de desplazamiento es exacta también con mil páginas.
/// </summary>
internal sealed class SheetRows
{
    /// <summary>Una hoja más alta que esta parte de la ventana se está leyendo: va sola aunque quepa otra a su lado.</summary>
    private const double Alone = 0.9;

    /// <summary>Lo que se deja libre a cada lado.</summary>
    private const double Side = 24;

    /// <summary>El sitio de cada hoja. La X se cuenta desde el centro de la vista.</summary>
    private readonly Rect[] _places;

    /// <param name="sizes">El tamaño de cada hoja con el zoom puesto.</param>
    /// <param name="view">El de la ventana.</param>
    /// <param name="gap">El hueco sobre la primera hoja, bajo cada una y entre las de una fila.</param>
    /// <param name="step">El alto de cada una si se ven de una en una, llenando la ventana; 0 si no.</param>
    public SheetRows(IReadOnlyList<Size> sizes, Size view, double gap, double step = 0)
    {
        _places = new Rect[sizes.Count];
        if (sizes.Count == 0)
        {
            return;
        }

        var (width, height) = (sizes.Max(s => s.Width), sizes.Max(s => s.Height));
        var fit = (int)((view.Width - (Side * 2) + gap) / (width + gap));
        Columns = step > 0 || height > (view.Height - (gap * 2)) * Alone ? 1 : Math.Clamp(fit, 1, sizes.Count);
        var row = (Columns * (width + gap)) - gap;
        var top = step > 0 ? 0 : gap;
        for (var i = 0; i < sizes.Count; i += Columns)
        {
            var tallest = 0.0;
            for (var j = i; j < Math.Min(i + Columns, sizes.Count); j++)
            {
                var size = sizes[j];
                var middle = (-row / 2) + ((j - i) * (width + gap)) + (width / 2);
                _places[j] = new Rect(middle - (size.Width / 2), top + (step > 0 ? (step - size.Height) / 2 : 0), size.Width, size.Height);
                tallest = Math.Max(tallest, size.Height);
            }

            top += step > 0 ? step : tallest + gap;
        }

        Extent = new Size(row, top);
    }

    public int Columns { get; } = 1;

    public int Count => _places.Length;

    /// <summary>Lo que ocupan todas.</summary>
    public Size Extent { get; }

    /// <summary>El sitio de una hoja, desde 0, en una vista así de ancha.</summary>
    public Rect Place(int index, double width)
    {
        var place = _places[index];
        return place.WithX(Math.Round((width / 2) + place.X));
    }

    /// <summary>La primera hoja de la última fila que empieza a <paramref name="y"/> o antes.</summary>
    public int RowAt(double y)
    {
        var (low, high) = (0, ((_places.Length - 1) / Columns) + 1);
        while (high - low > 1)
        {
            var middle = (low + high) / 2;
            (low, high) = _places[middle * Columns].Y <= y ? (middle, high) : (low, middle);
        }

        return low * Columns;
    }

    /// <summary>Las hojas que se ven, de la primera a la última, entre dos alturas.</summary>
    public (int First, int Last) Between(double top, double bottom)
    {
        var first = RowAt(top);
        if (first + Columns < Count && Enumerable.Range(first, Columns).All(i => _places[i].Bottom < top))
        {
            first += Columns;
        }

        return (first, Math.Min(Math.Max(first, RowAt(bottom)) + Columns, Count) - 1);
    }

    /// <summary>La hoja más cercana a un punto de una vista así de ancha.</summary>
    public int Nearest(Point point, double width)
    {
        var row = RowAt(point.Y + (Side / 2));
        return Enumerable.Range(row, Math.Min(Columns, Count - row)).MinBy(i => Place(i, width) is var p && point.X < p.X ? p.X - point.X : Math.Max(0, point.X - p.Right));
    }
}
