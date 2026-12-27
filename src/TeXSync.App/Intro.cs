using Avalonia;
using Avalonia.Animation.Easings;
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
/// Lo que se ve al abrir la app, sobre la curva: la orden de LaTeX se escribe, se vuelve el nombre ya compuesto y
/// este va a su sitio en la barra. Un clic o una tecla la saltan.
/// </summary>
internal sealed class Intro : Panel
{
    /// <summary>Lo que tarda el nombre en llegar a su sitio de la barra, con la curva subiendo a la vez.</summary>
    internal const double Flight = 700;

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

    /// <summary>Prepara lo que viene. Se hace cuando el nombre ya está puesto y quieto, que no se nota, y el nombre no se va hasta que termina.</summary>
    public Func<Task>? Prepares { get; set; }

    private Task? _prepared;

    /// <summary>La curva puede empezar a subir: terminó o se saltó.</summary>
    public event Action? Finished;

    /// <summary>El nombre de la pantalla que hay debajo: el de la animación vuela hasta él. Sin uno, se deshace donde está.</summary>
    public Wordmark? Landing { get; set; }

    /// <summary>Si sigue delante de la pantalla de inicio.</summary>
    public bool Plays { get; private set; }

    /// <summary>Deja puesto el primer instante, para que la ventana salga ya con él.</summary>
    public void Prepare(bool brief)
    {
        _short = brief;
        IsVisible = Plays = true;
    }

    /// <param name="resumed">Sigue por donde iba la de otra pantalla, a la que esta releva.</param>
    public void Start(bool resumed = false)
    {
        if (!Plays)
        {
            return;
        }

        _letters.Play(_short, resumed, () => PrepareNext(), Finish);
        FrameLog.Watch("el nombre se escribe", _short ? 750 : 1150);
    }

    /// <summary>La empieza y, al terminar, se queda con el nombre puesto hasta que otra la releve.</summary>
    public void StartAndHold() => _letters.Play(_short, resumed: false, () => { }, () => { });

    private Task PrepareNext() => _prepared ??= Prepares?.Invoke() ?? Task.CompletedTask;

    public async void Finish()
    {
        if (!Plays)
        {
            return;
        }

        Plays = _hint.IsVisible = IsHitTestVisible = false;
        await PrepareNext();
        var landing = Landing is { } mark && mark.TranslatePoint(new Point(0, mark.Bounds.Height / 2), this) is { } place ? new Spot(place.X, place.Y, mark.Size) : null;
        if (landing is not null)
        {
            Landing!.Opacity = 0;
        }

        FrameLog.Watch("el nombre vuela", Flight);
        _letters.Leave(landing, () =>
        {
            Landing?.Opacity = 1;
            IsVisible = false;
        });
        Finished?.Invoke();
    }

    /// <summary>Dónde queda el nombre: su borde izquierdo, su centro y el tamaño de su letra.</summary>
    private sealed record Spot(double X, double Y, double Size);

    /// <summary>Lo dice quien dibuja, cuando el nombre ya se ve entero: con los cuadros lentos del arranque, un reloj aparte se adelantaría.</summary>
    private sealed record Begin(bool Short, bool Resumed, Action Still, Action Done);

    private sealed record Bye(Spot? To, Action Landed);

    /// <summary>Las letras, que se dibujan aparte para no perder cuadros mientras la app termina de cargar.</summary>
    private sealed class Letters : LiveVisual
    {
        internal void Play(bool brief, bool resumed, Action still, Action done) => Send(new Begin(brief, resumed, still, done));

        internal void Leave(Spot? to, Action landed) => Send(new Bye(to, landed));

        protected override LivePainter CreatePainter() => new Painter();

        protected override void Describe()
        {
        }
    }

    private sealed class Painter : LivePainter
    {
        private const string Command = @"\TeX Sync";

        private static readonly Lazy<(SKTypeface Code, SKTypeface Serif)> Faces = new(() => (Face("OpenMono-Regular.ttf"), Face("STIXTwoText-Medium.ttf")));

        private static readonly SplineEasing Settle = new(0.4, 0, 0.2, 1);

        private bool _runs;
        private bool _short;
        private double _time;

        /// <summary>Por dónde va: la que releva a otra sigue con su mismo cuadro. Solo se usa en el hilo de composición.</summary>
        private static double _shared;
        private double? _leaving;
        private Spot? _to;
        private Action? _still;
        private Action? _next;

        protected override double? Pace => _runs && _leaving is null or < Flight ? 0 : null;

        protected override void Take(object message)
        {
            if (message is Begin begin)
            {
                (_runs, _short, _time, _still, _next) = (true, begin.Short, begin.Resumed ? _shared : 0, begin.Still, begin.Done);
            }
            else if (message is Bye bye)
            {
                (_leaving, _to, _still, _next) = (0, bye.To, null, bye.Landed);
            }
        }

        protected override void Advance(double elapsed)
        {
            _time += elapsed;
            _shared = _time;
            _leaving += elapsed;
            if (_still is { } still && _time >= (_short ? 590 : 910))
            {
                _still = null;
                Dispatcher.UIThread.Post(still);
            }

            if (_next is { } next && (_leaving is { } gone ? gone >= Flight : _time >= (_short ? 750 : 1150)))
            {
                _next = null;
                Dispatcher.UIThread.Post(next);
            }
        }

        protected override void Draw(SKCanvas canvas, double width, double height)
        {
            if (!_runs)
            {
                return;
            }

            var bye = Step(_leaving ?? 0, 0, 220);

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
            if (comes > 0 || _to is not null)
            {
                // Con sitio adonde ir, el nombre viaja hasta él encogiéndose; saltada la animación, sale de donde iba.
                var flies = _to is null ? 0 : Settle.Ease(Math.Min((_leaving ?? 0) / Flight, 1));
                var large = Math.Clamp(width * 0.08, 44, 92);
                var size = (float)(large + (((_to?.Size ?? large) - large) * flies));
                using var font = new SKFont(Faces.Value.Serif, size) { Edging = SKFontEdging.Antialias, Subpixel = true };
                using var paint = Ink(SKColors.White, _to is null ? comes * (1 - bye) : Math.Max(comes, flies), 9 * (1 - comes) * (1 - flies));
                float t = font.MeasureText("T") - (Wordmark.Before * size), e = font.MeasureText("E") - (Wordmark.After * size);
                var (left, baseline) = (-(t + e + font.MeasureText("XSync")) / 2, size * 0.33f);
                Place(canvas, width, height, 1 - (0.22 * (1 - comes) * (1 - flies)), _to is null ? -34 * bye : 0);
                if (_to is { } to)
                {
                    canvas.Translate((float)((to.X - left - (width / 2)) * flies), (float)((to.Y - (height / 2)) * flies));
                }

                canvas.DrawText("T", left, baseline, font, paint);
                canvas.DrawText("E", left + t, baseline + (Wordmark.Drop * size), font, paint);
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
