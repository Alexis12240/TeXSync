using Avalonia.Controls;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>Lo elegido en Imprimir: la impresora (<c>null</c> = la predeterminada), las copias y las páginas (<c>null</c> = todas).</summary>
internal sealed record PrintChoice(string? Printer, int Copies, IReadOnlyList<int>? Pages);

/// <summary>Cuadro Imprimir: impresora, copias y qué páginas, como el de Word. Devuelve <c>null</c> si se cancela.</summary>
public sealed partial class PrintDialog : Window
{
    private const string DefaultPrinter = "Impresora predeterminada";

    private readonly int _pageCount;
    private readonly int _currentPage;

    public PrintDialog()
        : this([], null, 1, 1)
    {
    }

    /// <param name="currentPage">Página del cursor, desde 1.</param>
    internal PrintDialog(IReadOnlyList<string> printers, string? defaultPrinter, int pageCount, int currentPage)
    {
        InitializeComponent();
        (_pageCount, _currentPage) = (pageCount, Math.Clamp(currentPage, 1, Math.Max(pageCount, 1)));
        var names = printers.Count == 0 ? [DefaultPrinter] : printers.ToList();
        PrinterBox.ItemsSource = names;
        PrinterBox.SelectedIndex = Math.Max(defaultPrinter is null ? 0 : names.IndexOf(defaultPrinter), 0);
        CurrentPage.Content = $"Página actual ({_currentPage})";
        RangeBox.GotFocus += (_, _) => SomePages.IsChecked = true;
        OkButton.Click += (_, _) => Accept();
        CancelButton.Click += (_, _) => Close(null);
    }

    private void Accept()
    {
        IReadOnlyList<int>? pages = null;
        if (CurrentPage.IsChecked == true)
        {
            pages = [_currentPage - 1];
        }
        else if (SomePages.IsChecked == true)
        {
            pages = PdfExport.ParsePages(RangeBox.Text ?? string.Empty, _pageCount);
            ErrorText.IsVisible = pages is null;
            if (pages is null)
            {
                RangeBox.Focus();
                return;
            }
        }

        var printer = PrinterBox.SelectedItem as string;
        Close(new PrintChoice(printer == DefaultPrinter ? null : printer, (int)(CopiesBox.Value ?? 1), pages));
    }
}
