using System.Collections.Immutable;
using System.Globalization;
using TeXSync.Model;

namespace TeXSync.Formats.Pptx;

/// <summary>
/// Pasa los niveles de texto de PowerPoint a estilos de párrafo y listas del modelo. PowerPoint no tiene estilos con
/// nombre: cada combinación distinta de valores heredados es uno.
/// </summary>
internal sealed class StyleBook(PptxSource source)
{
    private readonly Dictionary<(TextLevel Level, int Number, SlideRole Role), string> _ids = [];
    private readonly Dictionary<string, int> _lists = new(StringComparer.Ordinal);
    private readonly ImmutableDictionary<string, ParagraphStyle>.Builder _styles = ImmutableDictionary.CreateBuilder<string, ParagraphStyle>(StringComparer.Ordinal);
    private readonly ImmutableDictionary<int, ListDefinition>.Builder _definitions = ImmutableDictionary.CreateBuilder<int, ListDefinition>();
    private readonly HashSet<(SlideRole, int)> _offered = [];

    /// <summary>El estilo del nivel <paramref name="number"/> de un texto con estos niveles.</summary>
    public string Style(TextLevel[] levels, int number, SlideRole role)
    {
        var level = levels[number];
        if (_ids.TryGetValue((level, number, role), out var id))
        {
            return id;
        }

        id = string.Create(CultureInfo.InvariantCulture, $"Slide{_ids.Count + 1}");
        _ids[(level, number, role)] = id;
        source.Styles[id] = (level, number);
        var name = role switch
        {
            SlideRole.Title => "Título de diapositiva",
            SlideRole.Subtitle => "Subtítulo de diapositiva",
            SlideRole.Body => string.Create(CultureInfo.InvariantCulture, $"Contenido, nivel {number + 1}"),
            SlideRole.Footer => "Pie de diapositiva",
            _ => number == 0 ? "Texto" : string.Create(CultureInfo.InvariantCulture, $"Texto, nivel {number + 1}"),
        };
        var list = level.Bullet is { Format: not NumberFormat.None } ? new ListItem(List(levels), number) : (ListItem?)null;
        _styles[id] = level.ToStyle(id, name, role == SlideRole.Title ? 1 : null, list) with
        {
            // En la galería, solo el primero de cada papel y nivel.
            Depth = number,
            Quick = number < 5 && role is not SlideRole.Footer && _offered.Add((role, number)),
            Priority = role switch { SlideRole.Title => 1, SlideRole.Subtitle => 2, SlideRole.Body => 10 + number, _ => 20 + number },
        };
        return id;
    }

    /// <summary>La lista con las viñetas de estos niveles.</summary>
    public int List(TextLevel[] levels)
    {
        var definition = levels.Select((l, i) => l.ToListLevel(i)).ToImmutableArray();
        var key = string.Join('|', definition);
        if (!_lists.TryGetValue(key, out var number))
        {
            _lists[key] = number = _lists.Count + 1;
            _definitions[number] = new ListDefinition(number, definition);
        }

        return number;
    }

    /// <param name="normal">El texto sin más: el de un cuadro de texto nuevo.</param>
    /// <param name="language">Idioma del texto, para el corrector y la conversión a otros formatos.</param>
    public StyleSheet Build(TextLevel normal, string? language) => new(
        _styles.ToImmutableDictionary(s => s.Key, s => s.Value with { Language = language }, StringComparer.Ordinal),
        ImmutableDictionary<string, BorderSet>.Empty,
        normal.ToStyle(null, "Texto", null, null) with { Language = language })
    {
        Lists = _definitions.ToImmutable(),
        DefaultTabStop = 72,
        AddsParagraphSpacing = true, // PowerPoint suma los dos espacios; Word deja el mayor.
    };
}
