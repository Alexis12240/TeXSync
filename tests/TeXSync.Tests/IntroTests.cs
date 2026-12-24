using Avalonia.Headless;
using Avalonia.Input;
using TeXSync.App;

namespace TeXSync.Tests;

/// <summary>La animación al abrir la app: se salta, se apaga y no se pone delante de un documento.</summary>
public sealed class IntroTests
{
    [Theory]
    [InlineData(IntroLength.Full, true)]
    [InlineData(IntroLength.Short, true)]
    [InlineData(IntroLength.None, false)]
    internal void It_plays_as_configured_and_a_key_skips_it(IntroLength length, bool plays) => Headless.Run(() =>
    {
        var window = Open(length, null);
        window.Show();
        Assert.Equal((plays, !plays), (window.Home.Intro.IsVisible, window.Home.Body.IsVisible));

        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.False(window.Home.Intro.IsVisible);
        window.Close();
    });

    [Fact]
    public void A_file_opened_with_the_app_goes_straight_to_the_document() => Headless.Run(() =>
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("texsync-").FullName, "nota.tex");
        File.WriteAllText(path, "\\documentclass{article}\n\\begin{document}\nHola\n\\end{document}\n");

        var window = Open(IntroLength.Full, path);
        window.Show();
        Assert.Equal((true, false, false), (window.Main.IsVisible, window.Home.IsVisible, window.Home.Intro.IsVisible));
        window.Close();
    });

    /// <summary>Como al arrancar: todo se prepara antes de que la ventana se vea.</summary>
    private static MainWindow Open(IntroLength length, string? path)
    {
        var before = Settings.Intro;
        Settings.Intro = length;
        var window = new MainWindow();
        window.ShowHome();
        if (path is not null)
        {
            window.OpenFile(path);
        }

        window.PlayIntro();
        Settings.Intro = before;
        return window;
    }
}
