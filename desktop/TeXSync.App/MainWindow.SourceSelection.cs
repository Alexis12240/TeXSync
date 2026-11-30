using Microsoft.UI.Text;
using Microsoft.UI.Xaml;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private void RevealLinkedSource(DocumentPane from, uint start = 0, uint end = 0, uint asset = uint.MaxValue)
    {
        if (!panes.Any(pane => pane.View == DocumentView.Latex && pane.Visibility == Visibility.Visible))
        {
            if (ReferenceEquals(from, LeftPane))
            {
                SetViews(LeftPane.View, DocumentView.Latex);
            }
            else
            {
                SetViews(DocumentView.Latex, RightPane.View);
            }
            ApplyLayout(LayoutMode.Split);
        }
        LinkSourceSelection(start, end, asset);
    }

    private void LinkSourceSelection(uint start = 0, uint end = 0, uint asset = uint.MaxValue,
        uint row = uint.MaxValue, uint column = 0)
    {
        if (!settings.Editor.SyncTexEnabled || latexDraft is not null || !panes.Any(pane => pane.View == DocumentView.Latex && pane.Visibility == Visibility.Visible))
        {
            return;
        }
        try
        {
            if (document.LocateLatex(sourceRevision, start, end, asset, row, column) is { } location)
            {
                HighlightSource(location.Start, location.Length);
            }
        }
        catch (InvalidOperationException)
        {
            // The preview can briefly hold a layout from before the latest edit.
        }
    }

    private void HighlightSourceLine(string source, uint line)
    {
        if (settings.Editor.SyncTexEnabled && SourceLineRange(source, line) is { } range)
        {
            HighlightSource(range.Start, range.Length);
        }
    }

    private static (int Start, int Length)? SourceLineRange(string source, uint line)
    {
        var start = 0;
        for (var i = 1u; i < line; i++)
        {
            var newline = source.IndexOf('\n', start);
            if (newline < 0)
            {
                return null;
            }
            start = newline + 1;
        }
        var end = source.IndexOf('\n', start);
        return (start, (end < 0 ? source.Length : end) - start);
    }

    private void HighlightSource(int start, int length)
    {
        foreach (var pane in panes.Where(pane => pane.View == DocumentView.Latex && pane.Visibility == Visibility.Visible))
        {
            var size = CodeText(pane).Length;
            if (start < 0 || length <= 0 || start > size || length > size - start)
            {
                continue;
            }
            ClearSourceHighlight(pane);
            ClearCodeFold(pane);
            var range = pane.Code.Document.GetRange(start, start + length);
            var color = darkTheme ? Microsoft.UI.ColorHelper.FromArgb(255, 55, 81, 117) :
                Microsoft.UI.ColorHelper.FromArgb(255, 207, 226, 254);
            ChangeSourceBackground(pane, range, color);
            pane.SourceHighlight = (start, length);
            range.ScrollIntoView(PointOptions.None);
        }
    }

    private static void ClearSourceHighlight(DocumentPane pane)
    {
        if (pane.SourceHighlight is not { } previous)
        {
            return;
        }
        pane.SourceHighlight = null;
        if (previous.Start + previous.Length <= CodeText(pane).Length)
        {
            ChangeSourceBackground(pane, pane.Code.Document.GetRange(previous.Start, previous.Start + previous.Length),
                Microsoft.UI.Colors.Transparent);
        }
    }

    private static void ChangeSourceBackground(DocumentPane pane, ITextRange range, Windows.UI.Color color)
    {
        var readOnly = pane.Code.IsReadOnly;
        pane.Code.IsReadOnly = false;
        try
        {
            var style = range.CharacterFormat;
            style.BackgroundColor = color;
            range.CharacterFormat = style;
        }
        finally
        {
            pane.Code.IsReadOnly = readOnly;
        }
    }
}
