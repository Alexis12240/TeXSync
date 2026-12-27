using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Animations;

namespace TeXSync.App;

/// <summary>Las animaciones de la interfaz. Se respeta «Efectos de animación» de Windows: apagados, todo aparece ya en su sitio.</summary>
internal static class Motion
{
    private const uint GetClientAreaAnimation = 0x1042;

    public static bool Enabled => !OperatingSystem.IsWindows() || !SystemParametersInfo(GetClientAreaAnimation, 0, out var enabled, 0) || enabled != 0;

    /// <summary>
    /// Sin arrancar de golpe: si en los dos primeros cuadros ya se ha hecho casi todo, lo que queda parece un salto, y con uno que
    /// se retrase lo es.
    /// </summary>
    private static readonly SplineEasing Settle = new(0.25, 0.46, 0.3, 1);

    /// <summary>Lo que se espera, como mucho, a que algo se dibuje: con la ventana minimizada no se dibuja nada. Un documento con muchas
    /// imágenes tarda la primera vez, y si se empieza antes, la transición se pierde entera.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1.5);

    /// <summary>Casi transparente: no se nota, pero se dibuja. Por debajo de 0,003 no se dibujaría hasta que hiciera falta.</summary>
    private const float Unseen = 0.004f;

    /// <summary>Algo que acaba de aparecer entra desde un lado, aclarándose.</summary>
    /// <param name="x">Desde cuánto a la derecha llega.</param>
    /// <param name="y">Desde cuánto más abajo.</param>
    /// <param name="delay">Lo que espera, sin verse todavía.</param>
    public static Task EnterAsync(Control? control, double x, double y, double milliseconds, double delay = 0) =>
        FadeAsync(control, new Vector3D(x, y, 0), default, 0, 1, milliseconds, delay);

    /// <summary>Lo mismo para algo que por dentro también se mueve: guardar su imagen solo daría más trabajo.</summary>
    public static Task EnterLiveAsync(Control control, double milliseconds) =>
        FadeAsync(control, default, default, 0, 1, milliseconds, 0, live: true);

    /// <summary>Algo se va, deshaciéndose hacia arriba. Quien llama lo oculta al terminar.</summary>
    public static Task LeaveAsync(Control? control, double y, double milliseconds) => FadeAsync(control, default, new Vector3D(0, y, 0), 1, 0, milliseconds, 0);

    /// <summary>
    /// Oculta unas cosas y dibuja su imagen por adelantado, de una en una para no detener lo que se está moviendo. Después entran con
    /// <see cref="EnterAsync"/> sin hacer esperar a nada; hasta entonces no se dibujan, que en cada cuadro costaría lo mismo que verlas.
    /// </summary>
    /// <param name="parts">Lo que entra, y sus trozos si es mucho para un solo cuadro: cada uno se dibuja en el suyo.</param>
    public static async Task PrepareAsync(params (Control Whole, Control[] Pieces)[] parts)
    {
        if (!Enabled)
        {
            return;
        }

        foreach (var (whole, pieces) in parts)
        {
            if (ElementComposition.GetElementVisual(whole) is { } visual && Ready.Add(whole))
            {
                Hold(whole);
                Stay(visual, 0);
                Pieces[whole] = pieces;
                foreach (var piece in pieces)
                {
                    Hold(piece);
                }
            }
        }

        foreach (var (whole, pieces) in parts)
        {
            if (ElementComposition.GetElementVisual(whole) is not { } visual || !Ready.Contains(whole))
            {
                continue;
            }

            Fade(pieces, 0);
            Stay(visual, Unseen);
            foreach (var piece in pieces)
            {
                if (Ready.Contains(whole))
                {
                    Fade([piece], 1);
                    await DrawnAsync(visual.Compositor);
                }
            }

            Fade(pieces, 1); // Si dejó de hacer falta a medias, que no quede nada sin verse.
            await DrawnAsync(visual.Compositor);
            if (Ready.Contains(whole))
            {
                Stay(visual, 0);
            }
        }

        static void Fade(Control[] pieces, float opacity)
        {
            foreach (var piece in pieces)
            {
                if (ElementComposition.GetElementVisual(piece) is { } visual)
                {
                    Stay(visual, opacity);
                }
            }
        }
    }

    /// <summary>Los trozos de lo que se preparó, que también guardan su imagen.</summary>
    private static readonly Dictionary<Control, Control[]> Pieces = [];

    /// <summary>Se ve entero otra vez, después de haberse deshecho con <see cref="LeaveAsync"/>.</summary>
    public static void Show(Control control)
    {
        if (ElementComposition.GetElementVisual(control) is { } visual)
        {
            Stay(visual, 1);
        }
    }

    /// <summary>Lo que preparó <see cref="PrepareAsync"/> se ve sin más, si no llegó a entrar.</summary>
    public static void ShowPrepared(Control control)
    {
        if (Ready.Remove(control))
        {
            Release(control);
            Show(control);
        }
    }

    /// <summary>Lo que está dibujado y esperando a entrar.</summary>
    private static readonly HashSet<Control> Ready = [];

    /// <summary>Espera a que lo que se acaba de cambiar esté en la pantalla.</summary>
    private static async Task DrawnAsync(Compositor compositor)
    {
        try
        {
            await compositor.RequestCompositionBatchCommitAsync().Rendered.WaitAsync(Patience);
        }
        catch (TimeoutException)
        {
        }
    }

    /// <summary>
    /// Se queda con esa opacidad hasta que otra animación la releve. Dura un instante, y su último valor se queda: mientras corre,
    /// aunque no cambie nada, cada cuadro vuelve a dibujar la imagen guardada de lo que la contiene.
    /// </summary>
    private static void Stay(CompositionVisual visual, float opacity)
    {
        var still = visual.Compositor.CreateScalarKeyFrameAnimation();
        still.Duration = TimeSpan.FromMilliseconds(1);
        still.InsertKeyFrame(0, opacity);
        still.InsertKeyFrame(1, opacity);
        visual.StartAnimation("Opacity", still);
    }

    /// <summary>Hace algo cuando lo que se acaba de cambiar ya se maquetó y se dibujó: antes, la animación empezaría con cuadros perdidos.</summary>
    public static void WhenDrawn(Control control, Action action)
    {
        var frames = 0;
        Frames(control, _ =>
        {
            if (++frames < 2)
            {
                return true;
            }

            ThenAsync();
            return false;
        });

        async void ThenAsync()
        {
            if (ElementComposition.GetElementVisual(control) is { } visual)
            {
                await DrawnAsync(visual.Compositor);
            }

            action();
        }
    }

    private static async Task FadeAsync(Control? control, Vector3D from, Vector3D to, float start, float end, double milliseconds, double delay, bool live = false)
    {
        if (control is null || !Enabled || TopLevel.GetTopLevel(control) is not { IsVisible: true })
        {
            return;
        }

        if (ElementComposition.GetElementVisual(control) is not { } visual)
        {
            return;
        }

        var turn = Turns[control] = Turns.GetValueOrDefault(control) + 1;
        Hold(control, live);
        if (!Ready.Remove(control))
        {
            // La animación corre en el hilo de composición, con su propio reloj: maquetar no le quita cuadros, pero lo que tarde en
            // dibujarse la primera vez se lo saltaría. Así que primero se dibuja, casi transparente, y luego empieza.
            Stay(visual, Math.Max(start, Unseen));
            await DrawnAsync(visual.Compositor);
        }
        else
        {
            Release(control); // La imagen que guardaba PrepareAsync: ya la guarda esta animación.
        }

        var length = TimeSpan.FromMilliseconds(milliseconds);
        if (Turns[control] == turn)
        {
            var opacity = visual.Compositor.CreateScalarKeyFrameAnimation();
            opacity.Duration = length;
            opacity.InsertKeyFrame(0, start, Settle);
            opacity.InsertKeyFrame(1, end, Settle);
            var place = visual.Compositor.CreateVector3DKeyFrameAnimation();
            place.Duration = length;
            place.InsertKeyFrame(0, from, Settle);
            place.InsertKeyFrame(1, to, Settle);
            opacity.DelayTime = place.DelayTime = TimeSpan.FromMilliseconds(delay);
            opacity.DelayBehavior = place.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            FrameLog.Watch($"{(end > start ? "entra" : "se va")} {control.Name ?? control.GetType().Name}", milliseconds + delay);
            visual.StartAnimation("Opacity", opacity);
            visual.StartAnimation("Translation", place);
        }

        await Task.Delay(length + TimeSpan.FromMilliseconds(delay));
        Release(control);
        if (!Held.ContainsKey(control))
        {
            Turns.Remove(control);
        }
    }

    /// <summary>Cuál es la última animación de cada cosa: una que esperaba a dibujarse no releva a la que llegó después.</summary>
    private static readonly Dictionary<Control, int> Turns = [];

    /// <summary>Lo que se está moviendo, y cuántas animaciones lo mueven a la vez.</summary>
    private static readonly Dictionary<Control, int> Held = [];

    /// <summary>
    /// Mientras algo se mueve, o se mueve algo que lo tapa o tiene detrás, se dibuja una vez y en cada cuadro se pone esa imagen. Sin
    /// esto, sus letras y sus sombras se vuelven a dibujar cada vez, y en una pantalla de muchos píxeles no da tiempo.
    /// </summary>
    public static void Hold(Control control) => Hold(control, live: false);

    private static void Hold(Control control, bool live)
    {
        Held[control] = Held.GetValueOrDefault(control) + 1;
        if (!live)
        {
            Keep(control, new BitmapCache { SnapsToDevicePixels = true });
        }
    }

    /// <summary>Deshace un <see cref="Hold"/>.</summary>
    public static void Release(Control control)
    {
        var count = Held.GetValueOrDefault(control) - 1;
        if (count > 0)
        {
            Held[control] = count;
        }
        else if (Held.Remove(control))
        {
            Keep(control, null);
            if (Pieces.Remove(control, out var pieces))
            {
                foreach (var piece in pieces)
                {
                    Release(piece);
                }
            }
        }
    }

    /// <summary>
    /// A Avalonia no le basta con cambiar <see cref="Visual.CacheMode"/>: no hace caso hasta que el control se vuelve a dibujar por otra
    /// cosa. Hay que pedírselo.
    /// </summary>
    private static void Keep(Control control, BitmapCache? cache)
    {
        if (cache is null || control.CacheMode is null)
        {
            control.CacheMode = cache;
            control.InvalidateVisual();
        }
    }

    /// <summary>
    /// Llama en cada cuadro con los milisegundos que pasaron, hasta que se le conteste que no. Un cuadro que tardó, como los
    /// primeros de la app, cuenta poco: la animación espera en vez de saltarse un trozo.
    /// </summary>
    public static void Frames(Control control, Func<double, bool> step)
    {
        TimeSpan? last = null;
        Next();

        void Next() => TopLevel.GetTopLevel(control)?.RequestAnimationFrame(now =>
        {
            var elapsed = Math.Clamp((now - (last ?? now)).TotalMilliseconds, 0, 50);
            last = now;
            if (step(elapsed))
            {
                Next();
            }
        });
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, out int value, uint update);
}
