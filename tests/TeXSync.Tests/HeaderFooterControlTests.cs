using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TeXSync.App;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Los controles de encabezado, pie y número de página, en la ventana de verdad y sin pantalla.</summary>
public sealed class HeaderFooterControlTests
{
    private static string Thesis => Path.Combine(AppContext.BaseDirectory, "../../../../tests/paginacion/tesis.docx");

    // Sin OpenPath: apuntaría el archivo en los recientes del usuario.
    private static void WithWindow(Action<MainWindow, DocumentView> test) => Headless.Run(() =>
    {
        var window = new MainWindow();
        var pages = Find<DocumentView>(window, "Pages");
        pages.Document = Formats.Docx.DocxFile.Load(Thesis);
        window.Show();
        test(window, pages);
    });

    private static T Find<T>(Window window, string name)
        where T : Control => window.FindControl<T>(name) ?? throw new InvalidOperationException(name);

    private static void Click(Interactive control, RoutedEvent click) => control.RaiseEvent(new RoutedEventArgs(click));

    /// <summary>Abre el menú de un botón y elige una opción por sus títulos.</summary>
    private static MenuItem Option(Window window, string button, params string[] titles)
    {
        var flyout = (MenuFlyout)Find<Button>(window, button).Flyout!;
        flyout.ShowAt(Find<Button>(window, button));
        var item = flyout.Items.OfType<MenuItem>().Single(i => Equals(i.Header, titles[0]));
        foreach (var title in titles.Skip(1))
        {
            item = item.Items.OfType<MenuItem>().Single(i => Equals(i.Header, title));
        }

        flyout.Hide();
        return item;
    }

    private static Paragraph[] Footer(DocumentView pages, int page) => [.. pages.Editor!.Pages[page].Footer.Story!.Blocks.OfType<Paragraph>()];

    [Theory]
    [InlineData("Izquierda", ParagraphAlignment.Left)]
    [InlineData("Centro", ParagraphAlignment.Center)]
    [InlineData("Derecha", ParagraphAlignment.Right)]
    public void Page_number_menu_places_it_left_centre_or_right(string place, ParagraphAlignment alignment) => WithWindow((window, pages) =>
    {
        pages.Document = DocxFileNew();
        Click(Option(window, "PageNumberButton", "Final de página", place), MenuItem.ClickEvent);
        var paragraph = Assert.Single(Footer(pages, 0));
        Assert.Equal(alignment, paragraph.Alignment ?? ParagraphAlignment.Left);
        Assert.Equal("PAGE", Assert.Single(paragraph.Inlines).Field);
        Assert.True(pages.InFooter);
    });

    [Fact]
    public void Link_to_previous_separates_the_section_and_joins_it_again() => WithWindow((window, pages) =>
    {
        pages.Document = DocxFileNew() with
        {
            Blocks = [new Paragraph(null, [new TextRun("uno")]) { Section = new Section(PageSetup.Default, new HeaderSet(Footer: new HeaderFooter([new Paragraph(null, [new TextRun("Pie")])]))) }, new Paragraph(null, [new TextRun("dos")])],
        };
        var editor = pages.Editor!;
        var link = Find<ToggleButton>(window, "LinkToPreviousButton");
        editor.EditHeaderFooter(0, footer: true);
        Assert.False(link.IsEnabled);

        const int page = 1;
        editor.EditHeaderFooter(page, footer: true);
        Assert.True(link.IsEnabled);
        Assert.True(link.IsChecked);
        var shared = editor.Pages[page].Footer.Story;

        Click(link, Button.ClickEvent);
        Assert.False(link.IsChecked);
        Assert.NotSame(shared, editor.Pages[page].Footer.Story);
        editor.Type("Solo aquí ");
        Assert.Contains(editor.Pages, p => ReferenceEquals(p.Footer.Story, shared));
        Assert.StartsWith("Solo aquí", editor.Pages[page].Footer.Story!.Blocks[0].PlainText, StringComparison.Ordinal);

        Click(link, Button.ClickEvent);
        Assert.True(link.IsChecked);
        Assert.Same(shared, editor.Pages[page].Footer.Story);
        Assert.True(editor.InFooter);
        pages.Undo();
        Assert.StartsWith("Solo aquí", editor.Pages[page].Footer.Story!.Blocks[0].PlainText, StringComparison.Ordinal);
    });

    [Fact]
    public void Remove_footer_is_offered_only_when_there_is_one() => WithWindow((window, pages) =>
    {
        pages.Document = DocxFileNew();
        Assert.False(Option(window, "FooterButton", "Quitar pie de página").IsEnabled);
        pages.EditHeaderFooter(footer: true);
        pages.Editor!.Type("Pie");
        var remove = Option(window, "FooterButton", "Quitar pie de página");
        Assert.True(remove.IsEnabled);
        Click(remove, MenuItem.ClickEvent);
        Assert.Null(pages.Editor!.Pages[0].Footer.Story);
        Assert.False(pages.InHeaderFooter);
        pages.Undo();
        Assert.Equal("Pie", Assert.Single(Footer(pages, 0)).PlainText);
    });

    [Fact]
    public void Page_number_format_dialog_starts_from_the_section_and_returns_the_choice() => Headless.Run(() =>
    {
        var owner = new Window();
        owner.Show();
        var dialog = new PageNumberDialog(new PageNumbering(NumberFormat.LowerRoman, 3));
        var result = dialog.ShowDialog<PageNumbering?>(owner);
        Assert.Equal("i, ii, iii, ...", Find<ComboBox>(dialog, "FormatBox").SelectedItem);
        Assert.True(Find<RadioButton>(dialog, "StartButton").IsChecked);
        Assert.Equal(3, Find<NumericUpDown>(dialog, "StartBox").Value);

        Find<ComboBox>(dialog, "FormatBox").SelectedIndex = 3;
        Find<CheckBox>(dialog, "ChapterBox").IsChecked = true;
        Find<ComboBox>(dialog, "LevelBox").SelectedIndex = 1;
        Find<ComboBox>(dialog, "SeparatorBox").SelectedIndex = 1;
        Find<RadioButton>(dialog, "ContinueButton").IsChecked = true;
        Click(Find<Button>(dialog, "OkButton"), Button.ClickEvent);
        Dispatcher.UIThread.RunJobs();
        Assert.True(result.IsCompleted);
        Assert.Equal(new PageNumbering(NumberFormat.UpperLetter, null, 2, ChapterSeparator.Period), result.GetAwaiter().GetResult());
        owner.Close();
    });

    [Fact]
    public void Page_number_format_changes_only_the_section_of_the_cursor() => WithWindow((_, pages) =>
    {
        var editor = pages.Editor!;
        var before = editor.Pages.Select(p => p.Number).ToArray();
        editor.EditHeaderFooter(2, footer: true);
        var section = editor.Pages[2].Section;
        pages.SetPageNumbering(new PageNumbering(NumberFormat.UpperLetter, 3));
        Assert.True(editor.InFooter);
        Assert.Equal("C", editor.Pages.First(p => p.Section == section).Number);
        Assert.Equal(before[1], editor.Pages[1].Number);
        pages.Undo();
        Assert.Equal(before, editor.Pages.Select(p => p.Number));
    });

    private static Document DocxFileNew() => Formats.Docx.DocxFile.New(PageSetup.Default, "es-MX");
}
