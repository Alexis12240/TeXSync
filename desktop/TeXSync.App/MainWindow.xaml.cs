using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using TeXSync.Interop;

namespace TeXSync.App;

public sealed partial class MainWindow : Window
{
    private readonly DocumentSession document = new();
    private bool closed;
    private bool fileOperation;

    public MainWindow()
    {
        InitializeComponent();
        AppWindow.SetIcon(AppContext.BaseDirectory + "Assets\\TeXSync.ico");
        Mode.SelectedItem = SplitMode;
        PreviewKind.SelectedIndex = 0;
        Closed += OnClosed;
    }

    private void OnTextChanged(object sender, TextChangedEventArgs args)
    {
        var text = ((TextBox)sender).Text;
        document.SetText(text);
        if (WordCount is not null)
        {
            var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
            WordCount.Text = words == 1 ? "1 palabra" : $"{words:N0} palabras";
        }
        RefreshLatexView();
        Preview?.Invalidate();
    }

    private async void OnOpenOffice(object sender, RoutedEventArgs args)
    {
        await RunFileOperation(async () =>
        {
            var picker = new FileOpenPicker(AppWindow.Id);
            picker.FileTypeFilter.Add(".docx");
            picker.FileTypeFilter.Add(".pptx");
            var selected = await picker.PickSingleFileAsync();
            if (closed || selected is null || !await ConfirmReplace())
            {
                return;
            }

            var path = selected.Path;
            var text = await Task.Run(() => document.ImportOfficeText(path));
            if (!closed)
            {
                requestedPage = 0;
                Editor.Text = text;
                DocumentTitle.Text = selected.Path.Split('\\', '/')[^1];
                RefreshLatexView();
                await RefreshAcademicList();
                FileStatus.Text = "Texto abierto. El formato y las imágenes quedan en el archivo original.";
            }
        });
    }

    private async void OnExportOffice(object sender, RoutedEventArgs args)
    {
        await RunFileOperation(async () =>
        {
            var picker = new FileSavePicker(AppWindow.Id) { SuggestedFileName = "Documento TeXSync" };
            if (AcademicContent.Items.Count == 0)
            {
                picker.FileTypeChoices.Add("Documento de Word", new List<string> { ".docx" });
                picker.FileTypeChoices.Add("Presentación de PowerPoint", new List<string> { ".pptx" });
                picker.FileTypeChoices.Add("Documento PDF", new List<string> { ".pdf" });
            }
            picker.FileTypeChoices.Add("Proyecto LaTeX", new List<string> { ".zip" });
            var selected = await picker.PickSaveFileAsync();
            if (closed || selected is null)
            {
                return;
            }

            var path = selected.Path;
            await Task.Run(() => document.SaveDocument(path));
            if (!closed)
            {
                FileStatus.Text = "Documento exportado.";
            }
        });
    }

    private async Task<bool> ConfirmReplace()
    {
        if (Editor.Text.Length == 0 && AcademicContent.Items.Count == 0)
        {
            return true;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = Editor.XamlRoot,
            Title = "¿Reemplazar el documento actual?",
            Content = "El texto del archivo elegido reemplazará el contenido del editor.",
            PrimaryButtonText = "Abrir",
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary && !closed;
    }

    private async Task RunFileOperation(Func<Task> operation)
    {
        if (fileOperation || editingPreview)
        {
            return;
        }
        fileOperation = true;
        OpenOffice.IsEnabled = false;
        ExportOffice.IsEnabled = false;
        InsertContent.IsEnabled = false;
        AcademicContent.IsEnabled = false;
        Editor.IsReadOnly = true;
        try
        {
            await operation();
        }
        catch (Exception error)
        {
            if (!closed)
            {
                FileStatus.Text = error.Message;
            }
        }
        finally
        {
            fileOperation = false;
            if (!closed)
            {
                Editor.IsReadOnly = false;
                OpenOffice.IsEnabled = true;
                ExportOffice.IsEnabled = true;
                InsertContent.IsEnabled = true;
                AcademicContent.IsEnabled = true;
                Preview.Invalidate();
            }
        }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        closed = true;
        Preview.RemoveFromVisualTree();
        textFormat.Dispose();
        document.Dispose();
    }
}
