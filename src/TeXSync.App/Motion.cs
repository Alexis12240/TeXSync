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

    private static readonly SplineEasing Settle = new(0.22, 1, 0.36, 1);

    /// <summary>Algo que acaba de aparecer entra desde un lado, aclarándose.</summary>
    /// <param name="x">Desde cuánto a la derecha llega.</param>
    /// <param name="y">Desde cuánto más abajo.</param>
    /// <param name="delay">Lo que espera, sin verse todavía.</param>
    public static Task EnterAsync(Control? control, double x, double y, double milliseconds, double delay = 0) => FadeAsync(control, new Vector3D(x, y, 0), default, 0, 1, milliseconds, delay);

    /// <summary>Algo se va, deshaciéndose hacia arriba. Quien llama lo oculta al terminar.</summary>
    public static Task LeaveAsync(Control? control, double y, double milliseconds) => FadeAsync(control, default, new Vector3D(0, y, 0), 1, 0, milliseconds, 0);

    /// <summary>Hace algo cuando lo que se acaba de cambiar ya se maquetó y se mandó dibujar: antes, la animación empezaría con cuadros perdidos.</summary>
    public static void WhenDrawn(Control control, Action action)
    {
        var frames = 0;
        Frames(control, _ =>
        {
            if (++frames < 3)
            {
                return true;
            }

            action();
            return false;
        });
    }

    private static async Task FadeAsync(Control? control, Vector3D from, Vector3D to, float start, float end, double milliseconds, double delay)
    {
        if (control is null || !Enabled || TopLevel.GetTopLevel(control) is not { IsVisible: true })
        {
            return;
        }

        if (ElementComposition.GetElementVisual(control) is not { } visual)
        {
            return;
        }

        // En el hilo de composición: maquetar lo que acaba de aparecer no le quita cuadros.
        var length = TimeSpan.FromMilliseconds(milliseconds);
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
        Hold(control, 1);
        FrameLog.Watch($"{(end > start ? "entra" : "se va")} {control.Name ?? control.GetType().Name}", milliseconds + delay);
        visual.StartAnimation("Opacity", opacity);
        visual.StartAnimation("Translation", place);
        await Task.Delay(length + opacity.DelayTime);
        Hold(control, -1);
    }

    /// <summary>Lo que se está moviendo, y cuántas animaciones lo mueven a la vez.</summary>
    private static readonly Dictionary<Control, int> Held = [];

    /// <summary>
    /// Mientras algo se mueve se dibuja una vez y en cada cuadro se pone esa imagen. Sin esto, sus letras y sus sombras se vuelven a
    /// dibujar cada vez, y en una pantalla de muchos píxeles no da tiempo.
    /// </summary>
    private static void Hold(Control control, int change)
    {
        var count = Held.GetValueOrDefault(control) + change;
        if (count > 0)
        {
            Held[control] = count;
            control.CacheMode ??= new BitmapCache { SnapsToDevicePixels = true };
        }
        else
        {
            Held.Remove(control);
            control.CacheMode = null;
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
