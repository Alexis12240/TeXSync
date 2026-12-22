using System.Globalization;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

// Presentaciones de la clase beamer.
internal sealed partial class LatexReader
{
    /// <summary>Lo dice la clase del documento: <c>beamer</c> es una presentación y las demás, artículos.</summary>
    private DocumentKind _kind;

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
