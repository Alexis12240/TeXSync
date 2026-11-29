using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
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

    private bool ProjectHasUnsavedChanges => projectChanged || latexDraft is not null;

    private void MarkProjectChanged()
    {
        if (FileStatus.Text == ProjectSavedMessage)
        {
            FileStatus.Text = "";
        }
        projectChanged = true;
        UpdateProjectStatus();
    }

    private void UpdateProjectStatus()
    {
        SaveStatus.Text = showExample ? "Ejemplo de tesis"
            : ProjectHasUnsavedChanges ? "Cambios sin guardar"
            : projectPath is not null ? "Guardado local" : "En esta sesión";
        StatusDot.Fill = showExample || !ProjectHasUnsavedChanges && projectPath is not null
            ? Brush(15, 118, 110)
            : ProjectHasUnsavedChanges ? Brush(180, 83, 9) : muted;
        ProjectFileName.Text = projectPath is { } path
            ? $"Archivo: {DocumentFileName.DisplayName(path)}" : "Sin archivo de proyecto";
        ToolTipService.SetToolTip(HeaderStatus, showExample ? null : ProjectFileName.Text);
    }

    private void OnRenameTitle(object sender, RoutedEventArgs args)
    {
        DocumentTitle.Focus(FocusState.Programmatic);
        DocumentTitle.SelectAll();
    }

    private async void OnOpenProject(object sender, RoutedEventArgs args) =>
        await RunFileOperation(() => OpenProjectAsync(asTemplate: false));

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
        var selected = await picker.PickSingleFileAsync();
        if (closed || selected is null ||
            !await ConfirmReplace(asTemplate ? "¿Crear desde plantilla?" : "¿Abrir otro proyecto?", "Continuar"))
        {
            return;
        }
        var path = selected.Path;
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
            if (asTemplate)
            {
                MarkProjectChanged();
            }
            FileStatus.Text = fromWord ? "Se importó el texto de Word en un proyecto nuevo."
                : asTemplate ? "Proyecto nuevo creado desde la plantilla." : "Proyecto abierto.";
        }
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
        if (latexDraft is not null)
        {
            FileStatus.Text = "Aplica o descarta el borrador LaTeX antes de guardar.";
            return false;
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
        var title = workingTitle;
        await Task.Run(() => document.SaveProject(path, title));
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
        projectChanged = false;
        UpdateProjectStatus();
        FileStatus.Text = ProjectSavedMessage;
        return true;
    }

    private string SuggestedName(string extension)
    {
        var title = DocumentFileName.Suggest(workingTitle);
        return title.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
            ? title[..^extension.Length].TrimEnd(' ', '.') : title;
    }

    private async void OnWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (closeApproved)
        {
            return;
        }
        args.Cancel = fileOperation || editingPreview || ProjectHasUnsavedChanges;
        if (!args.Cancel || fileOperation || editingPreview || closePrompt)
        {
            return;
        }

        closePrompt = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                Title = "¿Cerrar TeXSync?",
                Content = latexDraft is null ? "Hay cambios sin guardar en el proyecto."
                    : "Hay un borrador LaTeX sin aplicar. Puedes volver al editor para aplicarlo.",
                PrimaryButtonText = latexDraft is null ? "Guardar y cerrar" : "",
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
