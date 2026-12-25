using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using TeXSync.Rendering;

namespace TeXSync.Tests;

public sealed class SheetRowsTests
{
    [Fact]
    public void Sheets_share_a_row_only_when_a_whole_one_is_seen_and_there_is_room()
    {
        var view = new Size(1200, 800);
        Assert.Equal(1, Of(500).Columns); // Se está leyendo: cabe otra al lado, pero no entera.
        Assert.Equal(3, Of(300).Columns);
        Assert.Equal(1, new SheetRows([.. Enumerable.Repeat(new Size(300, 424), 7)], new Size(600, 800), 24).Columns);

        var rows = Of(300);
        Assert.Equal((0, 5), rows.Between(0, 800));
        Assert.Equal(rows.Place(3, 1200).Y, rows.Place(5, 1200).Y);
        Assert.Equal(rows.Place(0, 1200).X, rows.Place(6, 1200).X); // La última fila empieza donde las demás.
        Assert.Equal(4, rows.Nearest(new Point(600, 700), 1200));

        SheetRows Of(double width) => new([.. Enumerable.Repeat(new Size(width, width * Math.Sqrt(2)), 7)], view, 24);
    }

    [Fact]
    public void Zooming_out_fills_the_window_and_keeps_the_page_under_the_pointer() => Headless.Run(() =>
    {
        var text = string.Join("\n\n", Enumerable.Range(0, 60).Select(i => $"\\section{{Parte {i}}}\nTexto.\\newpage"));
        var view = new DocumentView { Document = TeXSync.Formats.Latex.LatexFile.Load(System.Text.Encoding.UTF8.GetBytes($"\\documentclass{{article}}\n\\begin{{document}}\n{text}\n\\end{{document}}\n")) };
        var window = new Window { Width = 1000, Height = 700, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.True(view.PageCount >= 60);
        Assert.Equal(1, view.Rows.Columns);

        // La barra se arrastra con el ratón, y no se selecciona nada por el camino.
        window.MouseDown(new Point(992, 20), MouseButton.Left);
        window.MouseMove(new Point(992, 300), RawInputModifiers.LeftMouseButton);
        window.MouseUp(new Point(992, 300), MouseButton.Left);
        Assert.True(view.ShownPage > 10, $"{view.ShownPage}");
        Assert.False(view.HasSelection);

        view.ShowBlock(40);
        Dispatcher.UIThread.RunJobs();
        var page = view.ShownPage;
        for (var i = 0; i < 9; i++)
        {
            window.MouseWheel(new Point(500, 100), new Vector(0, -1), RawInputModifiers.Control);
        }

        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0.1, view.Zoom, 3);
        Assert.True(view.Rows.Columns > 5);
        var seen = view.Rows.Place(page - 1, 1000);
        Assert.True(view.Viewport.Intersects(seen), $"{seen} {view.Viewport}");
        window.Close();
    });
}
