using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.Windows.Storage.Pickers;
using TeXSync.Interop;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private const string ProjectSavedMessage = "Proyecto guardado.";
    private string? projectPath;
    private bool projectChanged;
    private bool closePrompt;
    private bool closeApproved;
    private bool projectSaving;
    private bool autoSaveEnabled;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? autoSaveTimer;

    private bool ProjectHasUnsavedChanges => projectChanged || latexDraft is not null && (!externalLatex || latexDraft != savedExternalSource);

    private void MarkProjectChanged()
    {
        if (FileStatus.Text == ProjectSavedMessage)
        {
            FileStatus.Text = "";
        }
        projectChanged = true;
        UpdateProjectStatus();
        ScheduleAutoSave();
    }

    private void ScheduleAutoSave()
    {
        autoSaveTimer?.Stop();
        if (!autoSaveEnabled || closed || showExample || !projectChanged || projectPath is null || latexDraft is not null)
        {
            return;
        }
        if (autoSaveTimer is null)
        {
            autoSaveTimer = DispatcherQueue.CreateTimer();
            autoSaveTimer.Interval = TimeSpan.FromMilliseconds(1200);
            autoSaveTimer.IsRepeating = false;
            autoSaveTimer.Tick += async (_, _) => await AutoSaveProjectAsync();
        }
        autoSaveTimer.Start();
    }

    private async Task AutoSaveProjectAsync()
    {
        if (!autoSaveEnabled || closed || showExample || !projectChanged || projectPath is null || latexDraft is not null)
        {
            return;
        }
        if (fileOperation || finishPreviewEdit is not null || renamingTitle)
        {
            ScheduleAutoSave();
            return;
        }
        await RunFileOperation(() => SaveProjectAsync(choosePath: false));
    }

    private void UpdateProjectStatus()
    {
        var saved = projectPath is not null && !ProjectHasUnsavedChanges;
        var label = projectSaving ? "Guardando proyecto…" : showExample ? "Ejemplo de solo lectura"
            : ProjectHasUnsavedChanges ? "Guardar cambios (Ctrl+S)"
            : saved ? "Proyecto guardado (Ctrl+S)" : "Guardar proyecto (Ctrl+S)";
        SaveGlyph.Glyph = saved ? "\uE73E" : "\uE74E";
        SaveGlyph.Opacity = ProjectHasUnsavedChanges ? 1 : 0.8;
        SaveGlyph.Visibility = VisibilityFor(!projectSaving);
        SaveProgress.Visibility = VisibilityFor(projectSaving);
        SaveProgress.IsActive = projectSaving;
        ToolTipService.SetToolTip(SaveButton, label);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(SaveButton, label);
        ProjectFileName.Text = projectPath is { } path
            ? $"Archivo: {DocumentFileName.DisplayName(path)}" : "Sin archivo de proyecto";
    }

    private async Task<string?> ChooseProjectFolder(string title)
    {
        var picker = new FolderPicker(AppWindow.Id);
        var parent = await picker.PickSingleFolderAsync();
        if (closed || parent is null)
        {
            return null;
        }
        return DocumentFileName.CreateWorkspacePath(parent.Path, title);
    }

    private async Task<bool> EnsureProjectLocation()
    {
        if (projectPath is not null)
        {
            return true;
        }
        var path = await ChooseProjectFolder(workingTitle);
        if (path is null)
        {
            return false;
        }
        var source = externalLatex ? latexDraft : null;
        await Task.Run(() => document.SaveProject(path, workingTitle, createWorkspace: true, externalSource: source, resources: externalResources));
        savedExternalSource = source;
        if (closed)
        {
            return false;
        }
        projectPath = path;
        savedExternalSource = externalLatex ? latexDraft : null;
        RememberWorkspace(path, workingTitle, externalLatex ? "Fuente LaTeX completa" : document.Render(640).Text);
        projectChanged = false;
        UpdateProjectStatus();
        return true;
    }

    private async Task SaveProjectAssets()
    {
        if (!closed && projectPath is { } path && latexDraft is null)
        {
            await Task.Run(() => document.SaveProject(path, workingTitle));
            if (!closed)
            {
                projectChanged = false;
                UpdateProjectStatus();
            }
        }
    }

    private async void OnOpenProject(object sender, RoutedEventArgs args) =>
        await RunFileOperation(() => OpenProjectAsync(asTemplate: false));

    private async void OnOpenProjectFolder(object sender, RoutedEventArgs args)
    {
        await RunFileOperation(async () =>
        {
            var picker = new FolderPicker(AppWindow.Id);
            var folder = await picker.PickSingleFolderAsync();
            if (closed || folder is null || !await ConfirmReplace("¿Abrir otro proyecto?", "Continuar"))
            {
                return;
            }
            var path = folder.Path;
            var restored = await Task.Run(() => document.OpenProject(path));
            if (!closed)
            {
                await ShowWorkingDocument(restored.Title, restored.Text, path);
                SetDefaultViews();
                ApplyLayout(LayoutMode.Split);
                RestoreExternalSource(restored.ExternalSource);
                FileStatus.Text = "Proyecto abierto.";
            }
        });
    }

    private async void OnOpenTemplate(object sender, RoutedEventArgs args) =>
        await RunFileOperation(() => OpenProjectAsync(asTemplate: true));

    private async Task OpenProjectAsync(bool asTemplate)
    {
        var picker = new FileOpenPicker(AppWindow.Id);
        picker.FileTypeFilter.Add(".tsync");
        if (asTemplate)
        {
            picker.FileTypeFilter.Add(".docx");
            picker.FileTypeFilter.Add(".dotx");
        }
        else
        {
            picker.FileTypeFilter.Add(".tex");
            picker.FileTypeFilter.Add(".docx");
            picker.FileTypeFilter.Add(".pptx");
        }
        var selected = await picker.PickSingleFileAsync();
        if (closed || selected is null ||
            !await ConfirmReplace(asTemplate ? "¿Crear desde plantilla?" : "¿Abrir otro proyecto?", "Continuar"))
        {
            return;
        }
        var path = selected.Path;
        if (!asTemplate && path.EndsWith(".tex", StringComparison.OrdinalIgnoreCase))
        {
            var source = await Task.Run(() => document.ReadSourceFile(path));
            if (!closed)
            {
                var previous = document;
                document = new DocumentSession();
                previous.Dispose();
                await ShowWorkingDocument(DocumentFileName.TitleFromPath(path), "");
                RestoreExternalSource(source, DocumentFileName.SourceDirectory(path), saved: false);
            }
            return;
        }
        if (!asTemplate && (path.EndsWith(".docx", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".pptx", StringComparison.OrdinalIgnoreCase)))
        {
            await OpenOfficeDocument(path);
            return;
        }
        var fromWord = asTemplate && !path.EndsWith(".tsync", StringComparison.OrdinalIgnoreCase);
        var restored = await Task.Run(() => fromWord
            ? new ProjectDocument(DocumentFileName.TitleFromPath(path), document.ImportOfficeText(path))
            : document.OpenProject(path));
        if (closed)
        {
            return;
        }
        await ShowWorkingDocument(restored.Title, restored.Text, asTemplate ? null : path);
        if (!closed)
        {
            SetViews(asTemplate ? DocumentView.Latex : DocumentView.Visual,
                fromWord ? DocumentView.Word : DocumentView.Pdf);
            ApplyLayout(LayoutMode.Split);
            RestoreExternalSource(restored.ExternalSource, saved: !asTemplate);
            if (asTemplate)
            {
                MarkProjectChanged();
            }
            FileStatus.Text = fromWord ? "Plantilla de Word importada."
                : asTemplate ? "Proyecto nuevo creado desde la plantilla." : "Proyecto abierto.";
        }
    }

    private async Task OpenOfficeDocument(string path)
    {
        var text = await Task.Run(() => document.ImportOfficeText(path));
        if (closed)
        {
            return;
        }
        await ShowWorkingDocument(DocumentFileName.TitleFromPath(path), text);
        if (closed)
        {
            return;
        }
        var powerPoint = path.EndsWith(".pptx", StringComparison.OrdinalIgnoreCase);
        SetViews(DocumentView.Latex, powerPoint ? DocumentView.PowerPoint : DocumentView.Word);
        ApplyLayout(LayoutMode.Split);
        MarkProjectChanged();
        FileStatus.Text = powerPoint ? "Presentación de PowerPoint importada." : "Documento de Word importado.";
    }

    private async void OnSaveProject(object sender, RoutedEventArgs args) =>
        await RunFileOperation(() => SaveProjectAsync(choosePath: false));

    private async void OnSaveProjectAs(object sender, RoutedEventArgs args) =>
        await RunFileOperation(() => SaveProjectAsync(choosePath: true));

    private async void OnSaveTemplate(object sender, RoutedEventArgs args) =>
        await RunFileOperation(() => SaveProjectAsync(choosePath: true, asTemplate: true));

    private async void OnSaveShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await RunFileOperation(() => SaveProjectAsync(choosePath: false));
    }

    private async Task<bool> SaveProjectAsync(bool choosePath, bool asTemplate = false)
    {
        if (showExample && !closePrompt)
        {
            FileStatus.Text = "Crea o abre un proyecto para guardarlo.";
            return false;
        }
        if (!externalLatex)
        {
            await ApplyPendingLatexAsync();
        }
        if (closed)
        {
            return false;
        }

        if (!choosePath && !asTemplate && projectPath is null)
        {
            if (!await EnsureProjectLocation())
            {
                return false;
            }
            FileStatus.Text = ProjectSavedMessage;
            return true;
        }

        if (externalLatex && (choosePath || asTemplate))
        {
            var folder = await ChooseProjectFolder(workingTitle);
            if (folder is null) return false;
            await Task.Run(() => document.SaveProject(folder, workingTitle, createWorkspace: true, externalSource: latexDraft, resources: externalResources));
            if (!closed && !asTemplate)
            {
                projectPath = folder;
                savedExternalSource = latexDraft;
                projectChanged = false;
                RememberWorkspace(folder, workingTitle, "Fuente LaTeX completa");
                UpdateProjectStatus();
            }
            FileStatus.Text = asTemplate ? "Plantilla guardada." : ProjectSavedMessage;
            return !closed;
        }

        var path = projectPath;
        if (choosePath || path is null)
        {
            var picker = new FileSavePicker(AppWindow.Id) { SuggestedFileName = SuggestedName(".tsync") };
            picker.FileTypeChoices.Add(asTemplate ? "Plantilla TeXSync" : "Proyecto TeXSync", new List<string> { ".tsync" });
            var selected = await picker.PickSaveFileAsync();
            if (closed || selected is null)
            {
                return false;
            }
            path = selected.Path;
        }
        projectSaving = true;
        UpdateProjectStatus();
        try
        {
            var title = workingTitle;
            await Task.Run(() => document.SaveProject(path, title, externalSource: externalLatex ? latexDraft : null, resources: externalResources));
        }
        finally
        {
            projectSaving = false;
            if (!closed)
            {
                UpdateProjectStatus();
            }
        }
        if (closed)
        {
            return false;
        }
        if (asTemplate)
        {
            FileStatus.Text = "Plantilla guardada.";
            return true;
        }
        projectPath = path;
        savedExternalSource = externalLatex ? latexDraft : null;
        RememberWorkspace(path, workingTitle, externalLatex ? "Fuente LaTeX completa" : document.Render(640).Text);
        projectChanged = false;
        UpdateProjectStatus();
        FileStatus.Text = ProjectSavedMessage;
        AnimateSaveConfirmation();
        return true;
    }

    private string SuggestedName(string extension)
    {
        var title = DocumentFileName.Suggest(workingTitle);
        return title.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
            ? title[..^extension.Length].TrimEnd(' ', '.') : title;
    }

    private void AnimateSaveConfirmation()
    {
        if (!new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
        {
            return;
        }
        var story = new Storyboard();
        foreach (var axis in new[] { "ScaleX", "ScaleY" })
        {
            var pulse = new DoubleAnimation
            {
                From = 1, To = 1.22, AutoReverse = true,
                Duration = new Duration(TimeSpan.FromMilliseconds(120)),
                EnableDependentAnimation = true,
            };
            Storyboard.SetTarget(pulse, SaveScale);
            Storyboard.SetTargetProperty(pulse, axis);
            story.Children.Add(pulse);
        }
        story.Begin();
    }

    private async void OnWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (closeApproved)
        {
            return;
        }
        FinishTitleEdit(commit: true);
        finishPreviewEdit?.Invoke(true);
        args.Cancel = fileOperation || ProjectHasUnsavedChanges;
        if (!args.Cancel || fileOperation || closePrompt)
        {
            return;
        }

        closePrompt = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.RequestedTheme,
                Title = "¿Cerrar TeXSync?",
                Content = latexDraft is null ? "Hay cambios sin guardar en el proyecto."
                    : "Guardar aplicará los cambios del borrador LaTeX antes de cerrar.",
                PrimaryButtonText = "Guardar y cerrar",
                SecondaryButtonText = "Cerrar sin guardar",
                CloseButtonText = "Cancelar",
                DefaultButton = ContentDialogButton.Close,
            };
            var result = await dialog.ShowAsync();
            var canClose = result == ContentDialogResult.Secondary;
            if (result == ContentDialogResult.Primary)
            {
                await RunFileOperation(async () => canClose = await SaveProjectAsync(choosePath: false));
            }
            if (canClose && !closed)
            {
                closeApproved = true;
                Close();
            }
        }
        finally
        {
            closePrompt = false;
        }
    }
}
