using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using TeXSync.App;
using TeXSync.Distribution;
using TeXSync.Tex;

namespace TeXSync.Setup;

/// <summary>
/// El instalador: la misma animación con la que abre TeXSync, una bienvenida con un solo botón y las opciones para quien las
/// quiera. Mientras instala, la curva baja y llena la ventana; al acabar vuelve a subir.
/// </summary>
internal sealed partial class SetupWindow : Window
{
    private readonly Setup _setup;
    private readonly bool _updates;
    private Action? _skipLatex;
    private bool _closed;
    private double _progress;
    private bool _installing;

    public SetupWindow(Setup setup, bool updates)
    {
        (_setup, _updates) = (setup, updates);
        InitializeComponent();
        Logo.Size = 68;
        Curve.Moves = true;
        MinimizeButton.Click += (_, _) => WindowState = WindowState.Minimized;
        CloseButton.Click += (_, _) => Close();
        InstallButton.Click += (_, _) => _ = InstallAsync();
        InstallNowButton.Click += (_, _) => _ = InstallAsync();
        RetryButton.Click += (_, _) => _ = InstallAsync();
        OptionsButton.Click += (_, _) => ShowOptions();
        BackButton.Click += (_, _) => ShowWelcome();
        FolderButton.Click += (_, _) => _ = ChooseFolderAsync();
        DesktopSwitch.IsCheckedChanged += (_, _) => _setup.DesktopShortcut = DesktopSwitch.IsChecked == true;
        LatexSwitch.IsCheckedChanged += (_, _) => _setup.Latex = LatexSwitch.IsChecked == true;
        SkipButton.Click += (_, _) => _skipLatex?.Invoke();
        OpenButton.Click += (_, _) => Open();
        Track.SizeChanged += (_, _) => ShowProgress(_progress);
        Closing += (_, e) =>
        {
            // Cambiar las carpetas dura un momento y no se corta a la mitad.
            e.Cancel = _installing;
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _skipLatex?.Invoke();
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (Opening.IsVisible)
            {
                Opening.Finish();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && Options.IsVisible)
            {
                ShowWelcome();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);

        Curve.Place(Dome.Pose.Opening);
        if (updates)
        {
            Title = "Actualizar TeXSync";
            Opened += (_, _) => _ = InstallAsync();
            return;
        }

        Opening.Finished += ShowWelcome;
        if (Motion.Enabled)
        {
            Opening.Prepare(brief: false);
            Opened += (_, _) => Opening.Start();
        }
        else
        {
            ShowWelcome();
        }
    }

    // ---- Las pantallas ----

    internal void ShowWelcome()
    {
        Curve.MoveTo(Dome.Pose.Home, 1300);
        InstallButton.Content = _setup.Previous is not { } previous ? "Instalar" : previous < Setup.Version ? "Actualizar" : "Volver a instalar";
        Summary.Text = "Se instala solo para ti, sin permisos de administrador. "
            + (_setup.Previous is { } old && old != Setup.Version ? $"Cambia la versión {old} que ya tienes; tus documentos y ajustes se quedan como están."
                : _setup.Latex ? $"\nDescarga también un LaTeX pequeño ({Megabytes(TexEngine.DownloadSize)} MB)."
                : string.Empty);
        VersionText.Text = $"Versión {Setup.Version}, canal {ChannelFile.Name(Setup.Version.Channel)}";
        Show(Welcome);
        InstallButton.Focus();
    }

    internal void ShowOptions()
    {
        Curve.MoveTo(Dome.Pose.Between(Dome.Pose.Home, Dome.Pose.Away, 0.36), 700);
        FolderText.Text = _setup.Folder;
        DesktopSwitch.IsChecked = _setup.DesktopShortcut;
        LatexSwitch.IsChecked = _setup.Latex;
        LatexSwitch.IsVisible = TexEngine.CanInstall && TexEngine.Source == TexSource.None;
        LatexText.Text = TexEngine.Source != TexSource.None ? "Ya tienes LaTeX en este equipo y TeXSync lo va a usar"
            : $"Descarga {Megabytes(TexEngine.DownloadSize)} MB. Compila tus archivos .tex y agrega solo los paquetes que vayas necesitando. Sin él, puedes escribir y exportar igual, y descargarlo después.";
        Show(Options);
        FolderButton.Focus();
    }

    internal void ShowWorking(string step, string detail)
    {
        if (!Working.IsVisible)
        {
            Curve.MoveTo(Dome.Pose.Opening, 900);
            Show(Working);
        }

        RetryButton.IsVisible = SkipButton.IsVisible = false;
        Track.IsVisible = true;
        (StepText.Text, StepDetail.Text) = (step, detail);
        ShowProgress(0);
    }

    internal void ShowDone(bool latexFailed)
    {
        Curve.MoveTo(Dome.Pose.Home, 1300);
        DoneText.Text = _setup.Previous is null ? "TeXSync está listo" : $"Ya tienes la versión {Setup.Version}";
        DoneDetail.Text = "Los proyectos .tsync se abren con doble clic. "
            + (latexFailed ? "LaTeX no se descargó: puedes hacerlo cuando quieras en Configuración, LaTeX."
                : "Las versiones nuevas te llegan dentro de la app, en Configuración, Actualizaciones.");
        Show(Done);
        OpenButton.Focus();
    }

    private void ShowProblem(string title, string detail)
    {
        ShowWorking(title, detail);
        Track.IsVisible = false;
        RetryButton.IsVisible = true;
        RetryButton.Focus();
    }

    private void Show(Control page)
    {
        foreach (var other in new Control[] { Welcome, Options, Working, Done })
        {
            other.IsVisible = other == page;
        }

        // En las opciones la curva queda en el centro y los botones de la ventana, fuera de ella.
        Caption.Classes.Set("onCard", page == Options);
        _ = Motion.EnterAsync(page, 0, 18, 520);
        if (page == Welcome || page == Done)
        {
            _ = EnterBelowAsync(page == Welcome ? WelcomeBelow : DoneBelow);
        }
    }

    /// <summary>Lo de abajo va sobre el fondo claro: espera a que la curva suba y lo descubra.</summary>
    private static async Task EnterBelowAsync(Control below)
    {
        if (Motion.Enabled)
        {
            below.Opacity = 0;
            await Task.Delay(620);
            below.Opacity = 1;
            await Motion.EnterAsync(below, 0, 14, 420);
        }
    }

    internal void ShowProgress(double value)
    {
        _progress = value;
        Fill.Width = Track.Bounds.Width * Math.Clamp(value, 0, 1);
    }

    // ---- Lo que hace ----

    private async Task ChooseFolderAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Dónde instalar TeXSync" });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
        {
            _setup.Folder = path;
            FolderText.Text = _setup.Folder;
        }
    }

    private async Task InstallAsync()
    {
        var latexFailed = false;
        try
        {
            await WaitForAppAsync();
            ShowWorking(_updates || _setup.Previous is not null ? "Actualizando TeXSync" : "Instalando TeXSync", $"Versión {Setup.Version}");
            _installing = true;
            var progress = new Progress<double>(ShowProgress);

            // Que se llegue a ver qué pasa, aunque el equipo sea muy rápido.
            await Task.WhenAll(Task.Run(() => _setup.Install(progress)), Task.Delay(Motion.Enabled ? 1100 : 0));
            _installing = false;
            if (_setup.Latex && !_updates)
            {
                latexFailed = !await DownloadLatexAsync();
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _installing = false;
            ShowProblem("No se pudo instalar", exception is UnauthorizedAccessException ? $"Windows no deja escribir en {_setup.Folder}. Elige otra carpeta o cierra lo que la esté usando." : exception.Message);
            return;
        }
        catch (OperationCanceledException)
        {
            return; // Se cerró la ventana.
        }

        if (_updates)
        {
            Open();
        }
        else
        {
            ShowDone(latexFailed);
        }
    }

    /// <summary>TeXSync no se puede cambiar mientras está abierto: se espera a que cada quien guarde y lo cierre.</summary>
    private async Task WaitForAppAsync()
    {
        for (var waited = 0; _setup.Target.Running().Count > 0; waited++)
        {
            // La app se está cerrando sola para actualizarse: solo se dice algo si tarda.
            if (!_updates || waited > 8)
            {
                if (StepText.Text != CloseFirst)
                {
                    ShowWorking(CloseFirst, "Guarda lo que tengas pendiente y cierra sus ventanas. La instalación sigue sola.");
                    Track.IsVisible = false;
                }
            }

            await Task.Delay(500);
            if (_closed)
            {
                throw new OperationCanceledException();
            }
        }
    }

    private const string CloseFirst = "Cierra TeXSync para seguir";

    /// <summary>TeXSync ya está instalado: si esto falla o se salta, no pasa nada.</summary>
    private async Task<bool> DownloadLatexAsync()
    {
        ShowWorking("Descargando LaTeX", "TeXSync ya está instalado. Esto tarda unos minutos.");
        SkipButton.Content = "Seguir sin LaTeX";
        SkipButton.IsVisible = true;
        using var skip = new CancellationTokenSource();
        _skipLatex = skip.Cancel;
        try
        {
            var progress = new Progress<double>(value =>
            {
                ShowProgress(value);
                if (value >= 0.7)
                {
                    StepText.Text = "Preparando LaTeX";
                }
            });
            await Task.Run(() => TexEngine.InstallAsync(progress, skip.Token));
            return true;
        }
        catch (Exception exception) when (Download.IsExpected(exception) || exception is OperationCanceledException)
        {
            return false;
        }
        finally
        {
            _skipLatex = null;
        }
    }

    private void Open()
    {
        try
        {
            _setup.Launch();
            Close();
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            ShowProblem("TeXSync no abrió", exception.Message);
        }
    }

    private static string Megabytes(long bytes) => (bytes / 1_000_000).ToString(System.Globalization.CultureInfo.CurrentCulture);
}
