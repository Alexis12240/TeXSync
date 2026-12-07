using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using TeXSync.Formats.Docx;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>
/// Ventana mínima del paso 1: abre un .docx, lo muestra desde el modelo y lo guarda sin pérdidas.
/// La interfaz completa (cinta, temas, íconos Material) se construye en el paso 2.
/// </summary>
public sealed partial class MainWindow : Window
{
    private static readonly FilePickerFileType WordFiles = new("Documento de Word") { Patterns = ["*.docx"] };

    private Document? _document;

    public MainWindow()
    {
        InitializeComponent();
        OpenButton.Click += OnOpen;
        SaveButton.Click += OnSave;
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
            _document = DocxFile.Load(stream);
            Render(_document);
            SaveButton.IsEnabled = true;
            Status.Text = $"{files[0].Name}: {_document.Blocks.Length} bloques.";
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
            _document = DocxFile.Load(path);
            Render(_document);
            SaveButton.IsEnabled = true;
            Status.Text = $"{Path.GetFileName(path)}: {_document.Blocks.Length} bloques.";
        }
        catch (Exception exception) when (exception is InvalidDataException or System.Xml.XmlException or IOException)
        {
            Status.Text = $"No se pudo abrir: {exception.Message}";
        }
    }

    private async void OnSave(object? sender, RoutedEventArgs e)
    {
        if (_document is null)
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
        DocxFile.Save(_document, stream);
        Status.Text = $"Guardado: {file.Name}";
    }

    private void Render(Document document)
    {
        Page.Children.Clear();
        foreach (var block in document.Blocks)
        {
            Page.Children.Add(block switch
            {
                Paragraph paragraph => RenderParagraph(paragraph),
                _ => new TextBlock { Text = block.PlainText, Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap },
            });
        }
    }

    private static TextBlock RenderParagraph(Paragraph paragraph)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Black, FontSize = 15 };
        if (paragraph.StyleId is { } style && (style.StartsWith("Heading", StringComparison.Ordinal) || style == "Title"))
        {
            text.FontSize = style == "Title" ? 30 : 22;
            text.FontWeight = FontWeight.SemiBold;
        }

        foreach (var inline in paragraph.Inlines)
        {
            var run = new Run(inline.PlainText);
            if (inline is TextRun { Format: var format })
            {
                run.FontWeight = format.Bold ? FontWeight.Bold : run.FontWeight;
                run.FontStyle = format.Italic ? FontStyle.Italic : FontStyle.Normal;
                run.TextDecorations = format.Underline ? TextDecorations.Underline : null;
            }
            else
            {
                run.Foreground = Brushes.SteelBlue;
            }

            text.Inlines!.Add(run);
        }

        return text;
    }
}
