using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using TeXSync.App;
using TeXSync.Fidelity;
using TeXSync.Formats.Html;
using TeXSync.Formats.Latex;
using TeXSync.Formats.Pptx;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Recortar una imagen en la página y conservar el recorte en cada formato.</summary>
public sealed class CropTests
{
    private static readonly byte[] Features = CorpusGenerator.Features();

    public CropTests() => Headless.Start();

    private static ImagePrimitive Picture(DocumentEditor editor, bool floating) => editor.Pages[0].Items.OfType<ImagePrimitive>().First(i => i.Source.Floating is not null == floating);

    /// <summary>El documento de prueba con una de sus imágenes elegida y recortándose.</summary>
    private static (DocumentEditor Editor, Rect Box) Cropping(bool floating = false)
    {
        var editor = new DocumentEditor(Load(Features));
        var box = Picture(editor, floating).Box;
        editor.Press(0, box.Center, extend: false);
        editor.Release();
        editor.ToggleCrop();
        Assert.True(editor.IsCropping);
        return (editor, box);
    }

    private static void Drag(DocumentEditor editor, Point from, Vector by, bool even = false, bool proportional = false)
    {
        editor.Press(0, from, extend: false);
        editor.Drag(0, from + by, even, proportional);
        editor.Release();
    }

    private static Point Middle(Rect box, ImageHandle side) => DocumentEditor.CropHandles(box).Single(h => h.Handle == side).At;

    private static Image Reloaded(DocumentEditor editor, bool floating = false)
    {
        var bytes = Save(editor.Document);
        Assert.Equal(0, SchemaErrors(bytes));
        return Load(bytes).Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Image>().First(i => i.Floating is not null == floating);
    }

    [Fact]
    public void Dragging_an_edge_crops_and_word_keeps_it_until_it_is_removed()
    {
        var (editor, box) = Cropping();
        var original = editor.Document;
        var width = Picture(editor, false).Source.Width;

        Drag(editor, Middle(box, ImageHandle.Right), new Vector(-box.Width / 4, 5));
        var once = editor.Document;
        Drag(editor, Middle(Picture(editor, false).Box, ImageHandle.Top), new Vector(0, box.Height / 2));

        Assert.True(editor.IsCropping);
        Assert.Equal(new ImageCrop(0, 0.5, 0.25, 0), Picture(editor, false).Source.Crop);
        Assert.Equal(new Size(box.Width * 0.75, box.Height / 2), Picture(editor, false).Box.Size);
        var saved = Reloaded(editor);
        Assert.Equal(new ImageCrop(0, 0.5, 0.25, 0), saved.Crop);
        Assert.Equal(width.Points * 0.75, saved.Width.Points, 2);

        // Otro recorte sobre el que ya trae el archivo, y quitarlo.
        var again = new DocumentEditor(Load(Save(editor.Document)));
        again.Press(0, Picture(again, false).Box.Center, extend: false);
        again.ToggleCrop();
        Drag(again, Middle(Picture(again, false).Box, ImageHandle.Right), new Vector(1000, 0));
        Assert.Equal(new ImageCrop(0, 0.5, 0, 0), Reloaded(again).Crop);
        again.ResetCrop();
        Assert.False(again.IsCropped);
        Assert.Equal((null, width), (Reloaded(again).Crop, Reloaded(again).Width));

        editor.Undo();
        Assert.Same(once, editor.Document);
        editor.Undo();
        Assert.Same(original, editor.Document);
    }

    [Fact]
    public void What_is_kept_of_a_floating_image_stays_where_it_was()
    {
        var (editor, box) = Cropping(floating: true);

        Drag(editor, box.TopLeft, new Vector(box.Width / 4, box.Height / 5));

        var kept = Picture(editor, true);
        Assert.Equal(box.Right, kept.Box.Right, 1);
        Assert.Equal(box.Width * 0.75, kept.Box.Width, 1);

        // En alto está alineada con su párrafo, y lo sigue estando.
        Assert.Equal(box.Top, kept.Box.Top, 1);
        Assert.Equal(kept.Source.Floating!.OffsetX, Reloaded(editor, floating: true).Floating!.OffsetX);
    }

    [Fact]
    public void The_image_slides_behind_its_crop_and_the_keys_keep_both_sides_or_the_proportion()
    {
        var (editor, box) = Cropping();

        Drag(editor, Middle(box, ImageHandle.Left), new Vector(box.Width / 4, 0), even: true);
        Assert.Equal(new ImageCrop(0.25, 0, 0.25, 0), Picture(editor, false).Source.Crop);

        // Sin pasar del borde de la imagen, y sin cambiar el hueco.
        var hole = Picture(editor, false).Box;
        Drag(editor, hole.Center, new Vector(1000, 1000));
        Assert.Equal(new ImageCrop(0, 0, 0.5, 0), Picture(editor, false).Source.Crop);
        Assert.Equal(hole.Size, Picture(editor, false).Box.Size);

        Drag(editor, hole.BottomRight, new Vector(-hole.Width / 2, -3), proportional: true);
        Assert.Equal(new Size(hole.Width / 2, hole.Height / 2), Picture(editor, false).Box.Size);

        editor.CropTo(2);
        Assert.Equal(new Size(box.Width, box.Width / 2), Picture(editor, false).Box.Size);
        Assert.True(editor.EndCrop());
        Assert.NotNull(editor.CurrentDrawing);
    }

    [Fact]
    public void A_click_outside_ends_the_crop()
    {
        var (editor, box) = Cropping();
        editor.Press(0, box.BottomRight + new Vector(60, 200), extend: false);
        Assert.False(editor.IsCropping);
        editor.Release();
        editor.Press(0, box.Center, extend: false);
        Assert.False(editor.IsCropping);
    }

    /// <summary>Volteada, lo que se quita por la izquierda es la derecha del archivo; girada, lo que queda no se mueve.</summary>
    [Fact]
    public void A_flipped_or_turned_image_of_a_slide_is_cropped_by_the_side_that_is_seen()
    {
        var document = PptxFile.New("es-ES");
        var resource = Load(Features).Resources;
        var id = resource.Ids.First(i => resource.Find(i)!.ContentType == "image/png");
        var shape = new Shape(Length.FromInches(2), Length.FromInches(2), []) { Picture = id, Line = null, FlipHorizontal = true, Rotation = 90, Floating = Slides.At(Length.FromInches(3), Length.FromInches(2), 9) };
        var anchor = (Paragraph)document.Blocks[0];
        var editor = new DocumentEditor(document with { Resources = resource, Blocks = document.Blocks.SetItem(0, anchor with { Inlines = [Slides.Place(shape)] }) });
        var box = editor.Pages[0].Items.OfType<ShapePrimitive>().Single().Box;
        editor.Press(0, box.Center, extend: false);
        editor.Release();
        editor.ToggleCrop();

        // Con el giro, su lado izquierdo es el de arriba.
        Drag(editor, new Point(box.Center.X, box.Top), new Vector(0, box.Height / 4));

        var cropped = editor.Pages[0].Items.OfType<ShapePrimitive>().Single();
        Assert.Equal(new ImageCrop(0, 0, 0.25, 0), ((PreservedInline)editor.CurrentDrawing!).Shape!.Crop);
        Assert.Equal(box.Bottom, cropped.Bounds.Bottom, 1);
        Assert.Equal(box.Top + (box.Height / 4), cropped.Bounds.Top, 1);
        using var file = new MemoryStream();
        PptxFile.Save(editor.Document, file);
        file.Position = 0;
        var read = PptxFile.Load(file);
        Assert.Equal(new ImageCrop(0, 0, 0.25, 0), read.ObjectsOf(0).Single().Shape.Crop);
    }

    [Fact]
    public void In_latex_only_the_crop_and_the_size_change()
    {
        var folder = Directory.CreateTempSubdirectory("recorte").FullName;
        try
        {
            var features = Load(Features).Resources;
            File.WriteAllBytes(Path.Combine(folder, "foto.png"), features.Ids.Select(i => features.Find(i)!).First(r => r.ContentType == "image/png").Bytes.ToArray());
            var path = Path.Combine(folder, "a.tex");
            var source = "\\documentclass{article}\n\\usepackage{graphicx}\n\\begin{document}\n\\includegraphics[width=100bp, interpolate=true]{foto}\n\\end{document}\n";
            File.WriteAllText(path, source);
            var editor = new DocumentEditor(LatexFile.Load(path));
            editor.Press(0, Picture(editor, false).Box.Center, extend: false);
            editor.CropTo(2);
            LatexFile.Save(editor.Document, path);
            Assert.Matches(@"\\includegraphics\[trim=0 \S+ 0 \S+,clip,width=100bp,height=50bp,interpolate=true\]\{foto\}", File.ReadAllText(path));

            editor.ResetCrop();
            LatexFile.Save(editor.Document, path);
            Assert.Equal(source, File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>HTML no sabe recortar: sin esto, otro programa pegaría la imagen entera y aplastada.</summary>
    [Fact]
    public void Another_program_gets_the_image_already_cropped()
    {
        var (editor, _) = Cropping();
        editor.CropTo(2);
        var html = HtmlClipboard.Write(editor.SelectedClipping()!, windowsHeader: false, Pictures.ToPng, null, Pictures.ToPng);
        var png = Convert.FromBase64String(html.Split("base64,")[1].Split('"')[0]);
        using var pasted = Pictures.Decode(png)!;
        var whole = editor.Document.Resources.Find(((Image)editor.CurrentDrawing!).ResourceId)!;
        using var original = Pictures.Decode(whole.Bytes.ToArray())!;
        Assert.Equal((original.PixelSize.Width, Math.Max(1, (int)Math.Round(original.PixelSize.Height * 0.5))), (pasted.PixelSize.Width, pasted.PixelSize.Height));
    }

    [Fact]
    public void The_ribbon_crops_the_chosen_image_and_escape_ends() => Headless.Run(() =>
    {
        var window = new MainWindow();
        window.Show();
        window.Show(Load(Features), null, "Informe.docx");
        Dispatcher.UIThread.RunJobs();
        Assert.False(window.PictureTab.IsVisible);
        window.Pages.Editor!.Press(0, Picture(window.Pages.Editor, false).Box.Center, extend: false);
        window.Pages.Editor.Release();
        window.Ribbon.SelectedItem = window.PictureTab;
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.CropGroup.IsVisible);
        Assert.False(window.ResetCropButton.IsEnabled);

        window.CropButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Assert.True(window.Pages.IsCropping);
        window.Pages.CropTo(2);
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.CropButton.IsChecked);
        Assert.True(window.ResetCropButton.IsEnabled);

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.False(window.CropButton.IsChecked);
        Assert.NotNull(window.Pages.CurrentDrawing);
        window.Close();
    });
}
