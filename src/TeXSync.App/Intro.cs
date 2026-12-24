using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using SkiaSharp;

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
    /// <summary>Lo que tarda el nombre en irse, ya con la curva subiendo.</summary>
    private const double Farewell = 220;

    private readonly Letters _letters = new();
    private readonly TextBlock _hint = new() { Text = "Clic para saltar", FontSize = 14, Foreground = new SolidColorBrush(Color.FromRgb(0xDB, 0xE6, 0xFF)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 26) };
    private bool _short;

    public Intro()
    {
        Background = Brushes.Transparent; // Para que el clic valga en toda la pantalla.
        IsVisible = false;
        AutomationProperties.SetName(this, "TeXSync se está abriendo. Haz clic o pulsa una tecla para saltar la animación.");
        Children.AddRange([_letters, _hint]);
        PointerPressed += (_, e) =>
        {
            e.Handled = true;
            Finish();
        };
    }

    /// <summary>La curva puede empezar a subir: terminó o se saltó.</summary>
    public event Action? Finished;

    /// <summary>Si sigue delante de la pantalla de inicio.</summary>
    public bool Plays { get; private set; }

    /// <summary>Deja puesto el primer instante, para que la ventana salga ya con él.</summary>
    public void Prepare(bool brief)
    {
        _short = brief;
        IsVisible = Plays = true;
    }

    public void Start()
    {
        if (!Plays)
        {
            return;
        }

        _letters.Play(_short);
        var time = 0d;
        Motion.Frames(this, elapsed =>
        {
            time += elapsed;
            if (time >= (_short ? 750 : 1150))
            {
                Finish();
            }

            return Plays;
        });
    }

    public void Finish()
    {
        if (!Plays)
        {
            return;
        }

        Plays = _hint.IsVisible = IsHitTestVisible = false;
        _letters.Leave();
        DispatcherTimer.RunOnce(() => IsVisible = false, TimeSpan.FromMilliseconds(Farewell + 60));
        Finished?.Invoke();
    }

    /// <summary>Las letras, que se dibujan aparte para no perder cuadros mientras la app termina de cargar.</summary>
    private sealed class Letters : LiveVisual
    {
        internal void Play(bool brief) => Send(brief);

        internal void Leave() => Send(Painter.Bye);

        protected override LivePainter CreatePainter() => new Painter();

        protected override void Describe()
        {
        }
    }

    private sealed class Painter : LivePainter
    {
        internal static readonly object Bye = new();

        private const string Command = @"\TeX Sync";

        private static readonly Lazy<(SKTypeface Code, SKTypeface Serif)> Faces = new(() => (Face("OpenMono-Regular.ttf"), Face("STIXTwoText-Medium.ttf")));

        private bool _runs;
        private bool _short;
        private double _time;
        private double? _leaving;

        protected override double? Pace => _runs && _leaving is null or < Farewell ? 0 : null;

        protected override void Take(object message)
        {
            if (message is bool brief)
            {
                (_runs, _short, _time) = (true, brief, 0);
            }
            else if (message == Bye)
            {
                _leaving = 0;
            }
        }

        protected override void Advance(double elapsed)
        {
            _time += elapsed;
            _leaving += elapsed;
        }

        protected override void Draw(SKCanvas canvas, double width, double height)
        {
            if (!_runs)
            {
                return;
            }

            var bye = Step(_leaving ?? 0, 0, Farewell);

            // La orden se va hacia quien mira mientras el nombre llega desde el fondo.
            var leaves = _short ? 1 : Step(_time, 612, 850);
            if (leaves < 1)
            {
                using var font = new SKFont(Faces.Value.Code, (float)Math.Clamp(width * 0.034, 20, 38)) { Edging = SKFontEdging.Antialias, Subpixel = true };
                using var paint = Ink(new SKColor(0xB9, 0xCE, 0xFF), (1 - leaves) * (1 - bye), 7 * leaves);
                var written = Command[..Math.Clamp((int)((_time - 30) / 35) + 1, 0, Command.Length)];
                Place(canvas, width, height, 1 + (0.35 * leaves), 0);
                canvas.DrawText(written, -font.MeasureText(Command) / 2, font.Size * 0.35f, font, paint);
                canvas.Restore();
            }

            var full = _short ? 800 : 1250d;
            var comes = Step(_time, 0.48 * full, 0.72 * full);
            if (comes > 0)
            {
                using var font = new SKFont(Faces.Value.Serif, (float)Math.Clamp(width * 0.08, 44, 92)) { Edging = SKFontEdging.Antialias, Subpixel = true };
                using var paint = Ink(SKColors.White, comes * (1 - bye), 9 * (1 - comes));
                float t = font.MeasureText("T") - (Wordmark.Before * font.Size), e = font.MeasureText("E") - (Wordmark.After * font.Size);
                var (left, baseline) = (-(t + e + font.MeasureText("XSync")) / 2, font.Size * 0.33f);
                Place(canvas, width, height, 0.78 + (0.22 * comes), -34 * bye);
                canvas.DrawText("T", left, baseline, font, paint);
                canvas.DrawText("E", left + t, baseline + (Wordmark.Drop * font.Size), font, paint);
                canvas.DrawText("XSync", left + t + e, baseline, font, paint);
                canvas.Restore();
            }
        }

        private static void Place(SKCanvas canvas, double width, double height, double scale, double rise)
        {
            canvas.Save();
            canvas.Translate((float)(width / 2), (float)((height / 2) + rise));
            canvas.Scale((float)scale);
        }

        private static SKPaint Ink(SKColor color, double opacity, double blur) => new()
        {
            IsAntialias = true,
            Color = color.WithAlpha((byte)(255 * opacity)),
            MaskFilter = blur > 0.1 ? SKMaskFilter.CreateBlur(SKBlurStyle.Normal, (float)blur) : null,
        };

        private static SKTypeface Face(string file)
        {
            using var stream = AssetLoader.Open(new Uri($"avares://{typeof(Intro).Assembly.GetName().Name}/Assets/Fonts/{file}"));
            using var data = SKData.Create(stream);
            return SKTypeface.FromData(data);
        }

        private static double Step(double time, double from, double to)
        {
            var t = Math.Clamp((time - from) / (to - from), 0, 1);
            return t * t * (3 - (2 * t));
        }
    }
}
