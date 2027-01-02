using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using TeXSync.App;
using TeXSync.Formats.Docx;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>El buscador de órdenes: encuentra los botones de la cinta por su nombre y hace lo mismo que pulsarlos.</summary>
public sealed class CommandFinderTests
{
    private static void With(Action<MainWindow, CommandFinder> test, double width = 1280) => Headless.Run(() =>
    {
        var window = new MainWindow { Width = width, Height = 800 };
        window.Show();
        window.Show(DocxFile.New(PageSetup.ForRegion("MX"), "es-MX") with { Blocks = [new Paragraph(null, [new TextRun("Hola")])] }, null, "Prueba.docx");
        Dispatcher.UIThread.RunJobs();
        window.KeyPress(Key.P, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.P, null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.CommandSearch.IsVisible);
        test(window, window.CommandSearch);
        window.CloseWithoutAsking();
    });

    [Theory]
    [InlineData("negrita", "Negrita")]
    [InlineData("leyenda", "Insertar leyenda")]
    [InlineData("nota pie", "Nota al pie")]
    [InlineData("margenes", "Márgenes")]
    [InlineData("guardar como", "Guardar como")]
    [InlineData("apariencia", "Apariencia")]
    public void It_finds_by_name_without_accents(string typed, string first) => With((_, finder) =>
    {
        finder.Text = typed;
        Assert.Equal(first, finder.Found[0].Name, StringComparer.Ordinal);
    });

    [Theory]
    [InlineData(1280)]
    [InlineData(720)]
    public void Every_command_says_its_name_and_its_place(double width) => With((_, finder) =>
    {
        finder.Text = "insertar";
        Assert.Contains(finder.Found, c => c.Name == "Tabla" && c.Place.StartsWith("Insertar", StringComparison.Ordinal));
        finder.Text = string.Empty;
        Assert.All(finder.Found, c => Assert.False(string.IsNullOrWhiteSpace(c.Name) || string.IsNullOrWhiteSpace(c.Place) || c.Name.Any(l => l is >= '\ue000' and <= '\uf8ff'), $"«{c.Name}» en {c.Place}"));
    }, width);

    [Fact]
    public void Enter_does_it_and_the_keyboard_returns_to_the_text() => With((window, finder) =>
    {
        window.Pages.SelectAll();
        finder.Text = "negrita";
        Assert.Equal("Ctrl+B", finder.Found[0].Keys);
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(finder.IsVisible);
        Assert.All(((Paragraph)window.Pages.Document!.Blocks[0]).Inlines.OfType<TextRun>(), r => Assert.True(r.Format.Bold));
        Assert.True(window.Pages.IsKeyboardFocusWithin);
    });

    [Fact]
    public void A_command_with_a_menu_opens_it_in_its_tab() => With((window, finder) =>
    {
        finder.Text = "margenes";
        finder.Choose();
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.FindControl<TabItem>("LayoutTab")!.IsSelected);
        Assert.True(window.FindControl<Button>("MarginsButton")!.Flyout!.IsOpen);
        window.FindControl<Button>("MarginsButton")!.Flyout!.Hide();
    });

    [Fact]
    public void Escape_leaves_everything_as_it_was() => With((window, finder) =>
    {
        finder.Text = "xqwz";
        Assert.Empty(finder.Found);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.False(finder.IsVisible);
        Assert.Equal("Hola", window.Pages.Document!.Blocks[0].PlainText);
    });
}
