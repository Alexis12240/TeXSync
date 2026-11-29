using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TeXSync.Interop;
using Windows.Foundation;

namespace TeXSync.App;

public sealed partial class MainWindow : Window
{
    private readonly DocumentSession document = new();
    private readonly CanvasTextFormat textFormat = new()
    {
        FontFamily = "Georgia",
        FontSize = 18,
        WordWrapping = CanvasWordWrapping.Wrap,
    };

    public MainWindow()
    {
        InitializeComponent();
        Closed += OnClosed;
    }

    private void OnTextChanged(object sender, TextChangedEventArgs args)
    {
        document.SetText(((TextBox)sender).Text);
        Preview?.Invalidate();
    }

    private void OnDrawPreview(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (sender.ActualWidth <= 0 || sender.ActualHeight <= 0)
        {
            return;
        }

        var frame = document.Render((float)sender.ActualWidth);
        var bounds = new Rect(frame.X, frame.Y, frame.Width, Math.Max(0, sender.ActualHeight - frame.Y));
        args.DrawingSession.DrawText(frame.Text, bounds, Colors.Black, textFormat);
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        Preview.RemoveFromVisualTree();
        textFormat.Dispose();
        document.Dispose();
    }
}
