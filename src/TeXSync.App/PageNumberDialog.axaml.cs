using Avalonia.Controls;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>Cuadro Formato de los números de página, como el de Word: formato, capítulo y primer número de la sección.</summary>
public sealed partial class PageNumberDialog : Window
{
    /// <summary>Los formatos que ofrece, en el orden de Word.</summary>
    private static readonly NumberFormat[] Formats =
    [
        NumberFormat.Arabic, NumberFormat.Dashed, NumberFormat.LowerLetter, NumberFormat.UpperLetter, NumberFormat.LowerRoman, NumberFormat.UpperRoman,
    ];

    private static readonly ChapterSeparator[] Separators = Enum.GetValues<ChapterSeparator>();

    public PageNumberDialog()
        : this(PageNumbering.Default)
    {
    }

    internal PageNumberDialog(PageNumbering numbering)
    {
        InitializeComponent();

        // Uno que el cuadro no ofrece (01, 02...) se añade para no perderlo al aceptar.
        NumberFormat[] formats = Formats.Contains(numbering.Format) ? Formats : [.. Formats, numbering.Format];
        FormatBox.Show(formats.Select(f => (string.Join(", ", Enumerable.Range(1, 3).Select(n => ListCounter.Format(f, n))), Sketches.PageNumber(ListCounter.Format(f, 1)))));
        FormatBox.SelectedIndex = Array.IndexOf(formats, numbering.Format);
        ChapterBox.IsCheckedChanged += (_, _) => ChapterFields.IsEnabled = ChapterBox.IsChecked == true;
        ChapterBox.IsChecked = numbering.ChapterLevel is not null;
        ChapterFields.IsEnabled = numbering.ChapterLevel is not null;
        LevelBox.ItemsSource = Enumerable.Range(1, 9).Select(level => $"Título {level}").ToList();
        LevelBox.SelectedIndex = (numbering.ChapterLevel ?? 1) - 1;
        SeparatorBox.ItemsSource = new[] { "-   (guion)", ".   (punto)", ":   (dos puntos)", "\u2014   (guion largo)", "\u2013   (guion corto)" };
        SeparatorBox.SelectedIndex = Array.IndexOf(Separators, numbering.Separator);
        StartButton.IsChecked = numbering.Start is not null;
        ContinueButton.IsChecked = numbering.Start is null;
        StartBox.Value = numbering.Start ?? 1;

        // Escribir un número elige Iniciar en, como en Word.
        StartBox.ValueChanged += (_, _) => StartButton.IsChecked = true;
        OkButton.Click += (_, _) => Close(Choice(formats));
        CancelButton.Click += (_, _) => Close(null);
        foreach (var box in new[] { LevelBox, SeparatorBox })
        {
            box.SelectionChanged += (_, _) => ShowSample();
        }

        FormatBox.SelectionChanged += (_, _) => ShowSample();
        ChapterBox.IsCheckedChanged += (_, _) => ShowSample();
        StartButton.IsCheckedChanged += (_, _) => ShowSample();
        StartBox.ValueChanged += (_, _) => ShowSample();
        ShowSample();

        void ShowSample()
        {
            // El capítulo se enseña con un 2: con un 1 no se sabría cuál de los dos números es.
            var choice = Choice(formats);
            var chapter = choice.ChapterLevel is null ? string.Empty : "2" + ((string)SeparatorBox.SelectedItem!)[0];
            Sample.Text = "Las primeras páginas: " + string.Join(", ", Enumerable.Range(choice.Start ?? 1, 4).Select(n => chapter + ListCounter.Format(choice.Format, n)))
                + (choice.Start is null ? "... o las que sigan a la sección anterior" : "...");
        }
    }

    private PageNumbering Choice(NumberFormat[] formats) => new(
        formats[Math.Max(FormatBox.SelectedIndex, 0)],
        StartButton.IsChecked == true ? (int)(StartBox.Value ?? 1) : null,
        ChapterBox.IsChecked == true ? LevelBox.SelectedIndex + 1 : null,
        Separators[Math.Max(SeparatorBox.SelectedIndex, 0)]);
}
