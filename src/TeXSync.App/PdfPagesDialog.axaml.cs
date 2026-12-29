using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using TeXSync.Model;
using TeXSync.Rendering;
using Border = Avalonia.Controls.Border;
using Image = Avalonia.Controls.Image;

namespace TeXSync.App;

/// <summary>Las páginas de un PDF que van en el documento.</summary>
/// <param name="Pages">Sus números, desde 1.</param>
/// <param name="Source">De dónde salen, para la leyenda; <c>null</c> si no la llevan.</param>
internal sealed record PdfPagesChoice(IReadOnlyList<int> Pages, PictureFrame Frame, string? Source)
{
    /// <summary>La leyenda de una página: con su número si el PDF tiene varias.</summary>
    public string? CaptionOf(int page, int count) => Source is null ? null : count == 1 ? Source : string.Create(CultureInfo.CurrentCulture, $"{Source}, página {page}");
}

/// <summary>Cuadro Insertar páginas de un PDF: cuáles, con qué marco y con qué leyenda, viendo cómo queda.</summary>
public sealed partial class PdfPagesDialog : Window
{
    private const double SheetWidth = 104;

    private readonly PdfSheets _sheets = null!;
    private bool _syncing;

    /// <summary>La página que se enseña en grande: la última que se eligió.</summary>
    private int _shown = 1;

    public PdfPagesDialog() => InitializeComponent();

    internal PdfPagesDialog(PdfSheets sheets, string name)
        : this()
    {
        _sheets = sheets;
        AutomationProperties.SetName(PageList, "Páginas del PDF");
        AutomationProperties.SetName(RangeBox, "Páginas que se insertan");
        AutomationProperties.SetName(SourceBox, "De dónde sale");
        PageList.ItemTemplate = new FuncDataTemplate<int>((page, _) => page < 1 ? null : Thumbnail(page));
        PageList.ItemsSource = Enumerable.Range(1, sheets.Count).ToList();
        PageList.SelectedIndex = 0;
        RangeBox.Text = "1";
        RangeDetail.Text = sheets.Count == 1 ? "El PDF tiene una página." : $"Del 1 al {sheets.Count}, por ejemplo 1-3, 5. También con un clic en cada una.";
        RangeBox.IsEnabled = sheets.Count > 1;
        SourceBox.Text = $"Tomado de {name}";
        FrameBox.Show(PictureFrame.All.Select(f => (f.Name, Sketches.Frame(f))));
        FrameBox.SelectedIndex = 0;

        PageList.SelectionChanged += (_, e) =>
        {
            if (_syncing)
            {
                return;
            }

            _shown = e.AddedItems.OfType<int>().LastOrDefault(PageList.SelectedItems!.OfType<int>().DefaultIfEmpty(_shown).Min());
            _syncing = true;
            RangeBox.Text = Ranges(PageList.SelectedItems!.OfType<int>().Order());
            _syncing = false;
            ShowSample();
        };
        RangeBox.TextChanged += (_, _) =>
        {
            if (_syncing || Asked() is not { Count: > 0 } pages)
            {
                Check();
                return;
            }

            _syncing = true;
            PageList.Selection.BeginBatchUpdate();
            PageList.Selection.Clear();
            foreach (var page in pages)
            {
                PageList.Selection.Select(page - 1);
            }

            PageList.Selection.EndBatchUpdate();
            _syncing = false;
            _shown = pages[0];
            PageList.ScrollIntoView(_shown - 1);
            ShowSample();
        };
        FrameBox.SelectionChanged += (_, _) => ShowSample();
        CaptionBox.IsCheckedChanged += (_, _) => ShowSample();
        SourceBox.TextChanged += (_, _) => ShowSample();
        SampleHost.SizeChanged += (_, _) => Fit();
        OkButton.Click += (_, _) => Close(Choice());
        CancelButton.Click += (_, _) => Close(null);
        ShowSample();
    }

    /// <summary>Las páginas escritas; <c>null</c> si no se entienden.</summary>
    private List<int>? Asked() => PdfExport.ParsePages(RangeBox.Text ?? string.Empty, _sheets.Count)?.Select(p => p + 1).Distinct().Order().ToList();

    private PdfPagesChoice? Choice() => Asked() is { Count: > 0 } pages
        ? new PdfPagesChoice(pages, PictureFrame.All[Math.Max(FrameBox.SelectedIndex, 0)], CaptionBox.IsChecked == true && !string.IsNullOrWhiteSpace(SourceBox.Text) ? SourceBox.Text.Trim() : null) : null;

    private void Check()
    {
        var pages = Asked()?.Count ?? 0;
        OkButton.IsEnabled = pages > 0;
        OkButton.Content = pages > 1 ? $"Insertar {pages} páginas" : "Insertar";
    }

    /// <summary>1, 2, 3 y 5 se escriben 1-3, 5.</summary>
    internal static string Ranges(IEnumerable<int> pages)
    {
        var runs = new List<(int From, int To)>();
        foreach (var page in pages)
        {
            if (runs.Count > 0 && runs[^1].To == page - 1)
            {
                runs[^1] = (runs[^1].From, page);
            }
            else
            {
                runs.Add((page, page));
            }
        }

        return string.Join(", ", runs.Select(r => r.From == r.To ? $"{r.From}" : $"{r.From}-{r.To}"));
    }

    private int _drawn;

    private async void ShowSample()
    {
        Check();
        var frame = PictureFrame.All[Math.Max(FrameBox.SelectedIndex, 0)];
        Sample.BorderThickness = new Thickness(frame.Line is null ? 0 : Math.Max(frame.Width, 1));
        Sample.BorderBrush = frame.Line is { } line ? new SolidColorBrush(Color.Parse("#" + line)) : null;
        Sample.BoxShadow = frame.HasShadow ? new BoxShadows(new BoxShadow { OffsetX = 3, OffsetY = 3, Blur = 9, Color = Color.FromArgb(0x60, 0, 0, 0) }) : default;
        SourceBox.IsEnabled = CaptionBox.IsChecked == true;
        SampleCaption.Text = (Choice() ?? new PdfPagesChoice([_shown], frame, null)).CaptionOf(_shown, _sheets.Count) ?? string.Empty;
        if (_drawn != _shown)
        {
            _drawn = _shown;
            var page = _shown;
            Fit();
            var picture = await Task.Run(() => _sheets.Draw(page, 1000));
            if (page == _drawn)
            {
                SamplePicture.Source = picture;
            }
        }
    }

    private void Fit()
    {
        var size = _sheets.SizeOf(_shown);
        var scale = Math.Max(Math.Min((SampleHost.Bounds.Width - 12) / size.Width, (SampleHost.Bounds.Height - 12) / size.Height), 0.05);
        (SamplePicture.Width, SamplePicture.Height) = (size.Width * scale, size.Height * scale);
    }

    private StackPanel Thumbnail(int page)
    {
        var size = _sheets.SizeOf(page);
        var picture = new Image { Width = SheetWidth, Height = SheetWidth * size.Height / size.Width, Stretch = Stretch.Fill };
        Draw();
        var item = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new Border { Background = Brushes.White, BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Center, Child = picture },
                new TextBlock { Text = page.ToString(CultureInfo.CurrentCulture), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center },
            },
        };
        AutomationProperties.SetName(item, $"Página {page}");
        return item;

        async void Draw() => picture.Source = await Task.Run(() => _sheets.Draw(page, 300));
    }
}
