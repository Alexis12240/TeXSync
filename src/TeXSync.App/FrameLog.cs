using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;

namespace TeXSync.App;

/// <summary>
/// Mide lo que tarda el arranque y los cuadros que se pierden en cada transición, para comprobarlo en el equipo donde se notan. Solo existe si la variable
/// <c>TEXSYNC_CUADROS</c> dice en qué archivo escribirlo. No anota nada de los documentos.
/// </summary>
internal sealed class FrameLog : Control
{
    private static readonly string? File = Environment.GetEnvironmentVariable("TEXSYNC_CUADROS") is { Length: > 0 } file ? file : null;

    /// <summary>
    /// El documento que se abre solo desde el inicio, para medir sin nadie delante: luego va a Archivo, vuelve al inicio y se cierra.
    /// Lo dice la variable <c>TEXSYNC_RECORRIDO</c>, y solo cuenta si se mide.
    /// </summary>
    public static string? Tour { get; } = File is not null && Environment.GetEnvironmentVariable("TEXSYNC_RECORRIDO") is { Length: > 0 } path ? path : null;

    private static readonly List<Watched> Watching = [];

    private static bool _started;

    private sealed record Watched(string Name, double Length, long From)
    {
        public List<double> Gaps { get; } = [];
    }

    /// <summary>Lo que se añade a la ventana para medirla; <c>null</c> si no se mide.</summary>
    public static FrameLog? Create() => File is null ? null : new FrameLog { Width = 1, Height = 1, IsHitTestVisible = false };

    /// <summary>Anota cuánto ha pasado desde que se lanzó la app hasta este momento.</summary>
    public static void Moment(string name)
    {
        if (File is null)
        {
            return;
        }

        using var own = Process.GetCurrentProcess();
        var elapsed = (DateTime.Now - own.StartTime).TotalMilliseconds;
        lock (Watching)
        {
            if (!_started)
            {
                _started = true;
                System.IO.File.AppendAllText(File, $"--- arranque {DateTime.Now:HH:mm:ss}, {Path.GetFileName(Environment.ProcessPath)}{(System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported ? "" : ", nativo")}\n");
            }

            System.IO.File.AppendAllText(File, string.Create(CultureInfo.InvariantCulture, $"{elapsed:0} ms\t{name}\n"));
        }
    }

    /// <summary>Empieza una transición que dura esos milisegundos.</summary>
    public static void Watch(string name, double milliseconds)
    {
        if (File is null)
        {
            return;
        }

        lock (Watching)
        {
            Watching.Add(new Watched(name, milliseconds, Stopwatch.GetTimestamp()));
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (ElementComposition.GetElementVisual(this) is { } own)
        {
            var visual = own.Compositor.CreateCustomVisual(new Clock());
            visual.Size = new Vector(1, 1);
            ElementComposition.SetElementChildVisual(this, visual);
            visual.SendHandlerMessage(this);
        }
    }

    private static void Tick(long last, double gap)
    {
        lock (Watching)
        {
            for (var i = Watching.Count - 1; i >= 0; i--)
            {
                var one = Watching[i];
                if (last >= one.From)
                {
                    one.Gaps.Add(gap); // El cuadro en el que aún no había empezado no cuenta: suele ser el que la preparó.
                }

                if (one.Gaps.Count == 0 || Stopwatch.GetElapsedTime(one.From).TotalMilliseconds < one.Length)
                {
                    continue;
                }

                Watching.RemoveAt(i);
                var usual = one.Gaps.Order().ElementAt(one.Gaps.Count / 2);
                var line = string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:HH:mm:ss.fff}\t{one.Name}\t{one.Length:0} ms\t{one.Gaps.Count} cuadros\tnormal {usual:0.0}\tpeor {one.Gaps.Max():0.0}\tlargos {one.Gaps.Count(g => g > usual * 1.6)}\t{string.Join(' ', one.Gaps.Select(g => g.ToString("0", CultureInfo.InvariantCulture)))}\n");
                System.IO.File.AppendAllText(File!, line);
            }
        }
    }

    /// <summary>Un reloj en el hilo que dibuja: entre dos avisos cabe lo que tardó el cuadro.</summary>
    private sealed class Clock : CompositionCustomVisualHandler
    {
        private long _last;

        public override void OnMessage(object message) => RegisterForNextAnimationFrameUpdate();

        public override void OnAnimationFrameUpdate()
        {
            var now = Stopwatch.GetTimestamp();
            if (_last != 0)
            {
                Tick(_last, Stopwatch.GetElapsedTime(_last, now).TotalMilliseconds);
            }

            _last = now;
            RegisterForNextAnimationFrameUpdate();
        }

        public override void OnRender(Avalonia.Media.ImmediateDrawingContext drawingContext)
        {
        }
    }
}
