using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace TeXSync.App;

/// <summary>Sobre la curva, mientras se abre algo que tarda: su nombre y que se está abriendo.</summary>
internal sealed class OpeningSign : StackPanel
{
    private readonly TextBlock _name = new() { FontWeight = FontWeight.Medium, FontSize = 34, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

    public OpeningSign()
    {
        (VerticalAlignment, HorizontalAlignment, Spacing, Margin) = (VerticalAlignment.Center, HorizontalAlignment.Center, 6, new Avalonia.Thickness(32, 0));
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
        _name[!TextBlock.FontFamilyProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Serif");
        Children.AddRange([_name, new TextBlock { Text = "Abriendo", FontSize = 15, Foreground = new SolidColorBrush(Color.FromRgb(0xDB, 0xE6, 0xFF)), HorizontalAlignment = HorizontalAlignment.Center }]);
    }

    /// <summary>Lo que se abre.</summary>
    public string? Text
    {
        get => _name.Text;
        set => _name.Text = value;
    }
}
