using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;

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
    public static async Task EnterAsync(Control? control, double x, double y, double milliseconds)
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
        opacity.InsertKeyFrame(0, 0, Settle);
        opacity.InsertKeyFrame(1, 1, Settle);
        var place = visual.Compositor.CreateVector3DKeyFrameAnimation();
        place.Duration = length;
        place.InsertKeyFrame(0, new Vector3D(x, y, 0), Settle);
        place.InsertKeyFrame(1, default, Settle);
        visual.StartAnimation("Opacity", opacity);
        visual.StartAnimation("Translation", place);
        await Task.Delay(length);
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
