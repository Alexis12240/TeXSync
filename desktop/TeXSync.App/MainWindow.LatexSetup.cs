using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TeXSync.Interop;
using TeXSync.Core.Services;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private LatexEngineInfo? latexEngine;
    private LatexDistribution? detectedDistribution;
    private bool checkingEngine;
    private bool preparingEngine;
    private string? missingLatexPackage;
    private string? engineIssue;
    private Border? engineLauncherCard;
    private FontIcon? engineLauncherGlyph;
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
        try
        {
            RefreshEngineActions();
            SetEngineStatus(await distributions.DetectAsync());
        }
        catch (Exception error)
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

    private void OnAllowLua(object sender, RoutedEventArgs args) => _ = RunWindowAction(async () =>
    {
        allowLua = true;
        needsLuaConsent = false;
        RefreshEngineActions();
        await CompileDraft();
    });

    private void OnEngineAction(object sender, RoutedEventArgs args) =>
        _ = RunWindowAction(() => PrepareLatexEngineAsync(sender is FrameworkElement { Tag: string file } ? file : null));

    private async Task PrepareLatexEngineAsync(string? packageFile)
    {
        if (preparingEngine || checkingEngine || closed)
        {
            return;
        }
        var retryCompilation = false;
        preparingEngine = true;
        engineIssue = null;
        try
        {
            RefreshEngineActions();
            if (packageFile is null)
            {
                await distributions.ManageTinyTeXAsync(TinyTeXOperation.Install);
            }
            else if (detectedDistribution is { } found)
            {
                await distributions.InstallMissingFileAsync(found, packageFile);
            }
            else
            {
                throw new InvalidOperationException("No se detectó la distribución que debe instalar el paquete.");
            }
            SetEngineStatus(await distributions.DetectAsync());
            if (!closed && engineIssue is null)
            {
                FileStatus.Text = packageFile is null ? "Motor LaTeX listo." : "Paquete agregado.";
                if (packageFile is not null)
                {
                    failedAutomaticPackages.Remove(packageFile);
                }
                missingLatexPackage = null;
                retryCompilation = latexDraft is not null && (externalLatex || packageFile is not null);
            }
            else if (!closed)
            {
                FileStatus.Text = engineIssue;
            }
        }
        catch (Exception error)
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

    private void SetEngineStatus(LatexDistribution? distribution)
    {
        detectedDistribution = distribution;
        latexEngine = new LatexEngineInfo(distribution is null ? LatexEngineAvailability.Missing :
            distribution.Managed ? LatexEngineAvailability.Managed : LatexEngineAvailability.Existing,
            null, distribution?.HasPackageManager == true);
        engineIssue = null;
        RefreshEngineActions();
        ScheduleLatexReview();
    }

    private void RefreshEngineActions()
    {
        var needsEngine = latexEngine?.Kind == LatexEngineAvailability.Missing;
        if (engineLauncherStatus is { } status && engineLauncherAction is { } action && engineLauncherProgress is { } progress)
        {
            if (engineLauncherCard is { } card)
            {
                card.Background = needsEngine ? surface : selectedSurface;
            }
            status.FontWeight = needsEngine ? Microsoft.UI.Text.FontWeights.Normal : Microsoft.UI.Text.FontWeights.SemiBold;
            ToolTipService.SetToolTip(status, latexEngine?.Kind == LatexEngineAvailability.Managed
                ? "Motor administrado por TeXSync." : latexEngine?.Kind == LatexEngineAvailability.Existing
                    ? "TeXSync usa el motor que ya tienes instalado." : null);
            status.Text = engineIssue ?? (preparingEngine ? "Preparando el motor LaTeX…" :
                checkingEngine ? "Buscando un motor LaTeX…" : latexEngine?.Kind switch
                {
                    LatexEngineAvailability.Managed or LatexEngineAvailability.Existing => "LaTeX listo",
                    LatexEngineAvailability.Missing => "Instala el motor para compilar LaTeX completo. Puedes abrir y editar proyectos mientras tanto.",
                    _ => "Motor LaTeX",
                });
            var busy = preparingEngine || checkingEngine;
            var needsAttention = needsEngine || engineIssue is not null;
            status.Visibility = VisibilityFor(needsAttention && engineIssue is not null);
            if (engineLauncherGlyph is { } glyph)
            {
                glyph.Visibility = VisibilityFor(!busy);
                glyph.Glyph = needsAttention ? "\uE7BA" : "\uE73E";
                glyph.Foreground = needsAttention ? muted : Brush(25, 135, 109);
                var accessibleStatus = busy ? "Comprobando LaTeX" : status.Text;
                if (engineLauncherCard is { } indicator)
                {
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(indicator, accessibleStatus);
                    ToolTipService.SetToolTip(indicator, accessibleStatus);
                }
            }
            action.Visibility = VisibilityFor(needsEngine);
            action.IsEnabled = !preparingEngine && !checkingEngine;
            action.Content = new FontIcon { Glyph = "\uE896", FontSize = 14 };
            var installLabel = engineIssue is not null ? "Reintentar instalación" : "Instalar motor LaTeX · 74 MB";
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(action, installLabel);
            ToolTipService.SetToolTip(action, installLabel);
            progress.IsActive = preparingEngine || checkingEngine;
            progress.Visibility = VisibilityFor(progress.IsActive);
        }
        foreach (var pane in panes)
        {
            var offersPackage = latexEngine?.CanInstallPackages == true && missingLatexPackage is not null;
            pane.EngineSetupActions.Visibility = VisibilityFor(externalLatex);
            pane.LinkResourcesAction.Visibility = VisibilityFor(externalLatex && !needsLuaConsent);
            pane.LinkResourcesAction.IsEnabled = !compilingLatex && !preparingEngine;
            pane.AllowLuaAction.Visibility = VisibilityFor(needsLuaConsent);
            pane.AllowLuaAction.IsEnabled = !compilingLatex;
            pane.EngineAction.Visibility = VisibilityFor(needsEngine || offersPackage);
            pane.EngineAction.IsEnabled = !preparingEngine && !checkingEngine && !compilingLatex;
            pane.EngineAction.Tag = offersPackage ? missingLatexPackage : null;
            pane.CompiledPdfView.SetEngineActions(
                offersPackage ? $"Agregar {missingLatexPackage}" : needsEngine ? "Instalar motor LaTeX" : null,
                needsLuaConsent, preparingEngine || checkingEngine || compilingLatex);
            pane.EngineAction.Content = preparingEngine ? "Preparando…" :
                offersPackage ? $"Agregar {missingLatexPackage}" : "Instalar motor LaTeX";
            pane.EngineSetupProgress.IsActive = preparingEngine;
            pane.EngineSetupProgress.Visibility = VisibilityFor(preparingEngine);
            pane.EngineSetupError.Text = engineIssue ?? "";
            pane.EngineSetupError.Visibility = VisibilityFor(engineIssue is not null && (needsEngine || offersPackage));
        }
    }
}
