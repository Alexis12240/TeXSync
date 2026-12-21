using System.ComponentModel;
using System.Diagnostics;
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
    /// Imprimir (Ctrl+P): el documento va a un PDF temporal que se manda a imprimir. En Windows lo imprime el
    /// programa de PDF del sistema y, si no sabe imprimir sin abrirse, se abre para imprimirlo desde él; en macOS y
    /// Linux va a la impresora predeterminada con <c>lp</c>.
    /// </summary>
    private async void Print()
    {
        if (Pages.Document is not { } document)
        {
            return;
        }

        var path = Path.Combine(Path.GetTempPath(), "TeXSync", Path.GetFileNameWithoutExtension(_name) + ".pdf");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using (var stream = File.Create(path))
            {
                await PdfExport.WriteAsync(document, stream, Path.GetFileNameWithoutExtension(_name));
            }

            Status.Text = SendToPrinter(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Win32Exception)
        {
            Status.Text = $"No se pudo imprimir: {exception.Message}";
        }
    }

    private static string SendToPrinter(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            using var lp = Process.Start(new ProcessStartInfo("lp", [path]) { UseShellExecute = false });
            return "Enviado a la impresora predeterminada.";
        }

        try
        {
            using var print = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "print" });
            return "Enviado a la impresora predeterminada.";
        }
        catch (Win32Exception)
        {
            // El programa de PDF no imprime sin abrirse (Edge, por ejemplo): se abre y se imprime desde él.
            using var open = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return "Abierto en el visor de PDF para imprimirlo.";
        }
    }
}
