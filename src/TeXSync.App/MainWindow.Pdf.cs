using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>
/// Exportar a PDF e Imprimir, en la pestaña Archivo. Los dos salen de las mismas páginas que se ven: imprimir es
/// mandar ese PDF a la impresora con lo que el sistema ofrece, sin un controlador de impresión propio.
/// </summary>
public sealed partial class MainWindow
{
    private static readonly FilePickerFileType PdfFiles = new("PDF") { Patterns = ["*.pdf"], MimeTypes = ["application/pdf"] };

    private void BuildPdfControls()
    {
        ExportPdfButton.Click += (_, _) => ExportPdf();
        PrintButton.Click += (_, _) => Print();
    }

    private async void ExportPdf()
    {
        if (Pages.Document is not { } document)
        {
            return;
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Exportar a PDF",
            DefaultExtension = "pdf",
            SuggestedFileName = Path.GetFileNameWithoutExtension(_name),
            FileTypeChoices = [PdfFiles],
        });
        if (file is null)
        {
            return;
        }

        try
        {
            await using var stream = await file.OpenWriteAsync();
            var pages = await PdfExport.WriteAsync(document, stream, Path.GetFileNameWithoutExtension(_name));
            Status.Text = $"Exportado a {file.Name}: {pages} {(pages == 1 ? "página" : "páginas")}.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status.Text = $"No se pudo exportar: {FileErrors.Explain(exception, file.TryGetLocalPath())}";
        }
    }

    /// <summary>
    /// Imprimir (Ctrl+P): el cuadro Imprimir elige impresora, copias, páginas, caras y páginas por hoja, con la vista
    /// previa al lado; esas hojas van a un PDF temporal que se manda a la impresora con lo que ofrece el sistema
    /// (<see cref="Printers"/>). A doble cara a mano, primero salen las caras de delante y, tras voltear las hojas, los dorsos.
    /// </summary>
    private async void Print()
    {
        if (Pages.Document is not { } document)
        {
            return;
        }

        var (printers, preferred) = Printers.List();
        var pages = PrintPages.Of(document);
        var dialog = new PrintDialog(printers, preferred, pages, Math.Max(Pages.CaretPage, 1), Printers.CanDuplex);
        if (await dialog.ShowDialog<PrintChoice?>(this) is not { } choice)
        {
            Pages.Focus();
            return;
        }

        var title = Path.GetFileNameWithoutExtension(_name);
        var sheets = pages.Arrange(choice.Pages, choice.PerSheet);
        try
        {
            if (choice.Sides == PrintSides.Manual && sheets.Count > 1)
            {
                var (fronts, backs) = PrintSheet.ManualDuplex(sheets, choice.Copies);
                Status.Text = Printers.Send(await TemporaryPdf(fronts, title, "delante"), choice.Printer, 1);
                if (await AskToTurnSheetsAsync())
                {
                    Status.Text = Printers.Send(await TemporaryPdf(backs, title, "dorso"), choice.Printer, 1);
                }
            }
            else
            {
                Status.Text = Printers.Send(await TemporaryPdf(sheets, title, null), choice.Printer, choice.Copies, choice.Sides == PrintSides.Both);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Win32Exception)
        {
            Status.Text = $"No se pudo imprimir: {exception.Message}";
        }

        Pages.Focus();
    }

    /// <summary>Escribe las hojas en un PDF de la carpeta temporal y devuelve su ruta.</summary>
    private static async Task<string> TemporaryPdf(IReadOnlyList<PrintSheet> sheets, string title, string? part)
    {
        var path = Path.Combine(Path.GetTempPath(), "TeXSync", title + (part is null ? string.Empty : $" ({part})") + ".pdf");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var stream = File.Create(path);
        await PdfExport.WriteAsync(sheets, stream, title);
        return path;
    }

    /// <summary>Pausa de la impresión manual a doble cara: verdadero para imprimir los dorsos.</summary>
    private async Task<bool> AskToTurnSheetsAsync()
    {
        var dialog = new Window
        {
            Title = "Imprimir a doble cara",
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var answer = false;
        Button Choice(string text, bool value, bool isDefault = false, bool isCancel = false)
        {
            var button = new Button { Content = text, MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = isDefault, IsCancel = isCancel };
            button.Click += (_, _) =>
            {
                answer = value;
                dialog.Close();
            };
            return button;
        }

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = "Cuando termine de imprimir la primera cara, saque las hojas, voltéelas y vuelva a ponerlas en la bandeja.", FontSize = 15, MaxWidth = 380, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new TextBlock { Text = "Luego pulse Continuar para imprimir la otra cara.", Opacity = 0.7 },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 8, 0, 0),
                    Children = { Choice("Continuar", true, isDefault: true), Choice("Cancelar", false, isCancel: true) },
                },
            },
        };
        await dialog.ShowDialog(this);
        return answer;
    }
}
