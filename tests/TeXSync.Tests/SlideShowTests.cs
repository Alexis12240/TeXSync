using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TeXSync.App;
using TeXSync.Formats.Pptx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Presentar a pantalla completa, diapositivas ocultas y la página que dice la barra de estado.</summary>
public sealed class SlideShowTests
{
    private static Document Slides(int count, params int[] hidden)
    {
        var document = PptxFile.New("es-ES");
        for (var i = 1; i < count; i++)
        {
            document = document.AddSlide(0, document.SlideLayouts[1]);
        }

        return hidden.Aggregate(document, (d, i) => d.HideSlide(i, hidden: true));
    }

    private static byte[] Save(Document document)
    {
        using var stream = new MemoryStream();
        PptxFile.Save(document, stream);
        return stream.ToArray();
    }

    private static MainWindow Open(Document document)
    {
        var window = new MainWindow { Width = 1000, Height = 700 };
        window.Show();
        window.Show(document, null, "a.pptx");
        Settle(window);
        return window;
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public void A_hidden_slide_survives_saving_and_only_its_attribute_changes()
    {
        Headless.Start();
        var first = Save(Slides(3));
        var hidden = PptxFile.Load(new MemoryStream(first)).HideSlide(1, hidden: true);
        var saved = PptxFile.Load(new MemoryStream(Save(hidden)));
        Assert.Equal([false, true, false], Enumerable.Range(0, 3).Select(saved.IsHidden));

        // Al mostrarla de nuevo, el archivo de antes.
        var shown = PptxFile.Load(new MemoryStream(Save(saved.HideSlide(1, hidden: false))));
        Assert.Equal([false, false, false], Enumerable.Range(0, 3).Select(shown.IsHidden));
        Assert.Equal(OfficeFileTests.Text(first, "ppt/slides/slide1.xml"), OfficeFileTests.Text(Save(shown), "ppt/slides/slide1.xml"));
    }

    /// <summary>Una presentación con número, fecha y pie en cada diapositiva, que empieza en 5, y notas en la primera.</summary>
    private static byte[] WithFooters()
    {
        var package = new MemoryStream();
        package.Write(Save(Slides(3)));
        using (var zip = new ZipArchive(package, ZipArchiveMode.Update, leaveOpen: true))
        {
            const string shapes = """
                <p:sp><p:nvSpPr><p:cNvPr id="90" name="Fecha"/><p:cNvSpPr/><p:nvPr><p:ph type="dt" sz="half" idx="10"/></p:nvPr></p:nvSpPr><p:spPr/><p:txBody><a:bodyPr/><a:p><a:fld id="{11111111-1111-4111-8111-111111111111}" type="datetime1"><a:rPr lang="es-ES"/><a:t>01/02/2020</a:t></a:fld></a:p></p:txBody></p:sp><p:sp><p:nvSpPr><p:cNvPr id="91" name="Pie"/><p:cNvSpPr/><p:nvPr><p:ph type="ftr" sz="quarter" idx="11"/></p:nvPr></p:nvSpPr><p:spPr/><p:txBody><a:bodyPr/><a:p><a:r><a:rPr lang="es-ES"/><a:t>Mi pie</a:t></a:r></a:p></p:txBody></p:sp><p:sp><p:nvSpPr><p:cNvPr id="92" name="Número"/><p:cNvSpPr/><p:nvPr><p:ph type="sldNum" sz="quarter" idx="12"/></p:nvPr></p:nvSpPr><p:spPr/><p:txBody><a:bodyPr/><a:p><a:fld id="{22222222-2222-4222-8222-222222222222}" type="slidenum"><a:rPr lang="es-ES"/><a:t>‹Nº›</a:t></a:fld></a:p></p:txBody></p:sp></p:spTree>
                """;
            foreach (var slide in zip.Entries.Where(e => e.FullName.StartsWith("ppt/slides/slide", StringComparison.Ordinal)).Select(e => e.FullName).ToList())
            {
                OfficeFileTests.Change(zip, slide, x => x.Replace("</p:spTree>", shapes.Trim(), StringComparison.Ordinal));
            }

            OfficeFileTests.Change(zip, "ppt/presentation.xml", x => x.Replace("<p:presentation ", "<p:presentation firstSlideNum=\"5\" ", StringComparison.Ordinal));
            OfficeFileTests.Change(zip, "ppt/slides/_rels/slide1.xml.rels", x => x.Replace("</Relationships>",
                "<Relationship Id=\"rIdN\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/notesSlide\" Target=\"../notesSlides/notesSlide1.xml\"/></Relationships>", StringComparison.Ordinal));
            using var notes = new StreamWriter(zip.CreateEntry("ppt/notesSlides/notesSlide1.xml").Open());
            notes.Write("<notas/>");
        }

        return package.ToArray();
    }

    private static string Foot(Document document, int slide) => string.Join('|', document.ObjectsOf(slide).Where(o => o.Shape.Role == SlideRole.Footer).Select(o => string.Concat(o.Shape.Blocks.Select(b => b.PlainText))));

    [Fact]
    public void Dates_footers_and_numbers_show_and_follow_the_order_of_the_slides()
    {
        Headless.Start();
        var document = PptxFile.Load(new MemoryStream(WithFooters()));
        Assert.Equal(["01/02/2020|Mi pie|5", "01/02/2020|Mi pie|6", "01/02/2020|Mi pie|7"], Enumerable.Range(0, 3).Select(i => Foot(document, i)));

        var moved = document.MoveSlide(2, 0);
        Assert.Equal(["5", "6", "7"], Enumerable.Range(0, 3).Select(i => Foot(moved, i).Split('|')[2]));
        var saved = Save(moved);
        Assert.Equal(["5", "6", "7"], Enumerable.Range(0, 3).Select(i => Foot(PptxFile.Load(new MemoryStream(saved)), i).Split('|')[2]));
        Assert.Contains("type=\"datetime1\"", OfficeFileTests.Text(saved, "ppt/slides/slide1.xml"), StringComparison.Ordinal);

        // Las notas del orador no se tocan, y siguen con su diapositiva.
        Assert.Equal("<notas/>", OfficeFileTests.Text(saved, "ppt/notesSlides/notesSlide1.xml"));
        Assert.Contains("notesSlide1.xml", OfficeFileTests.Text(saved, "ppt/slides/_rels/slide1.xml.rels"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_show_goes_forward_and_back_skips_hidden_slides_and_ends() => Headless.Run(() =>
    {
        var window = Open(Slides(4, 1));
        var show = window.Present(fromStart: true)!;
        Settle(show);
        var ended = false;
        show.Closed += (_, _) => ended = true;
        void Press(PhysicalKey key) => show.KeyPressQwerty(key, RawInputModifiers.None);

        show.Slides.Focus(); // Settle deja pasar otras pruebas del hilo de interfaz, que pueden llevarse el foco.
        Assert.Equal(WindowState.FullScreen, show.WindowState);
        Assert.Equal(0, show.Slides.Page);
        Press(PhysicalKey.ArrowRight);
        Assert.Equal(2, show.Slides.Page);
        Press(PhysicalKey.ArrowLeft);
        Assert.Equal(0, show.Slides.Page);
        Press(PhysicalKey.Space);
        show.MouseDown(new Point(50, 50), MouseButton.Left);
        Assert.Equal(3, show.Slides.Page);
        Press(PhysicalKey.Space);
        Assert.True(show.Slides.AtEnd);
        Assert.False(ended);
        Press(PhysicalKey.Space);
        Assert.True(ended);

        // El cursor queda en la última que se vio.
        Assert.Equal(4, window.Pages.CaretPage);
        window.Close();
    });

    [Fact]
    public void The_show_starts_at_the_current_slide_and_Esc_leaves_it() => Headless.Run(() =>
    {
        var window = Open(Slides(3));
        window.Pages.GoToSlide(1);
        Settle(window);
        window.Pages.Focus(); // Settle deja pasar otras pruebas del hilo de interfaz, que pueden llevarse el foco.
        window.KeyPressQwerty(PhysicalKey.F5, RawInputModifiers.Shift);
        var show = Assert.IsType<SlideShowWindow>(Assert.Single(window.OwnedWindows));
        Settle(show);
        Assert.Equal(1, show.Slides.Page);
        show.Slides.Focus();
        show.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.Empty(window.OwnedWindows);
        window.Close();
    });

    [Fact]
    public void An_article_is_not_presented() => Headless.Run(() =>
    {
        var window = new MainWindow();
        window.Show();
        window.New();
        Assert.Null(window.Present(fromStart: true));
        window.Close();
    });

    [Fact]
    public void The_status_bar_follows_the_scroll_and_returns_to_the_caret() => Headless.Run(() =>
    {
        var window = Open(Slides(5, 3));
        Assert.StartsWith("Diapositiva 1 de 5", window.Status.Text, StringComparison.Ordinal);
        var scroll = window.Pages.GetVisualDescendants().OfType<ScrollViewer>().First();
        scroll.Offset = new Vector(0, scroll.Extent.Height / 5 * 3);
        Settle(window);
        Assert.StartsWith("Diapositiva 4 de 5 (oculta)", window.Status.Text, StringComparison.Ordinal);
        Assert.Equal(1, window.Pages.CaretPage);

        window.Pages.GoToSlide(1);
        Settle(window);
        Assert.StartsWith("Diapositiva 2 de 5", window.Status.Text, StringComparison.Ordinal);
        window.Close();
    });
}
