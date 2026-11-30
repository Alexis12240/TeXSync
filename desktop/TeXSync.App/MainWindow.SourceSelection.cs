using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using TeXSync.Core.Services;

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
        var source = latexDraft ?? codeBase;
        var highlight = new CrossPaneHighlightEvent(source, new SourceTextRange(start, length));
        foreach (var pane in panes.Where(pane => pane.View == DocumentView.Latex && pane.Visibility == Visibility.Visible))
        {
            ReceiveCrossPaneHighlight(pane, highlight);
        }
    }

    private void ReceiveCrossPaneHighlight(DocumentPane pane, CrossPaneHighlightEvent highlight)
    {
        if (!highlight.Matches(CodeText(pane)) || highlight.Change is { } change &&
            !syncCoordinator.ShouldApply(change, pane.PaneId, pane.HighlightRevision))
        {
            return;
        }
        if (highlight.Change is { } applied) pane.HighlightRevision = applied.Revision;
        latexEditor.ApplyPatch(() => ClearCodeFold(pane));
        pane.SourceHighlight = highlight;
        var at = highlight.Range.Start;
        var target = pane.Code.Document.GetRange(at, at + highlight.Range.Length);
        target.GetRect(PointOptions.ClientCoordinates | PointOptions.AllowOffClient, out var box, out _);
        if (pane.CodeScroll is { } scroll && box.Height > 0)
        {
            var top = box.Top + pane.Code.Padding.Top;
            if (top < scroll.VerticalOffset || top + box.Height > scroll.VerticalOffset + scroll.ViewportHeight)
            {
                scroll.ChangeView(null, Math.Max(0, top - scroll.ViewportHeight * .35),
                    null, disableAnimation: false);
            }
        }
        else
        {
            target.ScrollIntoView(PointOptions.None);
        }
        pane.CodeView.Overlay.Invalidate();
    }

    private static void ClearSourceHighlight(DocumentPane pane)
    {
        if (pane.SourceHighlight is null)
        {
            return;
        }
        pane.SourceHighlight = null;
        pane.CodeView.Overlay.Invalidate();
    }
}
