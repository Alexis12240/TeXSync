using Avalonia.Controls;
using Avalonia.Input;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>
/// Cuadro Ecuación: el LaTeX de la ecuación con su vista previa en vivo y las estructuras de la pestaña
/// Ecuación de Word (fracción, índice, radical...), que insertan su plantilla en el cursor. Devuelve el LaTeX
/// nuevo, o <c>null</c> si se cancela.
/// </summary>
public sealed partial class EquationDialog : Window
{
    /// <summary>Nombre, plantilla y posición del cursor dentro de ella (donde se escribe primero).</summary>
    private static readonly (string Name, string Template, int Caret)[] Templates =
    [
        ("Fracción", "\\frac{}{}", 6),
        ("Índice", "^{}", 2),
        ("Subíndice", "_{}", 2),
        ("Radical", "\\sqrt{}", 6),
        ("Raíz n-ésima", "\\sqrt[n]{}", 9),
        ("Integral", "\\int_{a}^{b} \\, dx", 6),
        ("Sumatoria", "\\sum_{i=1}^{n} ", 6),
        ("Producto", "\\prod_{i=1}^{n} ", 7),
        ("Corchetes", "\\left( \\right)", 7),
        ("Función", "\\sin{}", 5),
        ("Límite", "\\lim_{x \\to 0} ", 6),
        ("Acento", "\\hat{}", 5),
        ("Vector", "\\vec{}", 5),
        ("Barra", "\\overline{}", 10),
        ("Matriz 2×2", "\\begin{pmatrix} a & b \\\\ c & d \\end{pmatrix}", 16),
        ("Casos", "\\begin{cases}  & \\text{si }  \\\\  & \\text{si }  \\end{cases}", 14),
        ("Texto", "\\text{}", 6),
    ];

    public EquationDialog()
        : this(string.Empty)
    {
    }

    public EquationDialog(string latex)
    {
        InitializeComponent();
        foreach (var (name, template, caret) in Templates)
        {
            var button = new Button { Content = Sketches.Formula(template.Contains("{}", StringComparison.Ordinal) || caret == template.Length ? FormulaSample.Sample(template) : template, 54, 40, 15), Classes = { "pick", "structure" } };
            Avalonia.Automation.AutomationProperties.SetName(button, name);
            ToolTip.SetTip(button, name);
            button.Click += (_, _) => Insert(template, caret);
            Structures.Children.Add(button);
        }

        Source.Text = latex;
        Source.TextChanged += (_, _) => Refresh();
        OkButton.Click += (_, _) => Close(LatexText.TrimFormula(Source.Text ?? string.Empty));
        CancelButton.Click += (_, _) => Close(null);

        // Intro escribe una línea; Ctrl+Intro acepta, como en otros editores de fórmulas.
        Source.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                e.Handled = true;
                Close(LatexText.TrimFormula(Source.Text ?? string.Empty));
            }
        };

        Opened += (_, _) =>
        {
            Source.Focus();
            Source.CaretIndex = Source.Text?.Length ?? 0;
        };
        Refresh();
    }

    private void Insert(string template, int caret)
    {
        var text = Source.Text ?? string.Empty;
        var start = Math.Min(Source.SelectionStart, Source.SelectionEnd);
        var end = Math.Max(Source.SelectionStart, Source.SelectionEnd);
        Source.Text = text[..start] + template + text[end..];
        Source.CaretIndex = start + caret;
        Source.Focus();
    }

    private void Refresh()
    {
        var latex = Source.Text ?? string.Empty;
        Preview.Latex = latex.Replace('\n', ' ');
        Problem.Text = Preview.Error is { } error ? $"No se puede dibujar: {error}" : string.Empty;
    }
}
