using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text;

namespace TeXSync.Model;

/// <summary>Instrucción de un campo separada en sus partes: <c>REF fig_1 \h</c> es el campo REF de <c>fig_1</c> con <c>\h</c>.</summary>
public sealed class FieldCode
{
    public const string Contents = "TOC";
    public const string Bibliography = "BIBLIOGRAPHY";
    public const string Index = "INDEX";

    private readonly List<string> _parts = [];

    private FieldCode(string instruction)
    {
        for (var i = 0; i < instruction.Length;)
        {
            if (char.IsWhiteSpace(instruction[i]))
            {
                i++;
                continue;
            }

            var quoted = instruction[i] == '"';
            var start = quoted ? i + 1 : i;
            var end = start;
            while (end < instruction.Length && (quoted ? instruction[end] != '"' : !char.IsWhiteSpace(instruction[end])))
            {
                end++;
            }

            _parts.Add(instruction[start..end]);
            i = quoted ? end + 1 : end;
        }
    }

    /// <summary>Instrucciones ya separadas: se consultan todas con cada pulsación.</summary>
    private static readonly ConcurrentDictionary<string, FieldCode> Parsed = new(StringComparer.Ordinal);

    public static FieldCode? Parse(string? instruction)
    {
        if (instruction is null)
        {
            return null;
        }

        if (Parsed.TryGetValue(instruction, out var code))
        {
            return code;
        }

        if (Parsed.Count > 8192)
        {
            Parsed.Clear();
        }

        return Parsed[instruction] = new FieldCode(instruction);
    }

    /// <summary>Nombre del campo en mayúsculas.</summary>
    public string Name => _parts.Count > 0 ? _parts[0].ToUpperInvariant() : string.Empty;

    /// <summary>Es una lista que se compone con el documento: la tabla de contenido, la de ilustraciones o el índice alfabético.</summary>
    public bool IsList => Name is Contents or Index;

    /// <summary>Primer argumento que no es un modificador: el marcador, la dirección o el nombre de la secuencia.</summary>
    public string Argument => _parts.Count > 1 && !_parts[1].StartsWith('\\') ? _parts[1] : string.Empty;

    /// <summary>
    /// Formato del número que pide el modificador <c>\*</c> (<c>\* roman</c>, <c>\* ALPHABETIC</c>, <c>\* ArabicDash</c>);
    /// <c>null</c> si no pide ninguno. La inicial mayúscula pide letras o romanos en mayúsculas, como en Word.
    /// </summary>
    public NumberFormat? Format
    {
        get
        {
            for (var i = 1; i < _parts.Count; i++)
            {
                var name = _parts[i] == "\\*" && i + 1 < _parts.Count ? _parts[i + 1] : _parts[i].StartsWith("\\*", StringComparison.Ordinal) ? _parts[i][2..] : null;
                NumberFormat? format = name?.ToUpperInvariant() switch
                {
                    "ROMAN" => char.IsUpper(name[0]) ? NumberFormat.UpperRoman : NumberFormat.LowerRoman,
                    "ALPHABETIC" => char.IsUpper(name[0]) ? NumberFormat.UpperLetter : NumberFormat.LowerLetter,
                    "ARABIC" => NumberFormat.Arabic,
                    "ARABICDASH" => NumberFormat.Dashed,
                    _ => null,
                };
                if (format is not null)
                {
                    return format;
                }
            }

            return null;
        }
    }

    /// <summary>Lleva el modificador <c>\x</c>.</summary>
    public bool Has(char option) => _parts.Exists(p => p.Length == 2 && p[0] == '\\' && char.ToLowerInvariant(p[1]) == option);

    /// <summary>Lo que sigue al modificador <c>\x</c>; <c>null</c> si no está.</summary>
    public string? Value(char option)
    {
        var at = _parts.FindIndex(p => p.Length == 2 && p[0] == '\\' && char.ToLowerInvariant(p[1]) == option);
        return at >= 0 && at + 1 < _parts.Count ? _parts[at + 1] : null;
    }

    /// <summary>Lo que sigue a cada <c>\x</c>, en orden: las claves de una cita con varias obras (<c>\m</c>).</summary>
    public IEnumerable<string> Values(char option)
    {
        for (var i = 0; i + 1 < _parts.Count; i++)
        {
            if (_parts[i].Length == 2 && _parts[i][0] == '\\' && char.ToLowerInvariant(_parts[i][1]) == option)
            {
                yield return _parts[i + 1];
            }
        }
    }

    /// <summary>Lo cita por el número de su párrafo (título o elemento de lista), no por su texto.</summary>
    public bool ByNumber => Has('r') || Has('n') || Has('w');
}

/// <summary>Lo que hay en un marcador.</summary>
/// <param name="Paragraph">Párrafo donde empieza.</param>
/// <param name="Block">Bloque del cuerpo que lo contiene.</param>
/// <param name="Label">Número del párrafo si es un título o un elemento de lista.</param>
/// <param name="Text">Texto del tramo marcado.</param>
public sealed record ReferenceTarget(Paragraph Paragraph, int Block, string? Label, string Text)
{
    /// <summary>Número de la secuencia (campo <c>SEQ</c>) que hay dentro del tramo, con el del título que lo antecede.</summary>
    public string? Number { get; init; }

    /// <summary>Es el número de una ecuación.</summary>
    public bool IsEquation { get; init; }
}

/// <summary>Título o leyenda, para componer un índice.</summary>
/// <param name="Level">Nivel del título; 0 en una leyenda.</param>
public sealed record OutlineEntry(int Level, string? Number, Paragraph Paragraph, int Block)
{
    /// <summary>El número va separado del título por un espacio, y no por una tabulación.</summary>
    public bool Joined { get; init; }
}

/// <summary>
/// Numeración de un documento en una pasada: secuencias, ecuaciones, marcadores, títulos y leyendas. Con
/// <paramref name="live"/> los números se cuentan; si no, son los textos guardados.
/// </summary>
public sealed class ReferenceIndex
{
    private readonly StyleSheet _styles;
    private readonly ListCounter _counter;
    private readonly bool _live;
    private readonly Dictionary<string, int> _sequences = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _restarts = new(StringComparer.OrdinalIgnoreCase);
    private readonly string[] _numbers = new string[10];
    private readonly int[] _headingCounts = new int[10];
    private int _block;

    /// <summary>Marcadores abiertos: su texto hasta ahora y el número de secuencia que contienen.</summary>
    private readonly Dictionary<string, (StringBuilder Text, StringBuilder Number, Paragraph Paragraph, int Block, string? Label)> _open = new(StringComparer.OrdinalIgnoreCase);

    public ReferenceIndex(Document document, bool live)
    {
        ArgumentNullException.ThrowIfNull(document);
        _styles = document.Styles;
        _counter = new ListCounter(document.Styles);
        _live = live;
        for (_block = 0; _block < document.Blocks.Length; _block++)
        {
            Visit(document.Blocks[_block]);
        }

        foreach (var name in _open.Keys.ToList())
        {
            Close(name);
        }
    }

    /// <summary>Marcadores por nombre, que como en Word no distingue mayúsculas.</summary>
    public Dictionary<string, ReferenceTarget> Targets { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Todos los títulos del cuerpo, en orden, también los que no van en la tabla de contenido.</summary>
    public List<OutlineEntry> Outline { get; } = [];

    /// <summary>Títulos del cuerpo que van en la tabla de contenido, en orden.</summary>
    public List<OutlineEntry> Headings { get; } = [];

    /// <summary>Leyendas numeradas por nombre de su secuencia, en orden.</summary>
    public Dictionary<string, List<OutlineEntry>> Captions { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Valor contado de cada campo <c>SEQ</c> o <c>STYLEREF</c> y de cada ecuación numerada, en el orden del documento.</summary>
    internal Queue<string> Counted { get; } = new();

    private void Visit(Block block)
    {
        switch (block)
        {
            case Paragraph paragraph:
                Visit(paragraph);
                break;
            case Table table:
                foreach (var row in table.Rows)
                {
                    foreach (var cell in row.Cells)
                    {
                        foreach (var inner in cell.Blocks)
                        {
                            Visit(inner);
                        }
                    }
                }

                break;
        }
    }

    private void Visit(Paragraph paragraph)
    {
        var next = _counter.Next(paragraph);
        var label = next is { Level.Word: { Length: > 0 } word } && next.Value.Label.StartsWith(word, StringComparison.Ordinal) ? next.Value.Label[word.Length..].TrimStart() : next?.Label;
        var style = _styles.Resolve(paragraph.StyleId);
        if ((style.HeadingLevel ?? style.UnlistedLevel) is >= 1 and <= 9 and var depth)
        {
            Outline.Add(new OutlineEntry(depth, label, paragraph, _block));
        }

        if (style.HeadingLevel is >= 1 and <= 9 and var level && paragraph.PlainText.Length + paragraph.Inlines.Length > 0)
        {
            if (!string.IsNullOrEmpty(label))
            {
                _numbers[level] = label.TrimEnd('.');
                for (var deeper = level; deeper < _headingCounts.Length; deeper++)
                {
                    _headingCounts[deeper]++;
                }
            }

            if (!paragraph.Unlisted)
            {
                Headings.Add(new OutlineEntry(level, label, paragraph, _block) { Joined = next?.Level.Suffix == ListSuffix.Space });
            }
        }

        string? sequence = null;
        var number = new StringBuilder();
        for (var i = 0; i < paragraph.Inlines.Length; i++)
        {
            var inline = paragraph.Inlines[i];
            var text = inline.PlainText;
            var counted = false;
            if (inline is Bookmark mark)
            {
                if (mark.IsEnd)
                {
                    Close(mark.Name);
                }
                else
                {
                    _open[mark.Name] = (new StringBuilder(), new StringBuilder(), paragraph, _block, label);
                }

                continue;
            }

            if (inline is Equation { Numbers.IsEmpty: false } equation)
            {
                Visit(equation, paragraph);
            }
            else if (inline.Field is { } instruction && FieldCode.Parse(instruction)! is { Name: "SEQ" or "STYLEREF" } code)
            {
                counted = true;
                if (_live && inline is TextRun)
                {
                    // Los fragmentos siguientes del mismo resultado no cuentan otra vez.
                    text = i > 0 && paragraph.Inlines[i - 1].Field == instruction ? string.Empty : code.Name == "SEQ" ? Next(code) : HeadingNumber(code);
                    Counted.Enqueue(text);
                }

                sequence ??= code.Name == "SEQ" ? code.Argument : null;
            }

            if (counted || (number.Length > 0 && sequence is null && text is "." or "-"))
            {
                number.Append(text);
            }

            foreach (var (open, digits, _, _, _) in _open.Values)
            {
                open.Append(text);
                if (counted || (digits.Length > 0 && text is "." or "-"))
                {
                    digits.Append(text);
                }
            }
        }

        if (sequence is not null)
        {
            if (!Captions.TryGetValue(sequence, out var captions))
            {
                Captions[sequence] = captions = [];
            }

            captions.Add(new OutlineEntry(0, number.ToString(), paragraph, _block));
        }
    }

    private void Visit(Equation equation, Paragraph paragraph)
    {
        foreach (var number in equation.Numbers)
        {
            if (number is null)
            {
                continue;
            }

            var text = number.Text;
            if (_live && number.Automatic)
            {
                var count = number.Part > 1 ? _sequences.GetValueOrDefault("\\equation").ToString(System.Globalization.CultureInfo.InvariantCulture) : Next("\\equation", number.Within);
                text = (number.Within > 0 && _numbers[number.Within] is { } prefix ? prefix + "." : string.Empty) + count + number.Letter;
                Counted.Enqueue(text);
            }

            Cite(number.Group, text[..^number.Letter.Length]);
            Cite(number.Label, text);
        }

        void Cite(string? label, string text)
        {
            if (label is not null)
            {
                Targets.TryAdd(label, new ReferenceTarget(paragraph, _block, null, text) { Number = text, IsEquation = true });
            }
        }
    }

    private void Close(string name)
    {
        if (_open.Remove(name, out var mark))
        {
            Targets.TryAdd(name, new ReferenceTarget(mark.Paragraph, mark.Block, string.IsNullOrEmpty(mark.Label) ? null : mark.Label, mark.Text.ToString())
            {
                Number = mark.Number.Length > 0 ? mark.Number.ToString() : null,
            });
        }
    }

    private string HeadingNumber(FieldCode code) => int.TryParse(code.Argument, out var level) && level is >= 1 and <= 9 ? _numbers[level] ?? "0" : string.Empty;

    private string Next(FieldCode code) =>
        code.Has('c') ? _sequences.GetValueOrDefault(code.Argument).ToString(System.Globalization.CultureInfo.InvariantCulture) // El último, sin avanzar.
            : int.TryParse(code.Value('r'), out var restart) ? (_sequences[code.Argument] = restart).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : Next(code.Argument, int.TryParse(code.Value('s'), out var level) ? Math.Clamp(level, 0, 9) : 0);

    private string Next(string sequence, int within)
    {
        if (within > 0 && _restarts.GetValueOrDefault(sequence) != _headingCounts[within])
        {
            _restarts[sequence] = _headingCounts[within];
            _sequences[sequence] = 0;
        }

        var value = _sequences[sequence] = _sequences.GetValueOrDefault(sequence) + 1;
        return value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
