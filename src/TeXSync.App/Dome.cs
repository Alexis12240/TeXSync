using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using SkiaSharp;

namespace TeXSync.App;

/// <summary>
/// La curva azul de la pantalla de inicio: la parte de abajo de una elipse enorme, algo ondulada, con el degradado del icono
/// y dos luces dentro, que se deshace en el fondo. Se mece si así se configura, y sube al abrir la app y al entrar a un
/// documento.
/// </summary>
internal sealed class Dome : LiveVisual
{
    /// <summary>Dónde está la elipse: su centro, su alto, y su ancho como parte de la ventana.</summary>
    internal readonly record struct Pose(double CenterY, double Radius, double Spread)
    {
        /// <summary>Al abrir la app: llena la ventana.</summary>
        public static Pose Opening { get; } = new(1080, 1480, 1.95);

        /// <summary>Mientras se abre un documento: llena una ventana de este alto, con el borde azul abajo, listo para subir.</summary>
        public static Pose Covering(double height) => new(height - 1110, 1480, 1.95);

        /// <summary>En el inicio: el fondo de arriba.</summary>
        public static Pose Home { get; } = new(-228, 562, 0.8);

        /// <summary>Con un documento: recién salida por arriba. Más lejos, media animación pasaría sin verse y la otra media, a saltos.</summary>
        public static Pose Away { get; } = new(-640, 562, 0.8);

        public static Pose Between(Pose from, Pose to, double t) =>
            new(from.CenterY + ((to.CenterY - from.CenterY) * t), from.Radius + ((to.Radius - from.Radius) * t), from.Spread + ((to.Spread - from.Spread) * t));
    }

    private Pose _pose = Pose.Home;
    private int _move;

    public Dome()
    {
        ClipToBounds = true;
        AppTheme.Follow(this, Recolor);
    }

    /// <summary>La curva se mece. Si Windows tiene las animaciones apagadas se queda quieta.</summary>
    public bool Moves
    {
        get;
        set
        {
            field = value;
            SendMoves();
        }
    }

    /// <summary>Toma los colores de la app, que cambiaron.</summary>
    private void Recolor() => Send(Colors(ActualThemeVariant == ThemeVariant.Dark));

    /// <summary>Dónde está, o adónde va.</summary>
    internal Pose Now => _pose;

    /// <summary>Se pone ahí, sin moverse.</summary>
    internal void Place(Pose pose)
    {
        _move++;
        _pose = pose;
        Send(new Go(pose, 0));
    }

    /// <summary>Va hasta ahí, ondulándose más por el camino.</summary>
    /// <param name="cues">Lo que se hace por el camino: en qué parte de él, de 0 a 1, y qué.</param>
    internal void MoveTo(Pose to, double milliseconds, params (double At, Action Action)[] cues)
    {
        if (!Motion.Enabled || TopLevel.GetTopLevel(this) is not { IsVisible: true })
        {
            Place(to);
            foreach (var (_, action) in cues)
            {
                action();
            }

            return;
        }

        _pose = to;
        var move = ++_move;
        FrameLog.Watch(to == Pose.Away ? "la curva sube" : "la curva se mueve", milliseconds);

        // Lo dice quien dibuja: con un reloj aparte, los cuadros lentos descolocarían lo que va con la curva.
        Send(new Go(to, milliseconds, new(cues.Select(c => (c.At, (Action)(() =>
        {
            if (move == _move)
            {
                c.Action();
            }
        }))))));
    }

    protected override LivePainter CreatePainter() => new Painter();

    protected override void Describe()
    {
        Recolor();
        SendMoves();
        Send(new Go(_pose, 0));
    }

    private void SendMoves() => Send(new Sway(Moves && Motion.Enabled));

    /// <summary>El color según lo lejos que se está del centro, de 0 a 1 en el borde, y el de las luces.</summary>
    private static Look Colors(bool dark)
    {
        var night = AppTheme.Accent.Stops[0];
        var navy = AppTheme.Accent.Stops[1];
        var blue = AppTheme.Accent.Stops[2];
        var sky = AppTheme.Accent.Stops[3];
        var rim = dark ? Mix(blue, sky, 0.22) : sky;
        var stops = new (double At, Color Color, double Alpha)[] { (0, night, 1), (0.5, night, 1), (0.69, navy, 1), (0.83, blue, 1), (0.905, rim, 1), (0.95, sky, 0.36), (1, sky, 0) };
        var colors = new SKColor[Look.Length];
        for (var i = 0; i < colors.Length; i++)
        {
            var r = i / (colors.Length - 1d);
            var next = Math.Max(1, Array.FindIndex(stops, s => s.At >= r));
            var (from, to) = (stops[next - 1], stops[next]);
            var t = (r - from.At) / (to.At - from.At);
            t = (t * t * (3 - (2 * t)) * 0.5) + (t * 0.5);
            var color = Mix(from.Color, to.Color, t);
            colors[i] = new SKColor(color.R, color.G, color.B, (byte)(255 * (from.Alpha + ((to.Alpha - from.Alpha) * t))));
        }

        var glow = dark ? Mix(blue, sky, 0.6) : sky;
        return new Look(colors, new SKColor(glow.R, glow.G, glow.B));

        static Color Mix(Color from, Color to, double t) => Color.FromRgb(Between(from.R, to.R, t), Between(from.G, to.G, t), Between(from.B, to.B, t));
        static byte Between(double from, double to, double t) => (byte)Math.Round(from + ((to - from) * t));
    }

    private sealed record Look(SKColor[] Colors, SKColor Glow)
    {
        public const int Length = 512;
    }

    private sealed record Sway(bool Moves);

    private sealed record Go(Pose To, double Milliseconds, Queue<(double At, Action Action)>? Cues = null);

    private sealed class Painter : LivePainter
    {
        private static readonly SplineEasing Rise = new(0.4, 0, 0.2, 1);

        private static readonly Lazy<SKRuntimeEffect> Effect = new(() => Compile("""
            uniform float width, center, radius, spread, swell, time;
            uniform float3 glow;
            uniform shader ramp;

            float light(float2 p, float2 at, float reach) {
                float2 d = (p - at) / float2(reach, reach * 0.62);
                float near = max(1 - dot(d, d), 0);
                return near * near;
            }

            half4 main(float2 p) {
                float u = (p.x - width * 0.5) / (spread * width);
                float v = (p.y - center) / radius;
                // Tres ondas que no van a la par: así no se nota que se repiten.
                float bend = 0.062 * swell * (0.55 * sin(5.2 * u + 0.52 * time) + 0.38 * sin(9.1 * u - 0.43 * time + 1.7) + 0.34 * sin(2.4 * u - 0.31 * time + 0.6) - 0.24);
                float r = length(float2(u, v)) / (1 + bend);
                // El borde no se deshace igual de rápido en todas partes.
                float edge = smoothstep(0.5, 0.85, r);
                r = 1 - (1 - r) * (1 + 0.088 * swell * sin(6.6 * u - 0.6 * time + 0.9) * edge);
                if (r >= 1) {
                    return half4(0);
                }

                half4 color = ramp.eval(float2(r * 511 + 0.5, 0.5));
                float inside = clamp((0.93 - r) / 0.13, 0, 1);
                float first = light(p, float2(width * (0.62 + 0.26 * sin(0.27 * time)), center + radius * (0.66 + 0.08 * sin(0.33 * time + 1))), width * 0.3);
                float second = light(p, float2(width * (0.3 + 0.24 * sin(0.23 * time + 2.2)), center + radius * (0.7 + 0.07 * cos(0.29 * time))), width * 0.26);
                color.rgb = half3(mix(float3(color.rgb), glow * color.a, 0.62 * first * inside));
                color.rgb = half3(mix(float3(color.rgb), glow * color.a, 0.6 * second * inside));
                return color;
            }
            """));

        private Look? _look;
        private SKShader? _ramp;
        private bool _sways;
        private Pose _pose = Pose.Home;
        private Pose _from;
        private Go? _going;
        private double _gone;
        private double _swell = 1;
        private double _time = _shared;

        /// <summary>Por dónde va el vaivén: la curva que releva a otra sigue con su misma forma. Solo se usa en el hilo de composición.</summary>
        private static double _shared;

        protected override double? Pace => _going is not null ? 0 : !_sways ? null : Slow ? 66 : 33;

        protected override Rect Area => new(0, 0, EffectiveSize.X, Math.Clamp(_pose.CenterY + (_pose.Radius * 1.25), 0, EffectiveSize.Y));

        protected override void Take(object message)
        {
            switch (message)
            {
                case Look look:
                    _look = look;
                    _ramp?.Dispose();
                    using (var strip = new SKBitmap(new SKImageInfo(Look.Length, 1, SKColorType.Rgba8888, SKAlphaType.Unpremul)) { Pixels = look.Colors })
                    using (var image = SKImage.FromBitmap(strip))
                    {
                        _ramp = image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, new SKSamplingOptions(SKFilterMode.Linear));
                    }

                    break;
                case Sway sway:
                    _sways = sway.Moves;
                    break;
                case Go { Milliseconds: 0 } go:
                    (_pose, _going, _swell, _time) = (go.To, null, 1, _shared);
                    break;
                case Go go:
                    (_from, _going, _gone) = (_pose, go, 0);
                    break;
            }
        }

        protected override void Advance(double elapsed)
        {
            _time += _sways ? elapsed / 560 : 0;
            _shared = _time;
            if (_going is not { } going)
            {
                return;
            }

            _gone += elapsed;
            var t = Math.Min(_gone / going.Milliseconds, 1);
            _pose = Pose.Between(_from, going.To, Rise.Ease(t));
            _swell = 1 + (1.5 * Math.Sin(Math.PI * t));
            while (going.Cues is { Count: > 0 } cues && cues.Peek().At <= t)
            {
                Dispatcher.UIThread.Post(cues.Dequeue().Action);
            }

            if (t >= 1)
            {
                (_pose, _going, _swell) = (going.To, null, 1);
            }
        }

        protected override void Draw(SKCanvas canvas, double width, double height)
        {
            if (_look is null || Area.Height < 1)
            {
                return;
            }

            using var uniforms = new SKRuntimeEffectUniforms(Effect.Value)
            {
                ["width"] = (float)width,
                ["center"] = (float)_pose.CenterY,
                ["radius"] = (float)_pose.Radius,
                ["spread"] = (float)_pose.Spread,
                ["swell"] = (float)_swell,
                ["time"] = (float)_time,
                ["glow"] = new[] { _look.Glow.Red / 255f, _look.Glow.Green / 255f, _look.Glow.Blue / 255f },
            };
            using var children = new SKRuntimeEffectChildren(Effect.Value) { ["ramp"] = _ramp };
            using var shader = Effect.Value.ToShader(uniforms, children);
            Fill(canvas, shader, width, Area.Height, 9);
        }
    }
}
