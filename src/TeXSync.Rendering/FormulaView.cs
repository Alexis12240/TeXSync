using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace TeXSync.Rendering;

/// <summary>
/// Muestra una fórmula LaTeX igual que en la página, para la vista previa al escribir una ecuación. Si el LaTeX
/// no es válido muestra el código en rojo y <see cref="Error"/> dice por qué.
/// </summary>
public sealed class FormulaView : Control
{
    public static readonly StyledProperty<string> LatexProperty = AvaloniaProperty.Register<FormulaView, string>(nameof(Latex), string.Empty);

    public static readonly StyledProperty<bool> DisplayProperty = AvaloniaProperty.Register<FormulaView, bool>(nameof(Display), true);

    public static readonly StyledProperty<double> FontSizeProperty = AvaloniaProperty.Register<FormulaView, double>(nameof(FontSize), 24);

    static FormulaView()
    {
        AffectsMeasure<FormulaView>(LatexProperty, DisplayProperty, FontSizeProperty);
        AffectsRender<FormulaView>(LatexProperty, DisplayProperty, FontSizeProperty);
    }

    /// <summary>Fórmula en LaTeX, sin delimitadores.</summary>
    public string Latex
    {
        get => GetValue(LatexProperty);
        set => SetValue(LatexProperty, value);
    }

    /// <summary>Verdadero para el estilo de bloque (fracciones y límites a tamaño completo).</summary>
    public bool Display
    {
        get => GetValue(DisplayProperty);
        set => SetValue(DisplayProperty, value);
    }

    /// <summary>Tamaño de un em en DIP.</summary>
    public double FontSize
    {
        get => GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    /// <summary>Motivo por el que la fórmula no se puede dibujar, o <c>null</c> si es válida.</summary>
    public string? Error => string.IsNullOrWhiteSpace(Latex) ? null : Formula.For(Latex, Display).Error;

    /// <summary>Lo que mide de alto una fórmula de bloque, en veces su letra; <c>null</c> si no se puede componer. Vale desde cualquier hilo.</summary>
    public static double? HeightOf(string latex) => Formula.For(latex, display: true) is { Error: null } formula ? formula.Measure(1).Size.Height : null;

    protected override Size MeasureOverride(Size availableSize) =>
        string.IsNullOrWhiteSpace(Latex) ? default : Formula.For(Latex, Display).Measure(FontSize).Size;

    public override void Render(DrawingContext context)
    {
        if (string.IsNullOrWhiteSpace(Latex))
        {
            return;
        }

        var formula = Formula.For(Latex, Display);
        var size = formula.Measure(FontSize).Size;
        var origin = new Point(Math.Max((Bounds.Width - size.Width) / 2, 0), Math.Max((Bounds.Height - size.Height) / 2, 0));
        formula.Draw(context, origin, FontSize);
    }
}
