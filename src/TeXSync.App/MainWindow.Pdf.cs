using System.ComponentModel;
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
            Status.Text = $"No se pudo exportar: {exception.Message}";
        }
    }

    /// <summary>
    /// Imprimir (Ctrl+P): el cuadro Imprimir elige impresora, copias y páginas; esas páginas van a un PDF temporal que se
    /// manda a la impresora con lo que ofrece el sistema (<see cref="Printers"/>).
    /// </summary>
    private async void Print()
    {
        if (Pages.Document is not { } document)
        {
            return;
        }

        var (printers, preferred) = Printers.List();
        var dialog = new PrintDialog(printers, preferred, Math.Max(Pages.PageCount, 1), Math.Max(Pages.CaretPage, 1));
        if (await dialog.ShowDialog<PrintChoice?>(this) is not { } choice)
        {
            Pages.Focus();
            return;
        }

        var path = Path.Combine(Path.GetTempPath(), "TeXSync", Path.GetFileNameWithoutExtension(_name) + ".pdf");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using (var stream = File.Create(path))
            {
                await PdfExport.WriteAsync(document, stream, Path.GetFileNameWithoutExtension(_name), choice.Pages);
            }

            Status.Text = Printers.Send(path, choice.Printer, choice.Copies);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Win32Exception)
        {
            Status.Text = $"No se pudo imprimir: {exception.Message}";
        }

        Pages.Focus();
    }
}
