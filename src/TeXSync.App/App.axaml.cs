using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace TeXSync.App;

public sealed class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            AppTheme.Saved().Apply(this);
            var window = new MainWindow();
            if (desktop.Args is [var path, ..])
            {
                window.OpenPath(path);
            }
            else
            {
                window.New();
            }

            window.RecoverDocuments();
            desktop.MainWindow = window;
        }

        base.OnFrameworkInitializationCompleted();
    }
}
