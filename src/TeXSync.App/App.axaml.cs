using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using TeXSync.Rendering;

namespace TeXSync.App;

public sealed class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        FrameLog.Moment("estilos cargados");
        TextRules.Prepare();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            FrameLog.Moment("Avalonia lista");
            Faults.Watch(desktop);
            Settings.Load();
            TexSettings.Start();
            AppTheme.Follow(this);
            if (desktop.Args is [UninstallWindow.Option, ..])
            {
                desktop.MainWindow = new UninstallWindow();
                base.OnFrameworkInitializationCompleted();
                return;
            }

            ProjectFile.CleanUp();
            TexDrawings.Start();
            FrameLog.Moment("ajustes leídos");
            desktop.MainWindow = MainWindow.AtStart(desktop.Args is [var path, ..] ? path : null);
            FrameLog.Moment("ventana creada");
            Updater.Start();
            _ = Task.Run(FaultReports.SendAsync);
            desktop.Exit += (_, _) => Updater.Finish();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
