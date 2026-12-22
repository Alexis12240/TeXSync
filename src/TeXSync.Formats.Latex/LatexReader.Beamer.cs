using System.Diagnostics.CodeAnalysis;
using System.Globalization;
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
