using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace TeXSync.App;

/// <summary>Qué se cuenta a quien hace TeXSync cuando algo falla.</summary>
internal sealed partial class SettingsView
{
    /// <summary>Contar un problema: lo abre la ventana, que sabe qué hay abierto.</summary>
    internal Action? Report { get; set; }

    private void Reports(StackPanel rows)
    {
        var faults = Group(rows, "Cuando algo falla");
        Add(faults, SettingsControls.Row("Reportes anónimos", "Avisan del fallo a quien hace TeXSync para que lo arregle", SettingsControls.Segments([("Preguntar", ReportChoice.Ask), ("Enviar", ReportChoice.Always), ("Nunca", ReportChoice.Never)], Settings.Reports, FaultReports.Answer, "Reportes anónimos")));
        Add(faults, Told("Qué llevan", "La versión de TeXSync y de Windows, la clase de documento (Word, PowerPoint, LaTeX o PDF), el tipo de error y en qué parte del programa ocurrió."));
        Add(faults, Told("Qué no llevan nunca", "Tu nombre, el nombre o la carpeta de tus archivos, lo que escribes ni el mensaje del error."));

        var last = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        Live(last, Fill, h => FaultReports.Changed += h, h => FaultReports.Changed -= h);
        Add(Group(rows, "Lo último que se envió"), last);
        Add(Group(rows, "¿Encontraste un problema?"), SettingsControls.Command("\ue868", "Reportar un problema", null, () => Report?.Invoke()));

        void Fill() => last.Content = FaultReports.LastSent is { } sent
            ? new SelectableTextBlock { Text = sent.Tell(), FontSize = 12.5, TextWrapping = TextWrapping.Wrap }
            : new TextBlock { Classes = { "detail" }, Text = "Nada todavía." };

        static StackPanel Told(string title, string text) => new() { Spacing = 2, Children = { new TextBlock { Text = title, FontSize = 14.5 }, new TextBlock { Classes = { "detail" }, Text = text, TextWrapping = TextWrapping.Wrap } } };
    }
}
