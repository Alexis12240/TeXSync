using System.Text;
using System.Text.RegularExpressions;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private static readonly Regex environmentLines = new(
        @"(?m)^[ \t]*\\(begin|end)\{([^{}\r\n]+)\}[^\n]*", RegexOptions.CultureInvariant);

    private static void ToggleCodeEnvironment(DocumentPane pane)
    {
        if (pane.CodeFold is not null)
        {
            ClearCodeFold(pane);
            return;
        }
        var source = CodeText(pane);
        var caret = pane.Code.Document.Selection.StartPosition;
        var nesting = new Stack<Match>();
        (int Start, int End)? candidate = null;
        foreach (Match match in environmentLines.Matches(source))
        {
            if (match.Groups[1].ValueSpan.SequenceEqual("begin"))
            {
                nesting.Push(match);
            }
            else if (nesting.TryPop(out var begin) && begin.Groups[2].Value == match.Groups[2].Value &&
                     begin.Index <= caret && caret <= match.Index + match.Length)
            {
                var start = begin.Index + begin.Length + 1;
                if (start < match.Index)
                {
                    candidate = (start, match.Index);
                    break;
                }
            }
        }
        if (candidate is not { } range)
        {
            return;
        }
        SelectCode(pane, range.Start - 1, 0);
        pane.CodeFold = (1 + source.AsSpan(0, range.Start).Count('\n'),
            source.AsSpan(0, range.End).Count('\n'));
        SetCodeHidden(pane, range.Start, range.End, FormatEffect.On);
        pane.CodeLineCount = -1;
        RefreshLineNumbers(pane, source);
    }

    private static void ClearCodeFold(DocumentPane pane)
    {
        if (pane.CodeFold is null)
        {
            return;
        }
        pane.CodeFold = null;
        pane.CodeLineCount = -1;
        SetCodeHidden(pane, 0, CodeText(pane).Length, FormatEffect.Off);
        RefreshLineNumbers(pane, CodeText(pane));
    }

    private static void SetCodeHidden(DocumentPane pane, int start, int end, FormatEffect hidden)
    {
        if (start >= end)
        {
            return;
        }
        var readOnly = pane.Code.IsReadOnly;
        pane.Code.IsReadOnly = false;
        try
        {
            var range = pane.Code.Document.GetRange(start, end);
            var format = range.CharacterFormat;
            format.Hidden = hidden;
            range.CharacterFormat = format;
        }
        finally
        {
            pane.Code.IsReadOnly = readOnly;
        }
    }

    private static void ConnectCodeScroll(DocumentPane pane)
    {
        if (pane.CodeScroll is not null)
        {
            return;
        }
        if (FindScrollViewer(pane.Code) is { } scroll)
        {
            pane.CodeScroll = scroll;
            scroll.ViewChanged += (_, _) => SyncCodeScroll(pane);
            SyncCodeScroll(pane);
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if ((child as ScrollViewer ?? FindScrollViewer(child)) is { } scroll)
            {
                return scroll;
            }
        }
        return null;
    }

    private static void SyncCodeScroll(DocumentPane pane)
    {
        if (pane.CodeScroll is { } scroll)
        {
            pane.CodeGutter.ChangeView(null, scroll.VerticalOffset, null, disableAnimation: true);
        }
    }

    private static void RefreshLineNumbers(DocumentPane pane, string source)
    {
        var lines = 1;
        foreach (var c in source)
        {
            if (c == '\n')
            {
                lines++;
            }
        }
        if (lines != pane.CodeLineCount)
        {
            var numbers = new StringBuilder();
            for (var line = 1; line <= lines; line++)
            {
                if (pane.CodeFold is { } fold && line >= fold.FirstLine && line <= fold.LastLine)
                {
                    continue;
                }
                if (numbers.Length > 0)
                {
                    numbers.Append('\n');
                }
                numbers.Append(line);
            }
            pane.CodeLineCount = lines;
            pane.LineNumbers.Text = numbers.ToString();
        }
        UpdateCodePosition(pane);
    }

    private static void UpdateCodePosition(DocumentPane pane)
    {
        var text = CodeText(pane);
        var end = Math.Clamp(pane.Code.Document.Selection.StartPosition, 0, text.Length);
        var line = 1;
        var start = 0;
        for (var i = 0; i < end; i++)
        {
            if (text[i] == '\r' || text[i] == '\n' && (i == 0 || text[i - 1] != '\r'))
            {
                line++;
                start = i + 1;
            }
            else if (text[i] == '\n')
            {
                start = i + 1;
            }
        }
        pane.CodePosition.Text = $"Línea {line}, columna {end - start + 1}";
    }
}
