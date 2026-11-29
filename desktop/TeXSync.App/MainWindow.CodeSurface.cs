using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace TeXSync.App;

public sealed partial class MainWindow
{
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
                if (line > 1)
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
