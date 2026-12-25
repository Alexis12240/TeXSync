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
            AppTheme.Follow(this);
            if (desktop.Args is [UninstallWindow.Option, ..])
            {
                desktop.MainWindow = new UninstallWindow();
                base.OnFrameworkInitializationCompleted();
                return;
            }

            ProjectFile.CleanUp();
            TexDrawings.Start();
            var window = new MainWindow();
            window.ShowHome();
            window.RecoverDocuments();
            if (desktop.Args is [var path, ..])
            {
                window.OpenAtStart(path);
            }
            else
            {
                window.PlayIntro();
            }

            desktop.MainWindow = window;
            Updater.Start();
            desktop.Exit += (_, _) => Updater.Finish();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
