using Microsoft.UI.Xaml;

namespace TeXSync.App;

public sealed partial class App : Application
{
    private Window? window;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var projectPath = Environment.GetCommandLineArgs().Skip(1)
            .FirstOrDefault(path => path.EndsWith(".tsync", StringComparison.OrdinalIgnoreCase));
        window = new MainWindow(projectPath);
        window.Activate();
        _ = Task.Run(ProjectShellAssociation.Register);
    }
}
