using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace TeXSync.App;

/// <summary>Las animaciones de la interfaz. Se respeta «Efectos de animación» de Windows: apagados, todo aparece ya en su sitio.</summary>
internal static class Motion
{
    private const uint GetClientAreaAnimation = 0x1042;

    public static bool Enabled => !OperatingSystem.IsWindows() || !SystemParametersInfo(GetClientAreaAnimation, 0, out var enabled, 0) || enabled != 0;

    /// <summary>Algo que acaba de aparecer entra desde un lado, aclarándose.</summary>
    /// <param name="x">Desde cuánto a la derecha llega.</param>
    /// <param name="y">Desde cuánto más abajo.</param>
    public static async Task EnterAsync(Control? control, double x, double y, double milliseconds)
    {
        if (control is null || !Enabled || TopLevel.GetTopLevel(control) is not { IsVisible: true })
        {
            return;
        }

        await new Animation
        {
            Duration = TimeSpan.FromMilliseconds(milliseconds),
            Easing = new SplineEasing(0.22, 1, 0.36, 1),
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters = { new Setter(Visual.OpacityProperty, 0d), new Setter(TranslateTransform.XProperty, x), new Setter(TranslateTransform.YProperty, y) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(Visual.OpacityProperty, 1d), new Setter(TranslateTransform.XProperty, 0d), new Setter(TranslateTransform.YProperty, 0d) } },
            },
        }.RunAsync(control);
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
