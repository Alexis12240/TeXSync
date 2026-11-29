using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using TeXSync.Interop;
using Windows.Foundation;

namespace TeXSync.App;

public sealed partial class MainWindow : Window
{
    private readonly DocumentSession document = new();
    private bool closed;
    private readonly CanvasTextFormat textFormat = new()
    {
        FontFamily = "Georgia",
        FontSize = 18,
        WordWrapping = CanvasWordWrapping.Wrap,
    };

    public MainWindow()
    {
        InitializeComponent();
        Closed += OnClosed;
    }

    private void OnTextChanged(object sender, TextChangedEventArgs args)
    {
        document.SetText(((TextBox)sender).Text);
        Preview?.Invalidate();
    }

    private void OnDrawPreview(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (sender.ActualWidth <= 0 || sender.ActualHeight <= 0)
        {
            return;
        }

        var frame = document.Render((float)sender.ActualWidth);
        var bounds = new Rect(frame.X, frame.Y, frame.Width, Math.Max(0, sender.ActualHeight - frame.Y));
        args.DrawingSession.DrawText(frame.Text, bounds, Colors.Black, textFormat);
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
                Editor.Text = text;
                FileStatus.Text = "Texto abierto. El formato y las imágenes quedan en el archivo original.";
            }
        });
    }

    private async void OnExportOffice(object sender, RoutedEventArgs args)
    {
        await RunFileOperation(async () =>
        {
            var picker = new FileSavePicker(AppWindow.Id) { SuggestedFileName = "Documento TeXSync" };
            picker.FileTypeChoices.Add("Documento de Word", new List<string> { ".docx" });
            picker.FileTypeChoices.Add("Presentación de PowerPoint", new List<string> { ".pptx" });
            var selected = await picker.PickSaveFileAsync();
            if (closed || selected is null)
            {
                return;
            }

            var path = selected.Path;
            await Task.Run(() => document.SaveOfficeText(path));
            if (!closed)
            {
                FileStatus.Text = "Texto exportado.";
            }
        });
    }

    private async Task<bool> ConfirmReplace()
    {
        if (Editor.Text.Length == 0)
        {
            return true;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = Editor.XamlRoot,
            Title = "¿Reemplazar el texto actual?",
            Content = "El texto del archivo elegido ocupará el editor.",
            PrimaryButtonText = "Abrir",
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary && !closed;
    }

    private async Task RunFileOperation(Func<Task> operation)
    {
        OpenOffice.IsEnabled = false;
        ExportOffice.IsEnabled = false;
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
            if (!closed)
            {
                Editor.IsReadOnly = false;
                OpenOffice.IsEnabled = true;
                ExportOffice.IsEnabled = true;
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
