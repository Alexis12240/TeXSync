using SkiaSharp;

namespace TeXSync.App;

/// <summary>El fondo de la barra del título: el degradado de la app, que va y viene despacio como una marea.</summary>
internal sealed class TitleTide : LiveVisual
{
    public TitleTide() => AppTheme.Follow(this, Recolor);

    /// <summary>Si se mueve. Con las animaciones de Windows apagadas se queda quieto.</summary>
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
    private void Recolor() => Send(AppTheme.Accent.Stops.Select(c => new SKColor(c.R, c.G, c.B)).ToArray());

    protected override LivePainter CreatePainter() => new Painter();

    protected override void Describe()
    {
        Recolor();
        SendMoves();
    }

    private void SendMoves() => Send(Moves && Motion.Enabled);

    private sealed class Painter : LivePainter
    {
        private static readonly Lazy<SKRuntimeEffect> Effect = new(() => Compile("""
            uniform float2 size;
            uniform float time;
            uniform float3 night, navy, blue, sky;

            half4 main(float2 p) {
                float x = p.x / size.x;
                float y = p.y / size.y;
                // El degradado se estira y se encoge, algo inclinado, sin perder su orden: oscuro a la izquierda.
                float at = x + 0.24 * sin(0.5 * time) * (1 - 0.5 * x) + 0.09 * sin(5 * x - 0.7 * time + 0.9 * y) - 0.03 * y;
                float3 color = mix(mix(night, navy, smoothstep(0, 0.45, at)), blue, smoothstep(0.4, 1.05, at));
                // Una luz ancha que la recorre. Es tenue: las letras blancas siguen leyéndose.
                float2 d = float2((x - 0.55 - 0.45 * sin(0.36 * time)) / 0.26, (y - 0.5 - 0.5 * sin(0.38 * time)) / 1.9);
                float near = max(1 - dot(d, d), 0);
                return half4(half3(mix(color, sky, 0.42 * near * near)), 1);
            }
            """));

        private SKColor[]? _colors;
        private bool _moves;
        private double _time;

        protected override double? Pace => !_moves ? null : Slow ? 66 : 33;

        protected override void Take(object message)
        {
            if (message is SKColor[] colors)
            {
                _colors = colors;
            }
            else if (message is bool moves)
            {
                _moves = moves;
            }
        }

        protected override void Advance(double elapsed) => _time += elapsed / 1000;

        protected override void Draw(SKCanvas canvas, double width, double height)
        {
            if (_colors is not [var night, var navy, var blue, var sky, ..])
            {
                return;
            }

            using var uniforms = new SKRuntimeEffectUniforms(Effect.Value)
            {
                ["size"] = new[] { (float)width, (float)height },
                ["time"] = (float)_time,
                ["night"] = Parts(night),
                ["navy"] = Parts(navy),
                ["blue"] = Parts(blue),
                ["sky"] = Parts(sky),
            };
            using var shader = Effect.Value.ToShader(uniforms);
            Fill(canvas, shader, width, height, 4);
        }

        private static float[] Parts(SKColor color) => [color.Red / 255f, color.Green / 255f, color.Blue / 255f];
    }
}
