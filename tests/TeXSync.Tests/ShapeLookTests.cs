using System.Collections.Immutable;
using System.Text;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Rtf;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Giro, degradados, rellenos de imagen y contornos libres de las formas: en Word, en RTF, al dibujarlas y al editarlas.</summary>
public sealed class ShapeLookTests
{
    public ShapeLookTests() => Headless.Start();

    private static readonly ShapePath Heart = new(
    [
        new(PathCommand.Move, 0.5, 1), new(PathCommand.Curve, 0.5, 0.25, 0, 0.6, 0.1, 0), new(PathCommand.Curve, 0.5, 1, 0.9, 0, 1, 0.6), new(PathCommand.Close),
    ]);

    private static FloatingPlacement At(double x, double y) =>
        new(AnchorFrame.Page, Length.FromInches(x), PositionAlignment.None, AnchorFrame.Page, Length.FromInches(y), PositionAlignment.None, TextWrap.InFrontOfText);

    private static Shape Box(double x, double y) => new(Length.FromInches(2), Length.FromInches(1), []) { Floating = At(x, y) };

    /// <summary>Documento nuevo con estas formas, cada una en su párrafo.</summary>
    private static Document With(Func<string, IEnumerable<Inline>> shapes)
    {
        var document = DocxFile.New(PageSetup.ForRegion("US"), "en-US");
        var (resources, id) = document.Resources.Add(new Resource("image/png", Checker()), "png");
        return document with { Resources = resources, Blocks = [new Paragraph(null, [.. shapes(id)])] };
    }

    private static PreservedInline Drawing(Shape shape) => new("r:drawing", string.Empty) { Shape = shape };

    private static IEnumerable<Inline> Everything(string image) =>
    [
        Drawing(Box(1, 1) with { Rotation = 30, Fill = "FF0000", Gradient = new([new(0, "FF0000"), new(0.5, "00FF00"), new(1, "0000FF")], 90) }),
        Drawing(Box(4, 1) with { Rotation = 90, Fill = "FFFFFF", Gradient = new([new(0, "FFFFFF"), new(1, "000000")], Radial: true) }),
        Drawing(Box(1, 4) with { FillPicture = image }),
        Drawing(Box(4, 4) with { FillPicture = image, FillTiled = true }),
        Drawing(Box(1, 6) with { Paths = [Heart], Fill = "C00000", Line = "000000" }),
    ];

    private static Shape[] Shapes(IEnumerable<Block> blocks) =>
        [.. blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<PreservedInline>().Select(i => i.Shape).OfType<Shape>()];

    /// <summary>Imagen de 32 × 32 (a 96 ppp) con un color en cada cuarto: rojo y azul arriba, verde y blanco abajo.</summary>
    private static byte[] Checker()
    {
        byte[] Row(byte[] left, byte[] right) => [.. Enumerable.Repeat(left, 16).SelectMany(c => c), .. Enumerable.Repeat(right, 16).SelectMany(c => c)];
        var lower = Enumerable.Repeat(Row([0, 255, 0], [255, 255, 255]), 16).SelectMany(r => r);
        var upper = Enumerable.Repeat(Row([0, 0, 255], [255, 0, 0]), 16).SelectMany(r => r);
        byte[] bmp = [.. "BM"u8, .. Ints(54 + (32 * 96), 0, 54, 40, 32, 32, 1 | (24 << 16), 0, 32 * 96, 3780, 3780, 0, 0), .. lower, .. upper];
        return Pictures.ToPng(new Resource("image/bmp", bmp))!;

        static byte[] Ints(params int[] values) => [.. values.SelectMany(BitConverter.GetBytes)];
    }

    private static void AssertSame(Shape[] expected, Shape[] actual, ResourceSet from, ResourceSet to)
    {
        Assert.Equal(expected.Length, actual.Length);
        foreach (var (one, other) in expected.Zip(actual))
        {
            Assert.Equal((one.Width, one.Height, one.Rotation), (other.Width, other.Height, Math.Round(other.Rotation, 2)));
            Assert.Equal((one.Floating!.OffsetX, one.Floating.OffsetY), (other.Floating!.OffsetX, other.Floating.OffsetY));
            Assert.Equal((one.Gradient?.Angle, one.Gradient?.Radial), (other.Gradient is { } g ? Math.Round(g.Angle, 2) : null, other.Gradient?.Radial));
            Assert.Equal(one.Gradient?.Stops.Select(s => (Math.Round(s.Offset, 2), s.Color)), other.Gradient?.Stops.Select(s => (Math.Round(s.Offset, 2), s.Color)));
            Assert.Equal(one.FillPicture is null, other.FillPicture is null);
            Assert.Equal(one.FillTiled, other.FillTiled);
            if (one.FillPicture is { } picture)
            {
                Assert.Equal(from.Find(picture)!.Bytes.ToArray(), to.Find(other.FillPicture!)!.Bytes.ToArray());
            }

            Assert.Equal(one.Paths.Select(Text), other.Paths.Select(Text));
        }

        static string Text(ShapePath path) =>
            string.Join(' ', path.Steps.Select(s => FormattableString.Invariant($"{s.Command} {s.X:0.00} {s.Y:0.00} {s.X1:0.00} {s.Y1:0.00} {s.X2:0.00} {s.Y2:0.00}"))) + path.Filled + path.Stroked;
    }

    /// <summary>Una foto girada un cuarto de vuelta ocupa en su línea lo que se ve: el ancho por el alto.</summary>
    [Theory]
    [InlineData(90, 60)]
    [InlineData(270, 60)]
    [InlineData(180, 200)]
    public void A_turned_picture_in_line_takes_the_room_it_shows(double rotation, double height)
    {
        var (wide, tall) = (Length.FromPoints(60), Length.FromPoints(200));
        var image = new Image("foto", wide, tall) { Frame = new Shape(wide, tall, []) { Line = null, Fill = null, Rotation = rotation } };
        var page = PageLayout.Paginate(Document.Empty with { Blocks = [new Paragraph(null, [image]), new Paragraph(null, [new TextRun("Pie")])] })[0];
        var picture = Assert.Single(page.Items.OfType<ImagePrimitive>()).Box;

        Assert.Equal(page.Content.Y + Units.FromPoints(height / 2), picture.Center.Y, 1.0);
        Assert.Equal(Units.FromPoints(60), picture.Width, 0.5);
        Assert.InRange(page.Items.OfType<TextPrimitive>().Last().Origin.Y - page.Content.Y, Units.FromPoints(height) - 1, Units.FromPoints(height) + 40);
    }

    [Fact]
    public void Looks_are_saved_to_word_and_copied_as_rtf()
    {
        var document = With(Everything);
        var expected = Shapes(document.Blocks);

        var package = Packages.Save(document);
        Assert.Empty(Packages.SchemaErrorList(package));
        var saved = Packages.Load(package);
        AssertSame(expected, Shapes(saved.Blocks), document.Resources, saved.Resources);

        // De un .docx a otro: las imágenes de relleno van con sus formas.
        var clipping = new Clipping(saved.Blocks) { Styles = saved.Styles, Resources = saved.Resources };
        var target = DocxFile.New(PageSetup.ForRegion("US"), "en-US");
        package = Packages.Save(target.Paste(target.Start()!.Value, clipping).Document);
        Assert.Empty(Packages.SchemaErrorList(package));
        var pasted = Packages.Load(package);
        AssertSame(expected, Shapes(pasted.Blocks), document.Resources, pasted.Resources);

        var rtf = RtfClipboard.Read(Encoding.Latin1.GetBytes(RtfClipboard.Write(clipping)))!;
        AssertSame(expected, Shapes(rtf.Blocks), document.Resources, rtf.Resources);
    }

    [Fact]
    public void Floating_and_cropped_pictures_of_any_format_are_copied_as_rtf()
    {
        byte[] bmp = [.. "BM"u8, .. new[] { 58, 0, 54, 40, 1, 1, 1 | (24 << 16), 0, 4, 2835, 2835, 0, 0 }.SelectMany(BitConverter.GetBytes), 1, 2, 3, 0];
        var (resources, id) = ResourceSet.Empty.Add(new Resource("image/bmp", bmp), "bmp");
        var crop = new ImageCrop(0.25, 0, 0.1, 0.5);
        var clipping = new Clipping(
            [new Paragraph(null, [new Image(id, Length.FromInches(2), Length.FromInches(1), At(1, 2), crop), new Image(id, Length.FromInches(1), Length.FromInches(1), null, crop)])])
            { Resources = resources };

        var back = RtfClipboard.Read(Encoding.Latin1.GetBytes(RtfClipboard.Write(clipping, Pictures.ToPng)))!;
        var images = Assert.Single(back.Blocks.OfType<Paragraph>()).Inlines.OfType<Image>().ToArray();
        Assert.Equal(2, images.Length);
        Assert.Equal((Length.FromInches(2), Length.FromInches(1), TextWrap.InFrontOfText), (images[0].Width, images[0].Height, images[0].Floating!.Wrap));
        Assert.Equal((Length.FromInches(1), Length.FromInches(2)), (images[0].Floating!.OffsetX, images[0].Floating!.OffsetY));
        Assert.Null(images[1].Floating);
        Assert.Equal((1d, 1d), (Math.Round(images[1].Width.Inches, 2), Math.Round(images[1].Height.Inches, 2)));
        Assert.All(images, i =>
        {
            Assert.Equal("image/png", back.Resources.Find(i.ResourceId)!.ContentType);
            Assert.Equal((0.25, 0d, 0.1, 0.5), (Math.Round(i.Crop!.Value.Left, 2), Math.Round(i.Crop.Value.Top, 2), Math.Round(i.Crop.Value.Right, 2), Math.Round(i.Crop.Value.Bottom, 2)));
        });
    }

    [Fact]
    public void Looks_are_drawn()
    {
        Headless.Run(() =>
        {
            var page = PageLayout.Paginate(With(Everything))[0];
            using var bitmap = new RenderTargetBitmap(new PixelSize(816, 1056), new Vector(96, 96));
            using (var context = bitmap.CreateDrawingContext())
            {
                context.FillRectangle(Brushes.White, new Rect(page.Size));
                foreach (var item in page.Items)
                {
                    item.Draw(context);
                }
            }

            // Degradado de arriba abajo, girado 30°: su centro es verde y el borde de arriba se inclina hacia la derecha.
            Assert.Equal((0, 255, 0), Near(bitmap, 192, 144));
            Assert.Equal((255, 0, 0), Near(bitmap, 192 + 22, 144 - 38));
            Assert.Equal((255, 255, 255), Pixel(bitmap, 100, 188)); // Esquina de la caja que el giro deja vacía.

            // Girada 90°, ocupa de alto lo que medía de ancho.
            Assert.NotEqual((255, 255, 255), Pixel(bitmap, 480, 144 - 80));
            Assert.Equal((255, 255, 255), Pixel(bitmap, 480 - 80, 144));

            // Imagen estirada: un color en cada cuarto. Repetida: el mismo dibujo muchas veces.
            Assert.Equal((255, 0, 0), Near(bitmap, 100, 388));
            Assert.Equal((0, 0, 255), Near(bitmap, 284, 388));
            Assert.Equal((0, 255, 0), Near(bitmap, 100, 476));
            Assert.Equal([(255, 0, 0), (0, 0, 255), (0, 255, 0), (255, 255, 255)], new[] { (392, 392), (408, 392), (392, 408), (408, 408) }.Select(p => Near(bitmap, p.Item1, p.Item2)));
            Assert.Equal([(255, 0, 0), (0, 0, 255), (0, 255, 0), (255, 255, 255)], new[] { (488, 456), (504, 456), (488, 472), (504, 472) }.Select(p => Near(bitmap, p.Item1, p.Item2)));

            // El corazón no llena las esquinas de su caja.
            Assert.Equal((192, 0, 0), Pixel(bitmap, 192, 630));
            Assert.Equal((255, 255, 255), Pixel(bitmap, 98, 668));
        });
    }

    /// <summary>
    /// Las vistas previas de los recientes se maquetan en otro hilo y las dibuja el de la ventana: nada de la página puede ser
    /// solo del hilo que la hizo. Con una forma con contorno, TeXSync se cerraba al arrancar.
    /// </summary>
    [Fact]
    public void A_page_laid_out_in_another_thread_can_be_drawn_in_the_window()
    {
        Shape Lined(double x) => Box(x, 1) with { Line = "000000", LineWidth = 3 };
        Dictionary<string, Func<string, IEnumerable<Inline>>> looks = new()
        {
            ["contorno"] = _ => [Drawing(Lined(1))],
            ["rayas"] = _ => [Drawing(Lined(1) with { Dash = LineDash.DashDot, RoundJoin = true })],
            ["línea compuesta"] = _ => [Drawing(Lined(1) with { LineBands = [0.4, 0.2, 0.4] })],
            ["línea en degradado"] = _ => [Drawing(Lined(1) with { LineGradient = new([new(0, "FF0000"), new(1, "0000FF")], 90) })],
            ["puntas"] = _ => [.. Enum.GetValues<LineEndKind>().Select(kind => Drawing(Lined(1) with { Paths = [new([new(PathCommand.Move), new(PathCommand.Line, 1, 1)], Filled: false)], HeadEnd = new(kind), TailEnd = new(kind) }))],
            ["imagen y mosaico"] = id => [Drawing(Lined(1) with { FillPicture = id }), Drawing(Lined(4) with { FillPicture = id, FillTiled = true })],
            ["trama"] = _ => [Drawing(Lined(1) with { Pattern = new(0xAA55AA55AA55AA55, "FF0000", "FFFFFF") })],
            ["degradado en rectángulos"] = _ => [Drawing(Lined(1) with { Gradient = new([new(0, "FFFFFF"), new(1, "000000")], Radial: true) { Path = GradientPath.Rectangle } })],
            ["letras con contorno"] = _ => [new TextRun("Letras", new RunFormat { Outline = "FF0000", Size = 40 })],
            ["tachado"] = _ => [new TextRun("Letras", new RunFormat { DoubleStrike = true })],
            ["subrayado de letras anchas"] = _ => [new TextRun("Letras", new RunFormat { Underline = true, LetterScale = 1.5 })],
        };
        foreach (var kind in Enum.GetValues<UnderlineKind>())
        {
            looks[$"subrayado {kind}"] = _ => [new TextRun("Dos letras", new RunFormat { Underline = true, UnderlineKind = kind })];
        }

        var failed = new List<string>();
        foreach (var (name, look) in looks)
        {
            try
            {
                var page = default(LaidOutPage);
                Exception? problem = null;
                var other = new Thread(() =>
                {
                    try
                    {
                        page = PageLayout.Paginate(With(look))[0];
                    }
                    catch (InvalidOperationException exception)
                    {
                        problem = exception;
                    }
                });
                other.Start();
                other.Join();
                Assert.Null(problem);
                Headless.Run(() =>
                {
                    using var bitmap = new RenderTargetBitmap(new PixelSize(816, 1056), new Vector(96, 96));
                    using var context = bitmap.CreateDrawingContext();
                    page!.Draw(context);
                });
            }
            catch (Exception exception) when (exception is InvalidOperationException or Xunit.Sdk.XunitException)
            {
                failed.Add($"{name}: {exception.Message}");
            }
        }

        Assert.Empty(failed);
    }

    /// <summary>Una página que no se puede dibujar, o un archivo que no se puede leer, solo se quedan sin vista previa.</summary>
    [Fact]
    public void A_preview_that_cannot_be_drawn_does_not_close_the_app()
    {
        Headless.Run(() =>
        {
            var preview = new SheetPreview { Sheet = new PrintSheet(new Size(200, 100), [(null!, Matrix.Identity)]) };
            preview.Measure(new Size(200, 100));
            preview.Arrange(new Rect(0, 0, 200, 100));
            using var bitmap = new RenderTargetBitmap(new PixelSize(200, 100), new Vector(96, 96));
            bitmap.Render(preview);
            Assert.True(preview.Failed);

            preview.Sheet = PrintPages.Of(With(_ => [Drawing(Box(1, 1))])).Arrange([0], 1)[0];
            bitmap.Render(preview);
            Assert.False(preview.Failed);
        });
        Assert.Null(TeXSync.App.FilePreview.Read("no\0vale.docx"));
    }

    private static (int R, int G, int B) Pixel(Bitmap bitmap, int x, int y)
    {
        var pixel = new byte[4];
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(pixel, System.Runtime.InteropServices.GCHandleType.Pinned);
        bitmap.CopyPixels(new PixelRect(x, y, 1, 1), handle.AddrOfPinnedObject(), 4, 4);
        handle.Free();
        return bitmap.Format == Avalonia.Platform.PixelFormat.Rgba8888 ? (pixel[0], pixel[1], pixel[2]) : (pixel[2], pixel[1], pixel[0]);
    }

    /// <summary>El color puro más cercano.</summary>
    private static (int R, int G, int B) Near(Bitmap bitmap, int x, int y)
    {
        var (r, g, b) = Pixel(bitmap, x, y);
        return (r > 127 ? 255 : 0, g > 127 ? 255 : 0, b > 127 ? 255 : 0);
    }

    [Fact]
    public void Text_in_a_turned_shape_is_clicked_where_it_is_seen()
    {
        var editor = new DocumentEditor(With(_ => [Drawing(Box(2, 2) with { Rotation = 90, Line = "000000", Blocks = [new Paragraph(null, [new TextRun("Girado")])] })]));
        var shape = editor.Pages[0].Items.OfType<ShapePrimitive>().Single();
        var line = shape.Lines().Single();

        // El final del texto sin girar está a la derecha; girado 90°, abajo.
        var end = new Point(line.Bounds.Right - 1, line.Bounds.Center.Y) - shape.Box.Center;
        var seen = shape.Box.Center + new Vector(-end.Y, end.X);
        Assert.Null(editor.Press(0, seen, extend: false));
        editor.Release();
        editor.Type("!");

        Assert.Equal("Girado!", Shapes(editor.Document.Blocks).Single().Blocks[0].PlainText);

        // Fuera de lo que se ve no hay forma, aunque su caja sin girar pase por ahí.
        Assert.False(shape.Box.Contains(shape.Unturned(new Point(shape.Box.Left + 4, shape.Box.Center.Y))));
    }

    [Fact]
    public void Ungrouping_a_turned_group_leaves_its_shapes_where_they_were_seen()
    {
        var group = new Shape(Length.FromInches(2), Length.FromInches(1), [])
        {
            Floating = At(2, 2),
            Rotation = 90,
            Children =
            [
                new Shape(Length.FromInches(0.5), Length.FromInches(0.5), []) { Fill = "FF0000" },
                new Shape(Length.FromInches(0.5), Length.FromInches(0.5), []) { Fill = "0000FF", X = Length.FromInches(1.5), Y = Length.FromInches(0.5) },
            ],
        };
        var editor = new DocumentEditor(With(_ => [Drawing(group)]));
        var center = editor.Pages[0].Items.OfType<ShapePrimitive>().Single().Box.Center;
        editor.Press(0, center + new Vector(24, -72), extend: false); // Donde se ve la primera.
        editor.Release();
        Assert.Equal(90, editor.SelectedImageAngle(0));
        Assert.True(editor.CanUngroup);

        editor.Ungroup();

        var pieces = editor.Pages[0].Items.OfType<ShapePrimitive>().ToList();
        Assert.Equal([90d, 90d], pieces.Select(p => p.Angle));
        Assert.Equal(center.X + 24, pieces[0].Box.Center.X, 1);
        Assert.Equal(center.Y - 72, pieces[0].Box.Center.Y, 1);
        Assert.Equal(center.X - 24, pieces[1].Box.Center.X, 1);
        Assert.Equal(center.Y + 72, pieces[1].Box.Center.Y, 1);
        Assert.Empty(Packages.SchemaErrorList(Packages.Save(editor.Document)));
    }
}
