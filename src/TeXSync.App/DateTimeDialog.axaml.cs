using System.Globalization;
using Avalonia.Controls;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>Lo elegido en el cuadro Fecha y hora: la imagen de formato de Word y si va como campo.</summary>
internal sealed record DateChoice(string Picture, bool Field);

/// <summary>Cuadro Fecha y hora, como el de Word: la fecha de hoy en cada formato y si se pone al día sola.</summary>
public sealed partial class DateTimeDialog : Window
{
    /// <summary>Último formato elegido, para la próxima vez.</summary>
    private static int s_last;

    public DateTimeDialog()
    {
        InitializeComponent();
        var now = DateTime.Now;
        Formats.ItemsSource = DateFormats.Pictures.Select(p => DateFormats.Format(now, p, CultureInfo.CurrentCulture)).ToList();
        Formats.SelectedIndex = s_last;
        Formats.DoubleTapped += (_, _) => Accept();
        OkButton.Click += (_, _) => Accept();
        CancelButton.Click += (_, _) => Close(null);
        Opened += (_, _) => Formats.Focus();

        void Accept()
        {
            s_last = Math.Max(Formats.SelectedIndex, 0);
            Close(new DateChoice(DateFormats.Pictures[s_last], Automatic.IsChecked == true));
        }
    }
}
