using System.Diagnostics;
using Microsoft.UI.Xaml;

namespace TeXSync.App;

public sealed partial class App : Application
{
    private Window? window;

    public App()
    {
        InitializeComponent();
        UnhandledException += static (_, args) =>
            Trace.TraceError($"Excepción no controlada de WinUI: {args.Exception}");
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var projectPath = Environment.GetCommandLineArgs().Skip(1)
            .FirstOrDefault(path => path.EndsWith(".tsync", StringComparison.OrdinalIgnoreCase));
        window = new MainWindow(projectPath);
        window.Activate();
        _ = Task.Run(() =>
        {
            try
            {
                ProjectShellAssociation.Register();
            }
            catch (Exception error)
            {
                Trace.TraceWarning($"No se pudo registrar el tipo de archivo TeXSync: {error}");
            }
        });
    }
}
