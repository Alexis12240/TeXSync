using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using TeXSync.App;

namespace TeXSync.Setup;

public sealed class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            AppTheme.Follow(this);
            desktop.MainWindow = new SetupWindow(new Setup(), updates: desktop.Args?.Contains(Program.Update) == true);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
