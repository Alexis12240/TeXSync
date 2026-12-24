using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace TeXSync.App;

/// <summary>«TeXSync» con la E bajada, como el logotipo de TeX.</summary>
internal sealed class Wordmark : StackPanel
{
    /// <summary>Lo que la E se mete bajo la T, lo que la X se mete sobre ella y lo que baja, como parte del tamaño de la letra.</summary>
    internal const float Before = 0.14f, After = 0.095f, Drop = 0.2f;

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
            _low.Margin = new Thickness(-Before * value, 0, -After * value, 0);
            _low.RenderTransform = new TranslateTransform(0, Drop * value);
        }
    }
}
