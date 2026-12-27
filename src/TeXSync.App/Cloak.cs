using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Threading;

namespace TeXSync.App;

/// <summary>
/// Windows enseña el marco de una ventana en cuanto se abre, y su contenido cuando la app termina de dibujarlo: durante un momento se
/// ve vacía. Con esto sale ya dibujada. Mientras tanto existe y recibe el foco, pero no se ve.
/// </summary>
internal static class Cloak
{
    private const uint Cloaked = 13; // DWMWA_CLOAK

    /// <summary>Por si no llegara a dibujarse: más vale una ventana vacía que ninguna.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1.5);

    /// <summary>Se pide antes de abrirla.</summary>
    public static void UntilDrawn(Window window)
    {
        if (!OperatingSystem.IsWindows() || !Set(window, true))
        {
            return;
        }

        if (FrameLog.Tour is not null)
        {
            (window.ShowActivated, window.ShowInTaskbar) = (false, false); // Se mide sin que se vea ni quite el teclado.
            return;
        }

        window.Opened += (_, _) =>
        {
            Motion.WhenDrawn(window, Reveal);
            DispatcherTimer.RunOnce(Reveal, Patience);
        };

        void Reveal() => Set(window, false);
    }

    private static bool Set(Window window, bool cloaked)
    {
        var value = cloaked ? 1 : 0;
        return window.TryGetPlatformHandle() is { Handle: not 0 and var handle } && DwmSetWindowAttribute(handle, Cloaked, ref value, sizeof(int)) == 0;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, uint attribute, ref int value, int size);
}
