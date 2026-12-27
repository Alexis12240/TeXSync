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
        TextRules.Prepare();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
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
            desktop.MainWindow = MainWindow.AtStart(desktop.Args is [var path, ..] ? path : null);
            Updater.Start();
            desktop.Exit += (_, _) => Updater.Finish();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
