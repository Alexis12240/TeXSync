using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;

namespace TeXSync.Model;

/// <summary>Funciones de una fórmula de tabla, como las de Word.</summary>
public enum TableFunction
{
    Sum,
    Average,
    Min,
    Max,
    Count,
    Product,
}

/// <summary>Hacia dónde toma las celdas una fórmula.</summary>
public enum TableDirection
{
    Above,
    Left,
    Below,
    Right,
}

/// <summary>Datos en tablas: filas de encabezado que se repiten, ordenar y fórmulas.</summary>
public static partial class Editing
{
    /// <summary>
    /// Marca (o desmarca) como encabezado que se repite en cada página las filas desde la primera hasta la última de
    /// la selección, como «Repetir filas de título» de Word.
    /// </summary>
    public static Document SetHeaderRows(this Document document, CellRange range, bool repeat)
    {
        var table = (Table)document.BlockAt(range.Table);
        var last = repeat ? Math.Min(range.LastRow, table.Rows.Length - 1) : table.Rows.Length - 1;
        var rows = table.Rows.Select((row, i) => i <= last && row.RepeatHeader != repeat ? row with { RepeatHeader = repeat } : row).ToImmutableArray();
        return document.ReplaceAt(range.Table, table with { Rows = rows });
    }

    /// <summary>Índice de la celda que ocupa una columna de la rejilla; -1 si ninguna.</summary>
    public static int CellIndexOf(TableRow row, int column) => CellIndexAt(row, column);

    /// <summary>Se puede ordenar: sin celdas combinadas en vertical y todas las filas con las mismas columnas.</summary>
    public static bool CanSort(Table table) =>
        table.Rows.Length > 1 && table.Rows.All(r => r.Cells.All(c => c.Merge == VerticalMerge.None))
        && table.Rows.Select(r => r.Cells.Sum(c => Math.Max(c.GridSpan, 1))).Distinct().Count() == 1;

    /// <summary>
    /// Ordena las filas por el texto de una columna de la rejilla. Si todas las celdas de esa columna son números, se
    /// ordenan como números; si no, como texto en el idioma dado. Las filas de encabezado (las que se repiten, o la
    /// primera con <paramref name="header"/>) se quedan arriba. Con filas iguales se conserva su orden.
    /// </summary>
    public static Document SortTable(this Document document, BlockPath path, int column, bool descending, bool header, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        var table = (Table)document.BlockAt(path);
        if (!CanSort(table))
        {
            return document;
        }

        var fixedRows = Math.Max(header ? 1 : 0, table.Rows.TakeWhile(r => r.RepeatHeader).Count());
        var body = table.Rows.Skip(fixedRows).ToList();
        string Key(TableRow row) => CellIndexAt(row, column) is var cell and >= 0 ? row.Cells[cell].PlainText.Trim() : string.Empty;
        var numbers = body.Select(r => Number(Key(r), culture)).ToList();
        var numeric = numbers.All(n => n is not null);
        var order = Enumerable.Range(0, body.Count).ToList();
        var comparer = StringComparer.Create(culture, CompareOptions.IgnoreCase);
        order.Sort((a, b) =>
        {
            var compared = numeric ? numbers[a]!.Value.CompareTo(numbers[b]!.Value) : comparer.Compare(Key(body[a]), Key(body[b]));
            compared = descending ? -compared : compared;
            return compared != 0 ? compared : a.CompareTo(b);
        });
        var rows = table.Rows.Take(fixedRows).Concat(order.Select(i => body[i])).ToImmutableArray();
        return rows.SequenceEqual(table.Rows) ? document : document.ReplaceAt(path, table with { Rows = rows });
    }

    /// <summary>Código de campo de una fórmula de Word, con su formato de número si lo tiene.</summary>
    public static string FormulaField(TableFunction function, TableDirection direction, string? picture) =>
        $"={FunctionName(function)}({direction.ToString().ToUpperInvariant()})" + (string.IsNullOrEmpty(picture) ? string.Empty : $" \\# \"{picture}\"");

    /// <summary>
    /// Resultado de una fórmula en la celda <paramref name="row"/>, <paramref name="column"/> (de la rejilla): las
    /// celdas con número desde la vecina hacia <paramref name="direction"/>, hasta la primera sin número, como en Word.
    /// </summary>
    public static string EvaluateFormula(Table table, int row, int column, TableFunction function, TableDirection direction, string? picture, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(table);
        var values = new List<double>();
        var (dr, dc) = direction switch
        {
            TableDirection.Above => (-1, 0),
            TableDirection.Below => (1, 0),
            TableDirection.Left => (0, -1),
            _ => (0, 1),
        };
        for (var (r, c) = (row + dr, column + dc); r >= 0 && r < table.Rows.Length && c >= 0; (r, c) = (r + dr, c + dc))
        {
            var cell = CellIndexAt(table.Rows[r], c);
            if (cell < 0)
            {
                break;
            }

            // En horizontal se salta a la celda siguiente, por si ocupa varias columnas.
            if (dc != 0)
            {
                c = dc > 0 ? StartColumn(table.Rows[r], cell) + Math.Max(table.Rows[r].Cells[cell].GridSpan, 1) - 1 : StartColumn(table.Rows[r], cell);
            }

            if (Number(table.Rows[r].Cells[cell].PlainText.Trim(), culture) is { } value)
            {
                values.Add(value);
            }
            else if (values.Count > 0)
            {
                break;
            }
        }

        var result = function switch
        {
            TableFunction.Average => values.Count > 0 ? values.Average() : 0,
            TableFunction.Min => values.Count > 0 ? values.Min() : 0,
            TableFunction.Max => values.Count > 0 ? values.Max() : 0,
            TableFunction.Count => values.Count,
            TableFunction.Product => values.Count > 0 ? values.Aggregate(1d, (a, b) => a * b) : 0,
            _ => values.Sum(),
        };
        return FormatNumber(result, picture, culture);
    }

    /// <summary>Un número con una imagen de formato de Word (<c>#,##0.00</c>); el «%» de Word no multiplica por cien.</summary>
    public static string FormatNumber(double value, string? picture, CultureInfo culture)
    {
        if (string.IsNullOrEmpty(picture))
        {
            return Math.Round(value, 10).ToString("0.##########", culture);
        }

        var percent = picture.EndsWith('%');
        var text = value.ToString(percent ? picture[..^1] : picture, culture);
        return percent ? text + "%" : text;
    }

    private static string FunctionName(TableFunction function) => function switch
    {
        TableFunction.Average => "AVERAGE",
        TableFunction.Min => "MIN",
        TableFunction.Max => "MAX",
        TableFunction.Count => "COUNT",
        TableFunction.Product => "PRODUCT",
        _ => "SUM",
    };

    /// <summary>El número de una celda, con o sin separador de miles, moneda o «%»; <c>null</c> si no lo es.</summary>
    private static double? Number(string text, CultureInfo culture)
    {
        var cleaned = NumberNoise().Replace(text, string.Empty);
        if (cleaned.Length == 0)
        {
            return null;
        }

        return double.TryParse(cleaned, NumberStyles.Number, culture, out var value) || double.TryParse(cleaned, NumberStyles.Number, CultureInfo.InvariantCulture, out value)
            ? value
            : null;
    }

    [GeneratedRegex(@"[\s\u00A0$€£¥%]")]
    private static partial Regex NumberNoise();
}
