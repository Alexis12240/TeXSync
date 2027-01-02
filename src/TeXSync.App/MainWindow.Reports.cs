using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;

namespace TeXSync.App;

/// <summary>Los reportes de fallos en la ventana: la pregunta de la primera vez y contar un problema.</summary>
public sealed partial class MainWindow
{
    /// <summary>De qué clase es lo que está abierto. Nunca su nombre.</summary>
    internal string FormatInReports => _pdf is not null ? "PDF" : Pages.Document is not { } document ? "ninguno" : DocumentFile.FormatOf(_name, document) switch
    {
        DocumentFile.Latex => "LaTeX",
        DocumentFile.PowerPoint => "PowerPoint",
        _ => "Word",
    };

    /// <summary>Pregunta si los fallos se cuentan, enseñando el que hay. Cerrar sin contestar es «Ahora no»: solo se pregunta de nuevo por un fallo distinto.</summary>
    internal async Task AskAboutReportsAsync()
    {
        if (!FaultReports.MustAsk || OwnedWindows.Count > 0 || FaultReports.Next is not { } report)
        {
            return;
        }

        var text = new SelectableTextBlock { Text = report.Tell(), TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
        AutomationProperties.SetName(text, "Lo que se envía");
        var shown = new Border { CornerRadius = new CornerRadius(8), Width = 400, Child = new ScrollViewer { MaxHeight = 190, Padding = new Thickness(12, 10), Content = text } };
        shown[!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("SoftBrush");
        var answer = await Prompt.ChooseAsync(
            this,
            "Algo falló. ¿Enviar un reporte anónimo a quien hace TeXSync?",
            "Ayuda a arreglarlo. Lleva solo lo que ves aquí: ni tu nombre, ni tus archivos, ni lo que escribes. Si aceptas, los próximos fallos se envían solos; se apaga en Configuración, Reportes.",
            [("Enviar siempre", ReportChoice.Always), ("No enviar", ReportChoice.Never)],
            shown,
            cancel: "Ahora no");
        if (answer is { } choice)
        {
            FaultReports.Answer(choice);
        }
        else
        {
            FaultReports.Postpone();
        }
    }

    internal void ReportProblem()
    {
        SettingsButton.Flyout!.Hide();
        Home.SettingsButton.Flyout!.Hide();
        _ = new ReportDialog(FormatInReports).ShowDialog(this);
    }
}
