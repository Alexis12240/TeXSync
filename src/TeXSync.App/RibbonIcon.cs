using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>
/// Un icono grande de la cinta: el dibujo con color de su símbolo (<see cref="IconDrawings"/>) o, si no tiene, el símbolo en dos
/// tonos. El trazo lleva el color del formato, y el fondo sube al pasar el puntero (<see cref="TintProperty"/>), que es como el
/// botón dice que responde.
/// </summary>
internal sealed class RibbonIcon : TextBlock
{
    /// <summary>Cuánto se ve el fondo, de 0 a 1. Adjunta, porque para los estilos este icono es un texto más.</summary>
    public static readonly AttachedProperty<double> TintProperty = AvaloniaProperty.RegisterAttached<RibbonIcon, TextBlock, double>("Tint");

    private readonly TextBlock _fill = new() { FontVariations = FontVariationSettings.Parse("FILL=1"), IsHitTestVisible = false };

    static RibbonIcon() => AffectsRender<RibbonIcon>(TintProperty);

    public RibbonIcon()
    {
        foreach (var property in new AvaloniaProperty[] { TextProperty, FontFamilyProperty, FontSizeProperty, LineHeightProperty, ForegroundProperty })
        {
            _fill.Bind(property, this.GetObservable(property));
        }

        _fill.Bind(OpacityProperty, this.GetObservable(TintProperty));
        VisualChildren.Add(_fill);
        AppTheme.Follow(this, InvalidateVisual);
    }

    public static double GetTint(TextBlock icon) => icon.GetValue(TintProperty);

    public static void SetTint(TextBlock icon, double tint) => icon.SetValue(TintProperty, tint);

    /// <summary>Los estilos de los iconos son los de cualquier texto.</summary>
    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty)
        {
            _fill.IsVisible = IconDrawings.Of(Text) is null;
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (IconDrawings.Of(Text) is not null)
        {
            return new Size(FontSize, FontSize + 1);
        }

        _fill.Measure(availableSize);
        return base.MeasureOverride(availableSize);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (IconDrawings.Of(Text) is not null)
        {
            return finalSize;
        }

        _fill.Arrange(new Rect(finalSize));
        return base.ArrangeOverride(finalSize);
    }

    protected override void RenderTextLayout(DrawingContext context, Point origin)
    {
        if (IconDrawings.Of(Text) is not { } drawing)
        {
            base.RenderTextLayout(context, origin);
            return;
        }

        var line = Foreground is ISolidColorBrush { Color: var own } ? own : AppTheme.Current.Ink;
        var scale = FontSize / IconDrawings.Side;
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation((Bounds.Width - FontSize) / 2, (Bounds.Height - FontSize) / 2)))
        {
            foreach (var (shape, fill, stroke) in drawing)
            {
                context.DrawGeometry(Brush(fill, line), Brush(stroke, line) is { } ink ? new ImmutablePen(ink, stroke == IconDrawings.Tone.White ? 1.5 : 1.7, null, PenLineCap.Round, PenLineJoin.Round) : null, shape);
            }
        }
    }

    /// <summary>En los temas oscuros los colores son más claros: ahí tienen que destacar sobre un fondo oscuro.</summary>
    private ImmutableSolidColorBrush? Brush(IconDrawings.Tone tone, Color line)
    {
        var dark = AppTheme.Current.IsDark;
        return tone switch
        {
            IconDrawings.Tone.None => null,
            IconDrawings.Tone.Line => new(line),
            IconDrawings.Tone.Tint => new(line, GetTint(this)),
            IconDrawings.Tone.Card => new(AppTheme.Current.Card),
            IconDrawings.Tone.Blue => new(Color.Parse(dark ? "#6E9BFF" : "#4C7DF0")),
            IconDrawings.Tone.Sun => new(Color.Parse(dark ? "#F7BC57" : "#F5A524")),
            IconDrawings.Tone.Green => new(Color.Parse(dark ? "#4CC38A" : "#22A06B")),
            IconDrawings.Tone.Red => new(Color.Parse(dark ? "#FF7F66" : "#E4572E")),
            IconDrawings.Tone.Violet => new(Color.Parse(dark ? "#A78BFA" : "#7C5CE0")),
            _ => new(Colors.White),
        };
    }
}
