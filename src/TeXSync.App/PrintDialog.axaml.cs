using Avalonia.Controls;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>Cómo se imprime en el papel: por una cara, a doble cara en la impresora o a doble cara volteando las hojas a mano.</summary>
internal enum PrintSides
{
    One,
    Both,
    Manual,
}

/// <summary>
/// Lo elegido en Imprimir: la impresora (<c>null</c> = la predeterminada), las copias, las páginas (<c>null</c> = todas),
/// las caras y las páginas por hoja.
/// </summary>
internal sealed record PrintChoice(string? Printer, int Copies, IReadOnlyList<int>? Pages, PrintSides Sides = PrintSides.One, int PerSheet = 1);

/// <summary>
/// Cuadro Imprimir: impresora, copias, qué páginas, caras y páginas por hoja, con la vista previa de cada hoja al lado,
/// como el de Word. Devuelve <c>null</c> si se cancela.
/// </summary>
public sealed partial class PrintDialog : Window
{
    private const string DefaultPrinter = "Impresora predeterminada";

    private readonly PrintPages? _pages;
    private readonly int _currentPage;
    private readonly Func<string?, bool> _canDuplex;
    private IReadOnlyList<PrintSheet> _sheets = [];
    private int _sheet;

    public PrintDialog()
        : this([], null, null, 1, _ => false)
    {
    }

    /// <param name="currentPage">Página del cursor, desde 1.</param>
    /// <param name="canDuplex">Si una impresora (<c>null</c> = la predeterminada) imprime por las dos caras. Puede tardar, si es de red.</param>
    internal PrintDialog(IReadOnlyList<string> printers, string? defaultPrinter, PrintPages? pages, int currentPage, Func<string?, bool> canDuplex)
    {
        InitializeComponent();
        (_pages, _canDuplex) = (pages, canDuplex);
        _currentPage = Math.Clamp(currentPage, 1, Math.Max(PageCount, 1));
        var names = printers.Count == 0 ? [DefaultPrinter] : printers.ToList();
        PrinterBox.ItemsSource = names;
        PrinterBox.SelectedIndex = Math.Max(defaultPrinter is null ? 0 : names.IndexOf(defaultPrinter), 0);
        CurrentPage.Content = $"Página actual ({_currentPage})";

        ShowSides(false);
        PrinterBox.SelectionChanged += (_, _) => AskForSides();
        AskForSides();
        PerSheetBox.Show(PrintSheet.PerSheetChoices.Select(n => (n.ToString(System.Globalization.CultureInfo.CurrentCulture), Sketches.PerSheet(n))));
        PerSheetBox.SelectedIndex = 0;

        RangeBox.GotFocus += (_, _) => SomePages.IsChecked = true;
        RangeBox.TextChanged += (_, _) => Refresh();
        AllPages.IsCheckedChanged += (_, _) => Refresh();
        CurrentPage.IsCheckedChanged += (_, _) => Refresh();
        SomePages.IsCheckedChanged += (_, _) => Refresh();
        PerSheetBox.SelectionChanged += (_, _) => Refresh();
        PreviousSheet.Click += (_, _) => Show(_sheet - 1);
        NextSheet.Click += (_, _) => Show(_sheet + 1);
        OkButton.Click += (_, _) => Accept();
        CancelButton.Click += (_, _) => Close(null);
        Refresh();
    }

    /// <summary>La impresora elegida; <c>null</c> = la predeterminada.</summary>
    private string? Printer => PrinterBox.SelectedItem as string is { } name && name != DefaultPrinter ? name : null;

    /// <summary>Pregunta a la impresora elegida si imprime por las dos caras, sin parar la ventana mientras contesta.</summary>
    private async void AskForSides()
    {
        var printer = Printer;
        var both = await Task.Run(() => _canDuplex(printer));
        if (printer == Printer)
        {
            ShowSides(both);
        }
    }

    private void ShowSides(bool both)
    {
        var chosen = SidesBox.Tag is List<(string Text, PrintSides Value)> before ? before[Math.Max(SidesBox.SelectedIndex, 0)].Value : PrintSides.One;
        var sides = new List<(string Text, PrintSides Value)> { ("Imprimir a una cara", PrintSides.One) };
        if (both)
        {
            sides.Add(("Imprimir a doble cara", PrintSides.Both));
        }

        sides.Add(("Imprimir manualmente a doble cara", PrintSides.Manual));
        SidesBox.Tag = sides;
        SidesBox.ItemsSource = sides.Select(s => s.Text).ToList();
        SidesBox.SelectedIndex = Math.Max(sides.FindIndex(s => s.Value == chosen), 0);
    }

    private int PageCount => _pages?.Count ?? 1;

    private int PerSheet => PrintSheet.PerSheetChoices[Math.Max(PerSheetBox.SelectedIndex, 0)];

    /// <summary>Las páginas elegidas (índices desde 0; <c>null</c> = todas), o <c>false</c> si el intervalo no se entiende.</summary>
    private (bool Valid, IReadOnlyList<int>? Pages) Chosen()
    {
        if (CurrentPage.IsChecked == true)
        {
            return (true, [_currentPage - 1]);
        }

        if (SomePages.IsChecked == true)
        {
            var pages = PdfExport.ParsePages(RangeBox.Text ?? string.Empty, PageCount);
            return (pages is not null, pages);
        }

        return (true, null);
    }

    /// <summary>Vuelve a disponer las hojas con lo elegido y muestra la primera (o la del cursor, si sigue).</summary>
    private void Refresh()
    {
        if (_pages is null)
        {
            return;
        }

        var (valid, pages) = Chosen();
        _sheets = valid ? _pages.Arrange(pages, PerSheet) : [];
        var keep = _sheets.Select((s, i) => (s, i)).FirstOrDefault(x => x.s.Numbers.Contains(_currentPage)).i;
        Show(keep);
    }

    private void Show(int index)
    {
        _sheet = Math.Clamp(index, 0, Math.Max(_sheets.Count - 1, 0));
        Preview.Sheet = _sheets.Count > 0 ? _sheets[_sheet] : null;
        SheetText.Text = _sheets.Count > 0 ? $"Hoja {_sheet + 1} de {_sheets.Count}" : "Sin páginas";
        PreviousSheet.IsEnabled = _sheet > 0;
        NextSheet.IsEnabled = _sheet < _sheets.Count - 1;
    }

    private void Accept()
    {
        var (valid, pages) = Chosen();
        ErrorText.IsVisible = !valid;
        if (!valid)
        {
            RangeBox.Focus();
            return;
        }

        var sides = ((List<(string Text, PrintSides Value)>)SidesBox.Tag!)[Math.Max(SidesBox.SelectedIndex, 0)].Value;
        Close(new PrintChoice(Printer, (int)(CopiesBox.Value ?? 1), pages, sides, PerSheet));
    }
}
