using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace TeXSync.App;

/// <summary>Cuánto dura la animación al abrir la app.</summary>
internal enum IntroLength
{
    Full,
    Short,
    None,
}

/// <summary>
/// Lo que se ve al abrir la app, sobre la curva: la orden de LaTeX se escribe y se vuelve el nombre ya compuesto. Un clic o
/// una tecla la saltan.
/// </summary>
internal sealed class Intro : Panel
{
    private const string Command = @"\TeX Sync";

    private readonly StackPanel _command = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Wordmark _name = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private bool _short;
    private double _time;
    private bool _runs;

    public Intro()
    {
        Background = Brushes.Transparent; // Para que el clic valga en toda la pantalla.
        IsVisible = false;
        AutomationProperties.SetName(this, "TeXSync se está abriendo. Haz clic o pulsa una tecla para saltar la animación.");
        foreach (var letter in Command)
        {
            _command.Children.Add(new TextBlock { Text = letter == ' ' ? "\u00a0" : letter.ToString(), Foreground = new SolidColorBrush(Color.FromRgb(0xB9, 0xCE, 0xFF)) });
        }

        Children.AddRange([_command, _name, new TextBlock { Text = "Clic para saltar", FontSize = 14, Foreground = new SolidColorBrush(Color.FromRgb(0xDB, 0xE6, 0xFF)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 26) }]);
        _command[!TextBlock.FontFamilyProperty] = Resources("Code");
        _name[!TextBlock.FontFamilyProperty] = Resources("Serif");
        _name.SetValue(TextBlock.FontWeightProperty, FontWeight.Medium);
        _name.SetValue(TextBlock.ForegroundProperty, Brushes.White);
        SizeChanged += (_, e) =>
        {
            _command.SetValue(TextBlock.FontSizeProperty, Math.Clamp(e.NewSize.Width * 0.034, 20, 38));
            _name.Size = Math.Clamp(e.NewSize.Width * 0.08, 44, 92);
        };
        PointerPressed += (_, e) =>
        {
            e.Handled = true;
            Finish();
        };

        static Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension Resources(string key) => new(key);
    }

    /// <summary>La curva puede empezar a subir: terminó o se saltó.</summary>
    public event Action? Finished;

    /// <summary>Deja puesto el primer instante, para que la ventana salga ya con él.</summary>
    public void Prepare(bool brief)
    {
        _short = brief;
        IsVisible = true;
        Show(0);
    }

    public void Start()
    {
        _runs = IsVisible;
        Motion.Frames(this, elapsed =>
        {
            if (!_runs)
            {
                return false;
            }

            Show(_time + elapsed);
            if (_time >= (_short ? 700 : 1150))
            {
                Finish();
            }

            return _runs;
        });
    }

    public void Finish()
    {
        if (IsVisible)
        {
            _runs = IsVisible = false;
            Finished?.Invoke();
        }
    }

    /// <summary>Pone cada cosa como va a los <paramref name="time"/> milisegundos.</summary>
    private void Show(double time)
    {
        _time = time;
        for (var i = 0; i < _command.Children.Count; i++)
        {
            _command.Children[i].Opacity = time >= (i * 35) + 30 ? 1 : 0;
        }

        // La orden se va hacia quien mira mientras el nombre llega desde el fondo.
        var leaves = _short ? 1 : Step(time, 612, 850);
        Place(_command, 1 - leaves, 1 + (0.35 * leaves), 7 * leaves);
        var full = _short ? 800 : 1250d;
        var comes = Step(time, 0.48 * full, 0.72 * full);
        Place(_name, comes * (1 - Step(time, 0.86 * full, full)), 0.78 + (0.22 * comes), 9 * (1 - comes));
    }

    private static void Place(Control control, double opacity, double scale, double blur)
    {
        control.Opacity = opacity;
        control.RenderTransform = new ScaleTransform(scale, scale);
        control.Effect = blur > 0.1 && opacity > 0 ? new ImmutableBlurEffect(blur) : null;
    }

    private static double Step(double time, double from, double to)
    {
        var t = Math.Clamp((time - from) / (to - from), 0, 1);
        return t * t * (3 - (2 * t));
    }
}
