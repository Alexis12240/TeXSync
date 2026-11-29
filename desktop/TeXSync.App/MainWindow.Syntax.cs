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
        var (start, end) = pane.SyntaxReady && pane.LastColoredSource is { } previous
            ? ChangedCodeLines(previous, source) : (0, source.Length);
        pane.LastColoredSource = source;
        pane.SyntaxReady = false;
        var match = source.Length <= 512 * 1024 ? latexTokens.Match(source, start, end - start) : Match.Empty;
        var resetRange = true;
        ApplyColors();

        void ApplyColors()
        {
            if (closed || pane.View != DocumentView.Latex || !ReferenceEquals(pane.LastColoredSource, source))
            {
                return;
            }
            var doc = pane.Code.Document;
            var readOnly = pane.Code.IsReadOnly;
            if (readOnly)
            {
                pane.Code.IsReadOnly = false;
            }
            doc.BatchDisplayUpdates();
            try
            {
                if (resetRange)
                {
                    SetRangeColor(doc.GetRange(start, end), ink.Color);
                    resetRange = false;
                }
                for (var batch = 0; match.Success && batch < 128; batch++, match = match.NextMatch())
                {
                var token = match.ValueSpan;
                var color = darkTheme ? token[0] switch
                {
                    '%' => Microsoft.UI.ColorHelper.FromArgb(255, 134, 226, 177),
                    '[' => Microsoft.UI.ColorHelper.FromArgb(255, 253, 193, 136),
                    '\\' when token.StartsWith(@"\begin{") || token.StartsWith(@"\end{") =>
                        Microsoft.UI.ColorHelper.FromArgb(255, 181, 236, 213),
                    '\\' => Microsoft.UI.ColorHelper.FromArgb(255, 133, 220, 209),
                    '$' or '^' or '_' => Microsoft.UI.ColorHelper.FromArgb(255, 255, 167, 210),
                    _ => Microsoft.UI.ColorHelper.FromArgb(255, 233, 208, 151),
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
                if (readOnly)
                {
                    pane.Code.IsReadOnly = true;
                }
            }
            pane.SyntaxReady = !match.Success;
            if (match.Success)
            {
                pane.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, ApplyColors);
            }
        }
    }

    private static (int Start, int End) ChangedCodeLines(string previous, string source)
    {
        var first = 0;
        var limit = Math.Min(previous.Length, source.Length);
        while (first < limit && previous[first] == source[first])
        {
            first++;
        }
        var previousEnd = previous.Length;
        var end = source.Length;
        while (previousEnd > first && end > first && previous[previousEnd - 1] == source[end - 1])
        {
            previousEnd--;
            end--;
        }
        var start = first == 0 ? 0 : source.LastIndexOf('\n', first - 1) + 1;
        var nextLine = source.IndexOf('\n', end);
        return (start, nextLine < 0 ? source.Length : nextLine + 1);
    }

    private static void SetRangeColor(ITextRange range, Windows.UI.Color color)
    {
        var format = range.CharacterFormat;
        format.ForegroundColor = color;
        range.CharacterFormat = format;
    }
}
