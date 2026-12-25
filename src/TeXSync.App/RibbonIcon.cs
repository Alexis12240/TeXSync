using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace TeXSync.App;

/// <summary>
/// Un icono grande de la cinta en dos tonos: el contorno de Material Symbols y, encima, el mismo icono relleno con el mismo color
/// muy claro. El relleno sube al pasar el puntero (<see cref="TintProperty"/>), que es como el botón dice que responde.
/// </summary>
internal sealed class RibbonIcon : TextBlock
{
    /// <summary>Cuánto se ve el relleno, de 0 a 1. Adjunta, porque para los estilos este icono es un texto más.</summary>
    public static readonly AttachedProperty<double> TintProperty = AvaloniaProperty.RegisterAttached<RibbonIcon, TextBlock, double>("Tint");

    private readonly TextBlock _fill = new() { FontVariations = FontVariationSettings.Parse("FILL=1"), IsHitTestVisible = false };

    public RibbonIcon()
    {
        foreach (var property in new AvaloniaProperty[] { TextProperty, FontFamilyProperty, FontSizeProperty, LineHeightProperty, ForegroundProperty })
        {
            _fill.Bind(property, this.GetObservable(property));
        }

        _fill.Bind(OpacityProperty, this.GetObservable(TintProperty));
        VisualChildren.Add(_fill);
    }

    public static double GetTint(TextBlock icon) => icon.GetValue(TintProperty);

    public static void SetTint(TextBlock icon, double tint) => icon.SetValue(TintProperty, tint);

    /// <summary>Los estilos de los iconos son los de cualquier texto.</summary>
    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override Size MeasureOverride(Size availableSize)
    {
        _fill.Measure(availableSize);
        return base.MeasureOverride(availableSize);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _fill.Arrange(new Rect(finalSize));
        return base.ArrangeOverride(finalSize);
    }
}
