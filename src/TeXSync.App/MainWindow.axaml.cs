using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using TeXSync.Formats.Docx;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>
/// Ventana mínima: abre un .docx, lo muestra y edita como páginas desde el modelo y lo guarda sin pérdidas.
/// La interfaz completa (cinta, temas, íconos Material) se construye en el paso 2.
/// </summary>
public sealed partial class MainWindow : Window
{
    private static readonly FilePickerFileType WordFiles = new("Documento de Word") { Patterns = ["*.docx"] };

    private string _name = string.Empty;

    public MainWindow()
    {
        InitializeComponent();
        OpenButton.Click += OnOpen;
        SaveButton.Click += OnSave;
        Pages.DocumentChanged += (_, _) => ShowStatus();
    }

    private async void OnOpen(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Abrir documento de Word",
            FileTypeFilter = [WordFiles],
        });
        if (files.Count == 0)
        {
            return;
        }

        try
        {
            await using var stream = await files[0].OpenReadAsync();
            Show(DocxFile.Load(stream), files[0].Name);
        }
        catch (Exception exception) when (exception is InvalidDataException or System.Xml.XmlException or IOException)
        {
            Status.Text = $"No se pudo abrir: {exception.Message}";
        }
    }

    /// <summary>Abre un archivo pasado al iniciar (por ejemplo, con "Abrir con" desde el explorador).</summary>
    public void OpenPath(string path)
    {
        try
        {
            Show(DocxFile.Load(path), Path.GetFileName(path));
        }
        catch (Exception exception) when (exception is InvalidDataException or System.Xml.XmlException or IOException)
        {
            Status.Text = $"No se pudo abrir: {exception.Message}";
        }
    }

    private async void OnSave(object? sender, RoutedEventArgs e)
    {
        if (Pages.Document is not { } document)
        {
            return;
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Guardar como",
            DefaultExtension = "docx",
            FileTypeChoices = [WordFiles],
        });
        if (file is null)
        {
            return;
        }

        await using var stream = await file.OpenWriteAsync();
        DocxFile.Save(document, stream);
        Status.Text = $"Guardado: {file.Name}";
    }

    private void Show(Document document, string name)
    {
        _name = name;
        Pages.Document = document;
        SaveButton.IsEnabled = true;
        ShowStatus();
        Pages.Focus();
    }

    private void ShowStatus()
    {
        var edited = Pages.CanUndo ? " · modificado" : string.Empty;
        Status.Text = $"{_name}: {Pages.PageCount} páginas{edited}.";
    }
}
