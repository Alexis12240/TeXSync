// SPDX-License-Identifier: Apache-2.0
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TeXSync.Core.Models;
using TeXSync.Core.Services;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private readonly SettingsService settingsService = new();
    private readonly FontCatalogService fontCatalog = new();
    private readonly LatexDistributionService distributions = new();
    private readonly AssetStagingService assetStaging = new();
    private AppSettings settings = new();
    private string[] downloadedFonts = [];
    private SettingsView? settingsView;
    private bool editProjectSettings;

    private void OpenSettings()
    {
        if (fileOperation || closed)
        {
            return;
        }
        finishPreviewEdit?.Invoke(true);
        if (settingsView is not null)
        {
            CloseSettings();
            return;
        }
        var view = new SettingsView(index => index switch
        {
            0 => BuildAppearanceSettings(),
            1 => BuildFontSettings(),
            2 => BuildLatexSettings(),
            3 => BuildEditorSettings(),
            4 => BuildStorageSettings(),
            _ => throw new ArgumentOutOfRangeException(nameof(index)),
        }, CloseSettings);
        settingsView = view;
        view.ApplyTheme(darkTheme, new FontFamily(settings.Typography.InterfaceFont), chrome.Color);
        SettingsHost.Content = settingsView;
        WorkspaceBody.Visibility = Visibility.Collapsed;
        SettingsHost.Visibility = Visibility.Visible;
    }

    private void CloseSettings()
    {
        SettingsHost.Visibility = Visibility.Collapsed;
        SettingsHost.Content = null;
        settingsView = null;
        WorkspaceBody.Visibility = Visibility.Visible;
    }

    private void ReloadSettings()
    {
        try
        {
            downloadedFonts = FontCatalogService.Catalog.Where(fontCatalog.IsDownloaded).Select(font => font.Family).ToArray();
            var current = settingsService.Load(SettingsService.FindProjectRoot(projectPath));
            if (settingsView is not null && current != settings)
            {
                CloseSettings();
            }
            settings = current;
            editProjectSettings = false;
        }
        catch (Exception error)
        {
            ReportWindowError(error);
            settings = new();
        }
        ApplySettings();
    }

    private void ChangeSettings(AppSettings next)
    {
        try
        {
            var root = editProjectSettings ? SettingsService.FindProjectRoot(projectPath) : null;
            settingsService.Save(settings, next, root);
            var editorFontOnly = next == (settings with
            {
                Typography = settings.Typography with { EditorFont = next.Typography.EditorFont },
            });
            settings = next;
            if (editorFontOnly)
            {
                writingFont = next.Typography.EditorFont;
                foreach (var pane in panes)
                {
                    pane.Editor.FontFamily = new FontFamily(writingFont);
                    if (pane.View == DocumentView.Word && !showExample && !externalLatex)
                        RenderWordDocument(pane);
                    if (pane.WordEditingFont.Items.Contains(writingFont))
                        pane.WordEditingFont.SelectedItem = writingFont;
                }
            }
            else ApplySettings();
            settingsView?.ShowStatus(null);
        }
        catch (Exception error)
        {
            settingsView?.ShowStatus(error.Message);
            ReportWindowError(error);
        }
    }

    private void ApplySettings()
    {
        themeIndex = (int)settings.Theme;
        accentIndex = settings.AccentIndex;
        keepWhitePaper = settings.KeepWhitePaperInDarkThemes;
        writingFont = settings.Typography.EditorFont;
        codeFont = settings.Typography.CodeFont;
        writingSize = settings.Typography.EditorSize;
        codeSize = settings.Typography.CodeSize;
        defaultViewPair = settings.Editor.DefaultViewPair;
        directPreviewEditing = settings.Editor.DirectPreviewEditing;
        showWordRuler = settings.Editor.ShowWordRuler;
        autoSaveEnabled = settings.Storage.AutoSaveEnabled;
        reviewLanguage = settings.Editor.ReviewLanguage;
        reviewEnabled = settings.Editor.LiveReview;
        pointersVisible = settings.Editor.ShowExamplePointers;
        ApplyWindowTheme();
        UpdateActions();
        UpdatePointers();
        ScheduleAutoSave();
        ScheduleLatexSync();
        ScheduleLatexReview();

    }

    private StackPanel BuildFontSettings()
    {
        var section = new StackPanel { Spacing = 14 };
        var roles = new[]
        {
            (Label: "Interfaz", Family: settings.Typography.InterfaceFont),
            (Label: "Edición", Family: writingFont),
            (Label: "Código LaTeX", Family: codeFont),
        };
        var installed = CanvasTextFormat.GetSystemFontFamilies()
            .Concat(downloadedFonts)
            .Concat(roles.Select(role => role.Family))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        var selectors = new List<ComboBox>();
        for (var index = 0; index < roles.Length; index++)
        {
            var role = index;
            var font = new ComboBox
            {
                Header = roles[index].Label, ItemsSource = installed.ToArray(), SelectedItem = roles[index].Family,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            var sample = new TextBlock
            {
                Text = role == 2 ? @"\frac{a+b}{2}" : "Aa · El modelo describe el movimiento.",
                FontFamily = new FontFamily(roles[index].Family),
            };
            font.SelectionChanged += (_, _) =>
            {
                if (font.SelectedItem is not string family)
                {
                    return;
                }
                sample.FontFamily = new FontFamily(family);
                ChangeSettings(settings with { Typography = role switch
                {
                    0 => settings.Typography with { InterfaceFont = family },
                    1 => settings.Typography with { EditorFont = family },
                    2 => settings.Typography with { CodeFont = family },
                    _ => throw new ArgumentOutOfRangeException(nameof(role)),
                } });
            };
            selectors.Add(font);
            section.Children.Add(font);
            section.Children.Add(sample);
        }
        var writing = FontSizeChoice("Tamaño de edición", writingSize, 12, 32);
        writing.ValueChanged += (_, _) =>
        {
            if (double.IsFinite(writing.Value))
            {
                ChangeSettings(settings with { Typography = settings.Typography with { EditorSize = writing.Value } });
            }
        };
        var code = FontSizeChoice("Tamaño de código", codeSize, 10, 26);
        code.ValueChanged += (_, _) =>
        {
            if (double.IsFinite(code.Value))
            {
                ChangeSettings(settings with { Typography = settings.Typography with { CodeSize = code.Value } });
            }
        };
        section.Children.Add(writing);
        section.Children.Add(code);
        section.Children.Add(Rule());
        section.Children.Add(Label("Catálogo de fuentes", 16, ink, bold: true));
        var progress = new ProgressBar { Visibility = Visibility.Collapsed };
        section.Children.Add(progress);
        var catalog = new StackPanel { Spacing = 5 };
        section.Children.Add(catalog);
        foreach (var font in FontCatalogService.Catalog)
        {
            var button = new Button { Content = fontCatalog.IsDownloaded(font) ? "Descargada" : "Descargar" };
            button.IsEnabled = !fontCatalog.IsDownloaded(font);
            button.Click += (_, _) => _ = RunFontDownloadAsync();
            catalog.Children.Add(SettingsRow(font.Family, font.License, button));

            async Task RunFontDownloadAsync()
            {
                foreach (var row in catalog.Children.OfType<Grid>())
                {
                    row.IsHitTestVisible = false;
                }
                progress.Visibility = Visibility.Visible;
                progress.IsIndeterminate = true;
                button.IsEnabled = false;
                try
                {
                    await fontCatalog.DownloadAsync(font);
                    downloadedFonts = [.. downloadedFonts, font.Family];
                    RefreshWorkspace();
                    if (!installed.Contains(font.Family, StringComparer.OrdinalIgnoreCase))
                    {
                        installed.Add(font.Family);
                        installed.Sort(StringComparer.CurrentCultureIgnoreCase);
                        foreach (var selector in selectors)
                        {
                            var selected = selector.SelectedItem;
                            selector.ItemsSource = installed.ToArray();
                            selector.SelectedItem = selected;
                        }
                    }
                    button.Content = "Descargada";
                }
                catch (Exception error)
                {
                    button.IsEnabled = true;
                    settingsView?.ShowStatus(error.Message);
                }
                finally
                {
                    progress.IsIndeterminate = false;
                    progress.Visibility = Visibility.Collapsed;
                    foreach (var row in catalog.Children.OfType<Grid>())
                    {
                        row.IsHitTestVisible = true;
                    }
                }
            }
        }
        return section;
    }

    private StackPanel BuildEditorSettings()
    {
        var delay = FontSizeChoice("Retardo en milisegundos", settings.Editor.AutoCompileDelayMs, 100, 10_000);
        delay.SmallChange = 50;
        delay.ValueChanged += (_, _) => UpdateInteger(delay, value => UpdateEditor(settings.Editor with { AutoCompileDelayMs = value }));
        var views = SettingsChoice("Vista predeterminada", ["Editor visual ↔ PDF", "Código LaTeX ↔ Word",
            "Código LaTeX ↔ PDF", "Editor visual ↔ PowerPoint"], defaultViewPair);
        views.SelectionChanged += (_, _) =>
        {
            if (views.SelectedIndex >= 0)
            {
                UpdateEditor(settings.Editor with { DefaultViewPair = views.SelectedIndex });
            }
        };
        var language = SettingsChoice("Idioma de revisión", ["Español", "Inglés"], reviewLanguage);
        language.SelectionChanged += (_, _) =>
        {
            if (language.SelectedIndex >= 0)
            {
                UpdateEditor(settings.Editor with { ReviewLanguage = language.SelectedIndex });
            }
        };
        var width = FontSizeChoice(@"Ancho en fracciones de \textwidth", settings.Figures.WidthFraction, .05, 1);
        width.SmallChange = .05;
        width.ValueChanged += (_, _) =>
        {
            if (double.IsFinite(width.Value))
            {
                ChangeSettings(settings with { Figures = settings.Figures with { WidthFraction = width.Value } });
            }
        };
        var alignment = SettingsChoice("Alineación", ["Izquierda", "Centro", "Derecha"], (int)settings.Figures.Alignment);
        alignment.SelectionChanged += (_, _) =>
        {
            if (alignment.SelectedIndex >= 0)
            {
                ChangeSettings(settings with
                {
                    Figures = settings.Figures with { Alignment = (FigureAlignment)alignment.SelectedIndex },
                });
            }
        };
        var placement = new TextBox { Header = "Colocación LaTeX", Text = settings.Figures.Placement, MaxLength = 5 };
        placement.LostFocus += (_, _) =>
        {
            if (FigureDefaultsSettings.IsValidPlacement(placement.Text))
            {
                ChangeSettings(settings with { Figures = settings.Figures with { Placement = placement.Text } });
            }
            else
            {
                placement.Text = settings.Figures.Placement;
                settingsView?.ShowStatus("Usa las letras h, t, b y p sin repetirlas. Puedes anteponer !.");
            }
        };
        return new StackPanel
        {
            Spacing = 11,
            Children =
            {
                Toggle("Autocompilación", settings.Editor.AutoCompile, value => UpdateEditor(settings.Editor with { AutoCompile = value })),
                delay, views,
                Toggle("Regla en Word", showWordRuler, value => UpdateEditor(settings.Editor with { ShowWordRuler = value })),
                Toggle("Sincronización SyncTeX", settings.Editor.SyncTexEnabled,
                    value => UpdateEditor(settings.Editor with { SyncTexEnabled = value })),
                Toggle("Edición directa sobre la vista previa", directPreviewEditing,
                    value => UpdateEditor(settings.Editor with { DirectPreviewEditing = value })),
                Toggle("Revisión automática de LaTeX", reviewEnabled, value => UpdateEditor(settings.Editor with { LiveReview = value })),
                language,
                Toggle("Punteros en el proyecto de ejemplo", pointersVisible,
                    value => UpdateEditor(settings.Editor with { ShowExamplePointers = value })),
                Rule(), Label("Formato de figuras por defecto", 16, ink, bold: true), width, alignment, placement,
                Toggle("Incluir pie de figura", settings.Figures.IncludeCaptionByDefault,
                    value => ChangeSettings(settings with { Figures = settings.Figures with { IncludeCaptionByDefault = value } })),
            },
        };

        void UpdateEditor(EditorSettings editor) => ChangeSettings(settings with { Editor = editor });
    }

    private StackPanel BuildStorageSettings()
    {
        var interval = FontSizeChoice("Intervalo en segundos", settings.Storage.AutoSaveSeconds, 1, 600);
        interval.SmallChange = 1;
        interval.ValueChanged += (_, _) => UpdateInteger(interval,
            value => ChangeSettings(settings with { Storage = settings.Storage with { AutoSaveSeconds = value } }));
        var association = Label(FileAssociationService.IsAssociated()
            ? "TeXSync es la aplicación predeterminada para .tsync." : "Otra aplicación está asociada o no hay una asociación.", 13, ink);
        var register = new Button { Content = "Asociar .tsync" };
        register.Click += (_, _) => _ = RunWindowAction(async () =>
        {
            await Task.Run(() => FileAssociationService.Register(setDefault: true));
            association.Text = FileAssociationService.IsAssociated() ? "Asociación activa para este usuario."
                : "Registro completado. Selecciona TeXSync en Aplicaciones predeterminadas de Windows.";
        });
        var scope = Toggle("Guardar cambios como preferencias del proyecto", editProjectSettings, value =>
        {
            editProjectSettings = value;
            settingsView?.ShowStatus(value ? "Los cambios se guardarán para este proyecto." : "Los cambios se guardarán para el usuario.");
        });
        scope.IsEnabled = SettingsService.FindProjectRoot(projectPath) is not null &&
            SettingsService.HasMetadataDirectoryAvailable(projectPath);
        return new StackPanel
        {
            Spacing = 11,
            Children =
            {
                Toggle("Autoguardado", autoSaveEnabled,
                    value => ChangeSettings(settings with { Storage = settings.Storage with { AutoSaveEnabled = value } })),
                interval, Rule(), Label("Carpeta de preparación", 16, ink, bold: true),
                Label(ProjectStorageSettings.StagingDirectory + "/", 13, ink), scope, Rule(), association, register,
            },
        };
    }

    private static ToggleSwitch Toggle(string header, bool value, Action<bool> changed)
    {
        var control = SettingsToggle(value);
        control.Header = header;
        control.Toggled += (_, _) => changed(control.IsOn);
        return control;
    }

    private static void UpdateInteger(NumberBox control, Action<int> changed)
    {
        if (double.IsFinite(control.Value))
        {
            changed((int)Math.Round(control.Value));
        }
    }
}
