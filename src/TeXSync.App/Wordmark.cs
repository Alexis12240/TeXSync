using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace TeXSync.App;

/// <summary>«TeXSync» con la E bajada, como el logotipo de TeX.</summary>
internal sealed class Wordmark : StackPanel
{
    private readonly TextBlock _low = new() { Text = "E" };

    public Wordmark()
    {
        Orientation = Orientation.Horizontal;
        Children.AddRange([new TextBlock { Text = "T" }, _low, new TextBlock { Text = "XSync" }]);
        Size = 21;
    }

    public double Size
    {
        get;
        set
        {
            field = value;
            SetValue(TextBlock.FontSizeProperty, value);
            _low.Margin = new Thickness(-0.14 * value, 0, -0.095 * value, 0);
            _low.RenderTransform = new TranslateTransform(0, 0.2 * value);
        }
    }
}
