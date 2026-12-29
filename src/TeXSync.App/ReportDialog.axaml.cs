using Avalonia.Controls;

namespace TeXSync.App;

/// <summary>Contar un problema con palabras propias: se ve lo que sale mientras se escribe.</summary>
public sealed partial class ReportDialog : Window
{
    private readonly string _format;

    public ReportDialog()
        : this("ninguno")
    {
    }

    internal ReportDialog(string format)
    {
        _format = format;
        InitializeComponent();
        WrittenBox.MaxLength = FaultReport.MaxText;
        WrittenBox.TextChanged += (_, _) => Preview();
        CancelButton.Click += (_, _) => Close();
        OkButton.Click += (_, _) => _ = SendAsync();
        Opened += (_, _) => WrittenBox.Focus();
        Preview();
    }

    private FaultReport Report => FaultReport.Written(WrittenBox.Text ?? string.Empty, _format);

    private void Preview()
    {
        var report = Report;
        Sent.Text = report.Tell();
        OkButton.IsEnabled = report.IsWritten;
    }

    private async Task SendAsync()
    {
        (WrittenBox.IsEnabled, OkButton.IsEnabled) = (false, false);
        OkButton.Content = "Enviando…";
        var sent = await FaultReports.SendAsync(Report);
        Outcome.Text = sent ? "Enviado. Gracias por contarlo." : "No se pudo enviar ahora. Quedó guardado y saldrá la próxima vez que abras TeXSync.";
        (Outcome.IsVisible, OkButton.IsVisible) = (true, false);
        CancelButton.Content = "Cerrar";
        CancelButton.Focus();
    }
}
