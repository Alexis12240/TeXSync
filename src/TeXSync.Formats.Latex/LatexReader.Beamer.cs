using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

// Presentaciones de la clase beamer.
internal sealed partial class LatexReader
{
    /// <summary>Lo dice la clase del documento: <c>beamer</c> es una presentación y las demás, artículos.</summary>
    private DocumentKind _kind;

    /// <summary>Diapositiva abierta que aún no tiene título: dónde empieza y su ámbito.</summary>
    private (int Position, Scope? Scope)? _slide;

    private bool IsInvisible(string name, [NotNullWhen(true)] out string? signature) =>
        LatexCommands.Invisible.TryGetValue(name, out signature) || (_kind == DocumentKind.Presentation && Beamer.Invisible.TryGetValue(name, out signature));

    private bool EndsParagraph(string name) =>
        LatexCommands.EndParagraph.Contains(name) || (_kind == DocumentKind.Presentation && name is "frametitle" or "framesubtitle" or "frame" or "titlepage" or "column");

    private bool HasText(string name) => LatexCommands.TextArguments.Contains(name) || (_kind == DocumentKind.Presentation && Beamer.TextArguments.Contains(name));

    private bool IsTransparent(string environment, [NotNullWhen(true)] out string? signature) =>
        LatexCommands.Transparent.TryGetValue(environment, out signature) || (_kind == DocumentKind.Presentation && Beamer.Transparent.TryGetValue(environment, out signature));

    /// <summary>Pasa las capas en las que se ve algo (<c>\\item&lt;2-&gt;</c>), que se conservan pero no se muestran.</summary>
    private int Overlay(int at, int end)
    {
        if (_kind != DocumentKind.Presentation || at >= end || _s[at] != '<')
        {
            return at;
        }

        var stop = at + 1;
        while (stop < end && (char.IsAsciiLetterOrDigit(_s[stop]) || _s[stop] is '+' or '-' or ',' or '.' or '|' or ':' or '@' or '(' or ')'))
        {
            stop++;
        }

        return stop < end && _s[stop] == '>' ? stop + 1 : at;
    }

    /// <summary>Las notas del orador, por el sitio de su <c>\\note</c>.</summary>
    private readonly SortedDictionary<int, string> _notes = [];

    /// <summary>Apunta un <c>\\note{...}</c>, que no se ve en la diapositiva; <c>\\note[item]</c> es un punto de una lista.</summary>
    private void ReadNote(int at, int next, int end)
    {
        if (LatexLexer.Arguments(_s, ref next, end, Beamer.Invisible["note"]) is [_, var option, { } content])
        {
            var parts = NoteBreak().Split((option is { } kind && _s[kind].Trim() == "item" ? "\\item " : string.Empty) + _s[content])
                .Select(p => p.StartsWith(@"\item", StringComparison.Ordinal) ? "• " + LatexLexer.PlainText(p, "\\item".Length, p.Length) : LatexLexer.PlainText(p, 0, p.Length));
            _notes[at] = string.Join('\n', parts).Trim('\n');
        }
    }

    /// <summary>Donde empieza otra línea de una nota.</summary>
    [GeneratedRegex(@"\\par(?![a-zA-Z])|(?=\\item(?![a-zA-Z]))|\\\\")]
    private static partial Regex NoteBreak();

    /// <summary>Da cada nota a la diapositiva en la que está o, si va suelta, a la de antes.</summary>
    private void PlaceNotes()
    {
        foreach (var (at, note) in _notes.Where(n => n.Value.Length > 0))
        {
            if (_source.Body.Blocks.FindLast(b => b.Start <= at && b.Node is Paragraph { StyleId: Slides.TitleStyle }) is { Node: Paragraph slide } block)
            {
                block.Node = slide with { Notes = slide.Notes is { } before ? before + "\n" + note : note };
            }
        }
    }

    private int _columnGroups;
    private bool? _hasFrames;

    /// <summary>
    /// ¿Hay diapositivas escritas? Un artículo al que se le acaba de cambiar la clase no las tiene: cada sección es una, como
    /// al convertirlo.
    /// </summary>
    private bool HasFrames => _hasFrames ??= FrameStart().IsMatch(_s, _source.Body.Start);

    [GeneratedRegex(@"\\(?:begin\s*\{frame\*?\}|frame(?![a-zA-Z]))")]
    private static partial Regex FrameStart();

    /// <summary>Las columnas de un <c>columns</c>, repartidas a lo ancho como la clase: lo que sobra va entre ellas.</summary>
    /// <param name="at">Tras <c>\begin{columns}</c>.</param>
    private ImmutableArray<SlideColumn> SlideColumns(int at)
    {
        var (content, _) = EnvironmentEnd("columns", at, _s.Length);
        if (content < 0)
        {
            return [];
        }

        var widths = ColumnStart().Matches(_s[at..content]).Select(m => (Measure(m.Groups["width"].Value) ?? (LineWidth / 2)) / LineWidth).ToList();
        if (widths.Count == 0 || widths.Exists(w => w <= 0))
        {
            return [];
        }

        var spare = 1 - widths.Sum();
        var gap = widths.Count > 1 ? spare / (widths.Count - 1) : 0;
        if (gap < 0.02 && widths.Count > 1)
        {
            // No sobra nada: el texto de una se pegaría al de la siguiente.
            var fit = (1 - (0.02 * (widths.Count - 1))) / widths.Sum();
            (widths, gap) = ([.. widths.Select(w => w * fit)], 0.02);
        }

        var left = widths.Count > 1 ? 0 : Math.Max(spare / 2, 0);
        var columns = ImmutableArray.CreateBuilder<SlideColumn>();
        _columnGroups++;
        foreach (var width in widths)
        {
            columns.Add(new SlideColumn(_columnGroups, columns.Count, left, width));
            left += width + gap;
        }

        return columns.ToImmutable();
    }

    [GeneratedRegex(@"\\(?:begin\{column\}|column(?![a-zA-Z]))\s*(?:<[^>]*>)?\s*(?:\[[^\]]*\])?\s*\{(?<width>[^{}]*)\}")]
    private static partial Regex ColumnStart();

    /// <summary>La columna que empieza dentro de <paramref name="columns"/>.</summary>
    private static SlideColumn? NextColumn(Frame columns)
    {
        var next = (columns.Column?.Index ?? -1) + 1;
        columns.Column = next < columns.Columns.Length ? columns.Columns[next] : columns.Column;
        return columns.Column;
    }

    /// <summary>Lo que mide la caja que abre un entorno; <c>null</c> si no es de los que tienen su ancho.</summary>
    private double? BoxWidth(string environment, int at)
    {
        var next = at + "\\begin{}".Length + environment.Length;
        var signature = environment switch { "minipage" => "ooom", "subfigure" or "subtable" or "column" => "om", _ => null };
        return signature is not null && LatexLexer.Arguments(_s, ref next, _s.Length, signature)[^1] is { } width && Measure(_s[width]) is > 10 and var measured ? Math.Min(measured, LineWidth) : null;
    }

    /// <summary>El título y el subtítulo que siguen a <c>\\begin{frame}</c>; uno vacío se salta.</summary>
    private List<(string Style, int Open, int Close)> SlideTitles(ref int next, int end)
    {
        var titles = new List<(string, int, int)>();
        var at = next;
        foreach (var style in (ReadOnlySpan<string>)[Slides.TitleStyle, Slides.SubtitleStyle])
        {
            var open = LatexLexer.Blank(_s, at, end);
            if (open >= end || _s[open] != '{' || LatexLexer.CloseBrace(_s, open, end) is not (> 0 and var close))
            {
                break;
            }

            at = close + 1;
            if (LatexLexer.Blank(_s, open + 1, close) < close)
            {
                titles.Add((style, open, close));
            }
            else if (titles.Count == 0)
            {
                next = at;
            }
        }

        return titles;
    }

    /// <summary>Dónde se cierra el título de un recuadro (<c>\\begin{block}{Título}</c>); <c>null</c> si no lleva o está vacío.</summary>
    private int? BoxTitle(string environment, ref int next, int end)
    {
        if (_kind != DocumentKind.Presentation || environment is not ("block" or "alertblock" or "exampleblock"))
        {
            return null;
        }

        next = Overlay(next, end);
        var open = LatexLexer.Blank(_s, next, end);
        if (open >= end || _s[open] != '{' || LatexLexer.CloseBrace(_s, open, end) is not (> 0 and var close))
        {
            return null;
        }

        var empty = LatexLexer.Blank(_s, open + 1, close) >= close;
        next = empty ? close + 1 : open;
        return empty ? null : close;
    }

    private void ReadBeamerClass(List<(string Key, string Value)> options, Dictionary<string, double> margins)
    {
        _kind = DocumentKind.Presentation;
        _fontSize = 11;
        _numberedLevels = 0;
        (_parIndent, _parSkip) = (0, 0);
        string? ratio = null;
        foreach (var (key, value) in options)
        {
            _language ??= Language(key);
            ratio = key == "aspectratio" ? value : ratio;
            if (key.EndsWith("pt", StringComparison.Ordinal) && int.TryParse(key[..^2], NumberStyles.None, CultureInfo.InvariantCulture, out var size))
            {
                _fontSize = size;
            }
        }

        // La clase ya define los teoremas de siempre, sin numerar.
        foreach (var (environment, english, spanish) in Beamer.Theorems)
        {
            _theorems.TryAdd(environment, new Theorem(_language?.StartsWith("es", StringComparison.Ordinal) == true || _s.Contains("spanish", StringComparison.Ordinal) ? spanish : english, null, string.Empty, true));
        }

        var (width, height) = Beamer.SizeOf(ratio);
        (margins["paperwidth"], margins["paperheight"]) = (width.Points, height.Points);
        (margins["left"], margins["right"]) = (Beamer.Margins.Left.Points, Beamer.Margins.Right.Points);
        (margins["top"], margins["bottom"]) = (Beamer.Margins.Top.Points, Beamer.Margins.Bottom.Points);
    }

    /// <summary><c>\setbeamersize{text margin left=1cm, text margin right=1cm}</c>.</summary>
    private void ReadBeamerSize(string options, Dictionary<string, double> margins)
    {
        foreach (var (key, value) in SplitOptions(options))
        {
            if (key is "text margin left" or "text margin right" && Measure(value) is { } points)
            {
                margins[key["text margin ".Length..]] = points;
            }
        }
    }
}
