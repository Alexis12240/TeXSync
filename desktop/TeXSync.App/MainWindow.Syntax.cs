using System.Text.RegularExpressions;
using Microsoft.UI.Text;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private static readonly Regex latexTokens = new(
        @"\\(?:begin|end)\{[A-Za-z*]+\}|\\[A-Za-z@]+|\\[^\n]|%[^\n]*|\[[^\]\n]*\]|[{}$^_]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static string CodeText(DocumentPane pane)
    {
        pane.Code.Document.GetText(TextGetOptions.UseLf, out var text);
        return text;
    }

    private void ColorCode(DocumentPane pane, string source)
    {
        if (pane.LastColoredSource == source)
        {
            return;
        }
        pane.LastColoredSource = source;
        var doc = pane.Code.Document;
        var readOnly = pane.Code.IsReadOnly;
        pane.Code.IsReadOnly = false;
        doc.BatchDisplayUpdates();
        try
        {
            SetRangeColor(doc.GetRange(0, source.Length),
                darkCode ? Microsoft.UI.ColorHelper.FromArgb(255, 226, 232, 240) : ink.Color);
            if (source.Length > 128 * 1024)
            {
                return;
            }
            foreach (Match match in latexTokens.Matches(source))
            {
                var token = match.ValueSpan;
                var color = darkCode ? token[0] switch
                {
                    '%' => Microsoft.UI.ColorHelper.FromArgb(255, 134, 226, 177),
                    '[' => Microsoft.UI.ColorHelper.FromArgb(255, 253, 193, 136),
                    '\\' when token.StartsWith(@"\begin{") || token.StartsWith(@"\end{") =>
                        Microsoft.UI.ColorHelper.FromArgb(255, 219, 168, 255),
                    '\\' => Microsoft.UI.ColorHelper.FromArgb(255, 143, 189, 255),
                    '$' or '^' or '_' => Microsoft.UI.ColorHelper.FromArgb(255, 255, 167, 210),
                    _ => Microsoft.UI.ColorHelper.FromArgb(255, 171, 184, 206),
                } : token[0] switch
                {
                    '%' => Microsoft.UI.ColorHelper.FromArgb(255, 15, 118, 87),
                    '[' => Microsoft.UI.ColorHelper.FromArgb(255, 151, 68, 18),
                    '\\' when token.StartsWith(@"\begin{") || token.StartsWith(@"\end{") =>
                        Microsoft.UI.ColorHelper.FromArgb(255, 126, 34, 146),
                    '\\' => accent.Color,
                    '$' or '^' or '_' => Microsoft.UI.ColorHelper.FromArgb(255, 153, 36, 89),
                    _ => muted.Color,
                };
                SetRangeColor(doc.GetRange(match.Index, match.Index + match.Length), color);
            }
        }
        finally
        {
            doc.ApplyDisplayUpdates();
            pane.Code.IsReadOnly = readOnly;
        }
    }

    private static void SetRangeColor(ITextRange range, Windows.UI.Color color)
    {
        var format = range.CharacterFormat;
        format.ForegroundColor = color;
        range.CharacterFormat = format;
    }
}
