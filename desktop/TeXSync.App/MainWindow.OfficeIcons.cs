using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private async void LoadOfficeIcons()
    {
        try
        {
            var word = await OfficeShellIcon.Load("WINWORD.EXE");
            var powerpoint = await OfficeShellIcon.Load("POWERPNT.EXE");
            if (closed)
            {
                return;
            }
            foreach (var pane in panes)
            {
                ApplyIcon(pane.WordViewIcon, word);
                ApplyIcon(pane.PowerPointViewIcon, powerpoint);
            }
            ApplyIcon(ImportWordIcon, word);
            ApplyIcon(ExportWordIcon, word);
            ApplyIcon(ImportPresentationIcon, powerpoint);
            ApplyIcon(ExportPresentationIcon, powerpoint);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or ArgumentException or InvalidOperationException
            or System.Runtime.InteropServices.COMException or System.Security.SecurityException)
        {
            // Office is optional. The built-in format icons already identify both document types.
        }
    }

    private static void ApplyIcon(ImageIcon? target, ImageSource? source)
    {
        if (target is not null && source is not null)
        {
            target.Source = source;
        }
    }
}
