using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>La presentación a pantalla completa (F5), en la pantalla de la ventana que la abre.</summary>
internal sealed class SlideShowWindow : Window
{
    public SlideShowWindow(Document document, int start)
    {
        Slides = new SlideShow(document, start) { Cursor = new Cursor(StandardCursorType.None) };
        Title = "Presentación";
        Background = Brushes.Black;
        WindowDecorations = WindowDecorations.None;
        ShowInTaskbar = false;
        Content = Slides;
        Slides.Ended += (_, _) => Close();
        Opened += (_, _) =>
        {
            WindowState = WindowState.FullScreen;
            Slides.Focus();
        };
    }

    public SlideShow Slides { get; }
}
