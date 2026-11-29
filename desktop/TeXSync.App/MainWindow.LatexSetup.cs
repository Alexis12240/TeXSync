using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TeXSync.Interop;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private LatexEngineInfo? latexEngine;
    private bool checkingEngine;
    private bool preparingEngine;
    private string? missingLatexPackage;
    private string? engineIssue;
    private TextBlock? engineLauncherStatus;
    private Button? engineLauncherAction;
    private ProgressRing? engineLauncherProgress;

    private async Task CheckLatexEngineAsync()
    {
        if (checkingEngine || preparingEngine || closed)
        {
            return;
        }
        checkingEngine = true;
        RefreshEngineActions();
        try
        {
            latexEngine = await Task.Run(() =>
            {
                using var session = new DocumentSession();
                return session.CheckLatexEngine();
            });
            engineIssue = latexEngine.Error;
        }
        catch (InvalidOperationException error)
        {
            engineIssue = error.Message;
        }
        finally
        {
            checkingEngine = false;
            if (!closed)
            {
                RefreshEngineActions();
            }
        }
    }

    private void OnEngineAction(object sender, RoutedEventArgs args) =>
        PrepareLatexEngine(sender is FrameworkElement { Tag: string file } ? file : null);

    private async void PrepareLatexEngine(string? packageFile)
    {
        if (preparingEngine || checkingEngine || closed)
        {
            return;
        }
        var retryCompilation = false;
        preparingEngine = true;
        engineIssue = null;
        RefreshEngineActions();
        try
        {
            latexEngine = await Task.Run(() =>
            {
                using var session = new DocumentSession();
                return packageFile is null ? session.InstallLatexEngine() : session.InstallLatexPackage(packageFile);
            });
            engineIssue = latexEngine.Error;
            if (!closed && engineIssue is null)
            {
                FileStatus.Text = packageFile is null ? "Motor LaTeX listo." : "Paquete agregado.";
                missingLatexPackage = null;
                retryCompilation = externalLatex && latexDraft is not null;
            }
            else if (!closed)
            {
                FileStatus.Text = engineIssue;
            }
        }
        catch (InvalidOperationException error)
        {
            engineIssue = error.Message;
            if (!closed)
            {
                FileStatus.Text = error.Message;
            }
        }
        finally
        {
            preparingEngine = false;
            if (!closed)
            {
                RefreshEngineActions();
            }
        }
        if (retryCompilation && !closed)
        {
            latexSyncTimer?.Stop();
            await CompileDraft();
        }
    }

    private void RefreshEngineActions()
    {
        var needsEngine = latexEngine?.Kind == LatexEngineAvailability.Missing;
        if (engineLauncherStatus is { } status && engineLauncherAction is { } action && engineLauncherProgress is { } progress)
        {
            status.Text = engineIssue ?? (preparingEngine ? "Preparando el motor LaTeX…" :
                checkingEngine ? "Buscando un motor LaTeX…" : latexEngine?.Kind switch
                {
                    LatexEngineAvailability.Managed => "Motor LaTeX listo · instalación de TeXSync",
                    LatexEngineAvailability.Existing => "Motor LaTeX detectado en este equipo",
                    LatexEngineAvailability.Missing => "Instala el motor para compilar LaTeX completo. Puedes abrir y editar proyectos mientras tanto.",
                    _ => "Motor LaTeX",
                });
            action.Visibility = VisibilityFor(needsEngine);
            action.IsEnabled = !preparingEngine && !checkingEngine;
            action.Content = engineIssue is not null ? "Reintentar instalación" : "Instalar motor · 74 MB";
            progress.IsActive = preparingEngine || checkingEngine;
            progress.Visibility = VisibilityFor(progress.IsActive);
        }
        foreach (var pane in panes)
        {
            var offersPackage = latexEngine?.Kind == LatexEngineAvailability.Managed && missingLatexPackage is not null;
            pane.EngineSetupActions.Visibility = VisibilityFor(needsEngine || offersPackage || preparingEngine);
            pane.EngineAction.Visibility = VisibilityFor(needsEngine || offersPackage);
            pane.EngineAction.IsEnabled = !preparingEngine && !checkingEngine && !compilingLatex;
            pane.EngineAction.Tag = offersPackage ? missingLatexPackage : null;
            pane.EngineAction.Content = preparingEngine ? "Preparando…" :
                offersPackage ? $"Agregar {missingLatexPackage}" : "Instalar motor LaTeX";
            pane.EngineSetupProgress.IsActive = preparingEngine;
            pane.EngineSetupProgress.Visibility = VisibilityFor(preparingEngine);
            pane.EngineSetupError.Text = engineIssue ?? "";
            pane.EngineSetupError.Visibility = VisibilityFor(engineIssue is not null && (needsEngine || offersPackage));
        }
    }
}
