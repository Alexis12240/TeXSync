using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;

namespace TeXSync.App;

/// <summary>
/// La primera ventana de la app. Armar la cinta y sus menús es lo que más tarda al arrancar, así que la ventana sale antes, con la
/// curva y la animación, que se dibujan en otro hilo, y lo demás se arma mientras tanto. El inicio la releva por donde vaya.
/// </summary>
public sealed partial class MainWindow
{
    /// <param name="path">El archivo con el que se abre; <c>null</c>, el inicio.</param>
    internal static MainWindow AtStart(string? path)
    {
        if (!Motion.Enabled || (path is null && Settings.Intro == IntroLength.None))
        {
            var ready = new MainWindow();
            ready.Begin(path, null, resumed: false);
            return ready;
        }

        var reading = path is null ? null : Task.Run(() => Read(path));
        var window = new MainWindow(Path.GetFileName(path));
        window.Opened += (_, _) =>
        {
            FrameLog.Moment("ventana abierta");
            Motion.WhenDrawn(window, () =>
            {
                FrameLog.Moment("primer cuadro dibujado");

                // Empieza ya a la vista, y antes de armar lo demás: con la interfaz ocupada, la orden no llegaría a quien dibuja.
                window._startLetters?.Invoke();
                Motion.WhenDrawn(window, () =>
                {
                    window.Build();
                    FrameLog.Moment("cinta y menús armados");
                    window.Begin(path, reading, resumed: true);
                    FrameLog.Moment("inicio armado");
                    if (FrameLog.Tour is { } measured)
                    {
                        _ = window.TourAsync(measured);
                    }
                });
            });
        };
        return window;
    }

    /// <summary>Hace solo lo que se mide (<see cref="FrameLog.Tour"/>), con tiempo de sobra entre una cosa y otra.</summary>
    private async Task TourAsync(string path)
    {
        await Task.Delay(5000);
        await OpenFileAsync(path);
        await Task.Delay(5000);
        OpenFilePanel();
        await Task.Delay(2500);
        ShowHome();
        await Task.Delay(2500);
        Close();
    }

    private Action? _startLetters;

    /// <summary>Solo el marco de la ventana y lo que se ve al abrir: falta <see cref="Build"/>.</summary>
    /// <param name="opening">El nombre del archivo que se abre; <c>null</c>, la animación de siempre.</param>
    private MainWindow(string? opening)
    {
        (Title, Width, Height, MinWidth, MinHeight) = ("TeXSync", 1280, 820, 720, 480);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        (ExtendClientAreaToDecorationsHint, ExtendClientAreaTitleBarHeightHint, WindowDecorations) = (true, 46, WindowDecorations.BorderOnly);
        Cloak.UntilDrawn(this);
        FitScreen();
        this[!BackgroundProperty] = new DynamicResourceExtension("CardBrush");
        var curve = new Dome { Moves = Settings.MovingCurve };
        if (opening is null)
        {
            var letters = new Intro { IsHitTestVisible = false };
            letters.Prepare(Settings.Intro == IntroLength.Short);
            curve.Place(Dome.Pose.Opening);
            Content = new Panel { Children = { curve, letters } };
            _startLetters = letters.StartAndHold;
        }
        else
        {
            curve.Place(Dome.Pose.Covering(Height));
            Content = new Panel { Children = { curve, new OpeningSign { Text = opening } } };
        }
    }

    /// <summary>Lo primero que se ve de la app, ya con la ventana armada.</summary>
    private void Begin(string? path, Task<Contents>? reading, bool resumed)
    {
        ShowHome();
        RecoverDocuments();
        if (FaultReports.MustAsk)
        {
            WhenShown(() => _ = AskAboutReportsAsync()); // El fallo de la otra vez cerró TeXSync.
        }

        if (path is null)
        {
            PlayIntro(resumed);
        }
        else
        {
            OpenAtStart(path, reading);
        }
    }
}
