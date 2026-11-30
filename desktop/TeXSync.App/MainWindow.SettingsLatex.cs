// SPDX-License-Identifier: Apache-2.0
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TeXSync.Core.Models;
using TeXSync.Core.Services;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private StackPanel BuildLatexSettings()
    {
        var section = new StackPanel { Spacing = 12 };
        var status = Label("Buscando una distribución LaTeX…", 13, ink);
        var chktex = Label("Buscando ChkTeX…", 13, ink);
        var progress = new ProgressBar { Visibility = Visibility.Collapsed };
        var transcript = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        var log = new Expander
        {
            Header = "Registro de operaciones",
            Content = new ScrollViewer { MaxHeight = 190, Content = transcript },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        var history = new Queue<string>();
        IProgress<string> reporter = new Progress<string>(line =>
        {
            history.Enqueue(line);
            if (history.Count > 120)
            {
                history.Dequeue();
            }
            transcript.Text = string.Join("\n", history);
        });
        var commands = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var install = new Button { Content = "Instalar TinyTeX" };
        var repair = new Button { Content = "Reparar" };
        var reinstall = new Button { Content = "Reinstalar" };
        var folder = new Button { Content = "Abrir carpeta" };
        commands.Children.Add(install);
        commands.Children.Add(repair);
        commands.Children.Add(reinstall);
        commands.Children.Add(folder);
        var engines = SettingsChoice("Motor predeterminado", ["pdfLaTeX", "XeLaTeX", "LuaLaTeX"], (int)settings.Latex.DefaultEngine);
        var consent = new Button { Content = settings.Latex.LuaLatexConsentGranted ? "Revocar autorización" : "Autorizar LuaLaTeX…" };
        var consentInfo = new InfoBar { IsOpen = true, IsClosable = false, Title = "LuaLaTeX", Severity = InfoBarSeverity.Informational };
        var filters = SettingsChoice("Paquetes de TeX Live", ["Instalados", "Faltantes del proyecto", "Todos"], 0);
        var packages = new ListView { MaxHeight = 180, SelectionMode = ListViewSelectionMode.None };
        var installMissing = new Button { Content = "Instalar faltantes", IsEnabled = false };
        var installChktex = new Button { Content = "Instalar ChkTeX", IsEnabled = false };
        var severity = SettingsChoice("Severidad de ChkTeX", ["Advertencia", "Error"], (int)settings.Latex.ChktexSeverity);
        LatexDistribution? distribution = null;
        string[] missing = [];
        var busy = false;
        var resetEngine = false;

        Append(section, status, commands, progress, log, Rule(), engines, consentInfo, consent, Rule(), filters, packages,
            installMissing, Rule(), chktex, installChktex,
            Toggle("Habilitar ChkTeX", settings.Latex.ChktexEnabled,
                value => ChangeSettings(settings with { Latex = settings.Latex with { ChktexEnabled = value } })), severity);

        engines.SelectionChanged += (_, _) =>
        {
            if (!resetEngine && engines.SelectedIndex >= 0)
            {
                _ = ChangeEngineAsync();
            }
        };
        consent.Click += (_, _) => _ = ManageConsentAsync(!settings.Latex.LuaLatexConsentGranted);
        severity.SelectionChanged += (_, _) =>
        {
            if (severity.SelectedIndex >= 0)
            {
                ChangeSettings(settings with { Latex = settings.Latex with { ChktexSeverity = (ChktexSeverity)severity.SelectedIndex } });
            }
        };
        install.Click += (_, _) => _ = ManageAsync(TinyTeXOperation.Install);
        repair.Click += (_, _) => _ = ManageAsync(TinyTeXOperation.Repair);
        reinstall.Click += (_, _) => _ = ManageAsync(TinyTeXOperation.Reinstall);
        folder.Click += (_, _) =>
        {
            if (distribution is { } found)
            {
                _ = Windows.System.Launcher.LaunchFolderPathAsync(found.Root);
            }
        };
        filters.SelectionChanged += (_, _) => _ = RunAsync(RefreshPackagesAsync);
        installMissing.Click += (_, _) => _ = RunAsync(async () =>
        {
            await distributions.InstallPackagesAsync(distribution!, missing, reporter);
            await RefreshAsync();
            ScheduleLatexSync();
        });
        installChktex.Click += (_, _) => _ = RunAsync(async () =>
        {
            await distributions.InstallChktexAsync(distribution!, reporter);
            await RefreshAsync();
        });
        UpdateConsent();
        _ = RunAsync(RefreshAsync);

        return section;

        async Task ChangeEngineAsync()
        {
            var engine = (LatexEngine)engines.SelectedIndex;
            if (engine == LatexEngine.LuaLatex && !settings.Latex.LuaLatexConsentGranted)
            {
                if (!await ConfirmLuaAsync())
                {
                    ResetEngine();
                    return;
                }
                ChangeSettings(settings with { Latex = settings.Latex with { DefaultEngine = engine, LuaLatexConsentGranted = true } });
            }
            else
            {
                ChangeSettings(settings with { Latex = settings.Latex with { DefaultEngine = engine } });
            }
            UpdateConsent();
        }

        async Task ManageConsentAsync(bool grant)
        {
            if (grant && !await ConfirmLuaAsync())
            {
                return;
            }
            var engine = !grant && settings.Latex.DefaultEngine == LatexEngine.LuaLatex
                ? LatexEngine.PdfLatex : settings.Latex.DefaultEngine;
            ChangeSettings(settings with { Latex = settings.Latex with { DefaultEngine = engine, LuaLatexConsentGranted = grant } });
            ResetEngine();
            UpdateConsent();
        }

        void ResetEngine()
        {
            resetEngine = true;
            engines.SelectedIndex = (int)settings.Latex.DefaultEngine;
            resetEngine = false;
        }

        void UpdateConsent()
        {
            var granted = settings.Latex.LuaLatexConsentGranted;
            consent.Content = granted ? "Revocar autorización" : "Autorizar LuaLaTeX…";
            consentInfo.Message = granted ? "Autorizado como motor predeterminado."
                : "LuaLaTeX requiere autorización para ejecutar Lua.";
        }

        async Task ManageAsync(TinyTeXOperation operation)
        {
            if (operation == TinyTeXOperation.Reinstall)
            {
                var confirm = new ContentDialog
                {
                    XamlRoot = section.XamlRoot, Title = "¿Reinstalar TinyTeX?",
                    Content = "Se reemplazará la copia administrada de TeXSync y sus paquetes agregados.",
                    PrimaryButtonText = "Reinstalar", CloseButtonText = "Cancelar",
                };
                if (await confirm.ShowAsync() != ContentDialogResult.Primary)
                {
                    return;
                }
            }
            await RunAsync(async () =>
            {
                if (compilingLatex || preparingEngine)
                {
                    throw new InvalidOperationException("Espera a que termine la operación LaTeX actual.");
                }
                log.IsExpanded = true;
                preparingEngine = true;
                try
                {
                    RefreshEngineActions();
                    await distributions.ManageTinyTeXAsync(operation, reporter);
                    await RefreshAsync();
                    ScheduleLatexSync();
                }
                finally
                {
                    preparingEngine = false;
                    if (!closed)
                    {
                        RefreshEngineActions();
                    }
                }
            });
        }

        async Task RefreshAsync()
        {
            distribution = await distributions.DetectAsync();
            SetEngineStatus(distribution);
            status.Text = distribution is { } found
                ? $"{(found.Managed ? "TinyTeX administrado" : found.Kind)}\n{found.Version}\n{found.Root}"
                : "No se encontró TinyTeX, TeX Live ni MiKTeX.";
            chktex.Text = distribution?.ChktexVersion ?? "ChkTeX no detectado.";
            await RefreshPackagesAsync();
        }

        async Task RefreshPackagesAsync()
        {
            missing = [];
            if (distribution is not { HasPackageManager: true } found)
            {
                packages.ItemsSource = Array.Empty<string>();
                return;
            }
            if (filters.SelectedIndex == 1)
            {
                missing = await distributions.FindMissingAsync(found,
                    showExample ? "" : latexDraft ?? document.ReadLatexSource().Source, missingLatexPackage,
                    SettingsService.FindProjectRoot(projectPath) ?? externalResources);
                packages.ItemsSource = missing;
                if (missing.Length == 0)
                {
                    packages.ItemsSource = new[] { "No se detectaron paquetes faltantes." };
                }
                return;
            }
            packages.ItemsSource = await distributions.ListPackagesAsync(found, installedOnly: filters.SelectedIndex == 0);
        }

        async Task RunAsync(Func<Task> work)
        {
            if (busy)
            {
                return;
            }
            busy = true;
            progress.Visibility = Visibility.Visible;
            progress.IsIndeterminate = true;
            UpdateButtons();
            try
            {
                await work();
            }
            catch (Exception error)
            {
                reporter.Report(error.Message);
                log.IsExpanded = true;
                settingsWindow?.ShowStatus(error.Message);
            }
            finally
            {
                busy = false;
                progress.IsIndeterminate = false;
                progress.Visibility = Visibility.Collapsed;
                UpdateButtons();
            }
        }

        void UpdateButtons()
        {
            filters.IsEnabled = !busy && distribution is { HasPackageManager: true };
            folder.IsEnabled = !busy && distribution is not null;
            install.IsEnabled = !busy && !distributions.HasManagedDirectory;
            repair.IsEnabled = !busy && distributions.HasManagedDirectory;
            reinstall.IsEnabled = !busy && distributions.HasManagedDirectory;
            installMissing.IsEnabled = !busy && missing.Length > 0;
            installChktex.IsEnabled = !busy && distribution is { ChktexVersion: null } checker &&
                distributions.CanInstallChktex(checker);
        }

        async Task<bool> ConfirmLuaAsync()
        {
            var dialog = new ContentDialog
            {
                Title = "¿Autorizar LuaLaTeX?",
                Content = "LuaLaTeX puede ejecutar código Lua incluido en el documento. Autorízalo solo para fuentes de confianza.",
                PrimaryButtonText = "Autorizar", CloseButtonText = "Cancelar", DefaultButton = ContentDialogButton.Close,
                XamlRoot = section.XamlRoot,
            };
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
    }

    private static void Append(StackPanel panel, params UIElement[] controls)
    {
        foreach (var control in controls)
        {
            panel.Children.Add(control);
        }
    }
}
