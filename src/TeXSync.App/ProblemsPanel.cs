using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using TeXSync.Formats.Latex;

namespace TeXSync.App;

/// <summary>Lo que el revisor encontró en el código: qué pasa, en qué línea y el botón que lo arregla. Va debajo del código.</summary>
internal sealed class ProblemsPanel : UserControl
{
    private readonly TextBlock _title = new() { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _all;
    private readonly Button _enable;
    private readonly StackPanel _rows = new();

    public ProblemsPanel()
    {
        _all = SidePieces.Button("\uea0b", "Arreglar todo", "Hacer todos los arreglos, menos las sugerencias (se deshace con Ctrl+Z)", () => FixedAll?.Invoke());
        _enable = SidePieces.Button("\ue8ac", "Encender", "Revisar el código mientras escribes", () => Settings.Check = true);
        var close = SidePieces.Button("\ue5cd", null, "Cerrar los problemas", () => Closed?.Invoke());
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _all, _enable, close } };
        DockPanel.SetDock(right, Dock.Right);
        var head = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(14, 4, 6, 4), Child = new DockPanel { Children = { right, _title } } };
        head[!Border.BorderBrushProperty] = new DynamicResourceExtension("LineBrush");
        DockPanel.SetDock(head, Dock.Top);
        var sheet = new Border
        {
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(8, 0, 8, 8),
            ClipToBounds = true,
            Child = new DockPanel { Children = { head, new ScrollViewer { Content = _rows } } },
        };
        sheet[!Border.BackgroundProperty] = new DynamicResourceExtension("CardBrush");
        sheet[!Avalonia.Controls.Documents.TextElement.ForegroundProperty] = new DynamicResourceExtension("InkBrush");
        Content = sheet;
        AutomationProperties.SetName(this, "Problemas del código");
    }

    /// <summary>Se eligió un problema: hay que ir a él.</summary>
    public event Action<LatexProblem>? Chosen;

    public event Action<LatexProblem>? Fixed;

    public event Action? FixedAll;

    public event Action? Closed;

    /// <summary>Cuántos hay de cada clase, dicho en palabras.</summary>
    public static string Count(IReadOnlyList<LatexProblem> problems) => string.Join(", ", problems.CountBy(p => p.Severity).OrderBy(c => c.Key).Select(c => $"{c.Value} {Word(c.Key, c.Value)}"));

    public static string Glyph(LatexSeverity severity) => severity switch { LatexSeverity.Error => "\ue000", LatexSeverity.Warning => "\ue002", _ => "\ue0f0" };

    /// <summary>El nombre de su color en el tema.</summary>
    public static string Brush(LatexSeverity severity) => severity switch { LatexSeverity.Error => "ErrorBrush", LatexSeverity.Warning => "WarningBrush", _ => "BlueBrush" };

    public void Show(IReadOnlyList<LatexProblem> problems)
    {
        _title.Text = problems.Count > 0 ? Count(problems) : Settings.Check ? "Sin problemas" : "La revisión está apagada";
        _all.IsVisible = problems.Count(p => p.Fix is not null && p.Severity != LatexSeverity.Suggestion) > 1;
        _enable.IsVisible = !Settings.Check;
        _rows.Children.Clear();
        if (problems.Count == 0)
        {
            _rows.Children.Add(new TextBlock
            {
                Classes = { "detail" },
                Margin = new Thickness(14, 12),
                TextWrapping = TextWrapping.Wrap,
                Text = Settings.Check ? "No se ve nada que arreglar. Si algo falla, aparece aquí con su línea y cómo arreglarlo." : "Enciéndela para ver los errores mientras escribes.",
            });
        }

        // Un código roto puede dar cientos, y casi siempre vienen de los primeros.
        foreach (var problem in problems.Take(100))
        {
            _rows.Children.Add(Row(problem));
        }
    }

    private static string Word(LatexSeverity severity, int count) => (severity, count) switch
    {
        (LatexSeverity.Error, 1) => "error",
        (LatexSeverity.Error, _) => "errores",
        (LatexSeverity.Warning, 1) => "aviso",
        (LatexSeverity.Warning, _) => "avisos",
        (_, 1) => "sugerencia",
        _ => "sugerencias",
    };

    private Grid Row(LatexProblem problem)
    {
        var icon = SidePieces.Icon(Glyph(problem.Severity), 19);
        icon[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(Brush(problem.Severity));
        var text = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = problem.Title, FontWeight = FontWeight.SemiBold, FontSize = 13.5, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Classes = { "detail" }, Text = $"Línea {problem.Line}. {problem.Reason}", FontSize = 12.5, TextWrapping = TextWrapping.Wrap },
            },
        };
        Grid.SetColumn(text, 1);
        var go = new Button
        {
            Classes = { "problem" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 10, Children = { icon, text } },
        };
        AutomationProperties.SetName(go, $"Línea {problem.Line}: {problem.Title}");
        go.Click += (_, _) => Chosen?.Invoke(problem);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(4, 1, 6, 1), Children = { go } };
        if (problem.Fix is { } fix)
        {
            var button = new Button { Classes = { "side" }, Content = fix.Name, VerticalAlignment = VerticalAlignment.Center, Cursor = new Cursor(StandardCursorType.Hand) };
            button.Click += (_, _) => Fixed?.Invoke(problem);
            Grid.SetColumn(button, 1);
            row.Children.Add(button);
        }

        return row;
    }
}
