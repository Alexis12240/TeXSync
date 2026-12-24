using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>El dibujo propio de SVG: cada caso es un SVG de 100 × 100 y los colores que debe haber en algunos puntos.</summary>
public sealed class SvgTests
{
    private static Bitmap? Draw(string body, string attributes = "viewBox='0 0 100 100'") =>
        SvgPicture.Draw(Encoding.UTF8.GetBytes(
            $"<svg xmlns='http://www.w3.org/2000/svg' xmlns:xlink='http://www.w3.org/1999/xlink' {attributes}>{body}</svg>"));

    private static Color At(Bitmap bitmap, double x, double y)
    {
        var pixel = new byte[4];
        var handle = GCHandle.Alloc(pixel, GCHandleType.Pinned);
        try
        {
            bitmap.CopyPixels(new PixelRect((int)(x * bitmap.PixelSize.Width / 100), (int)(y * bitmap.PixelSize.Height / 100), 1, 1), handle.AddrOfPinnedObject(), 4, 4);
        }
        finally
        {
            handle.Free();
        }

        return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]); // Premultiplicado, en BGRA.
    }

    /// <param name="points">Puntos y colores: <c>x y #rrggbb</c>, o <c>-</c> donde no se pinta nada, separados por punto y coma.</param>
    [Theory]
    // Figuras.
    [InlineData("<rect x='10' y='10' width='30' height='30' fill='red'/>", "25 25 #ff0000; 50 25 -")]
    [InlineData("<rect width='40' height='40' rx='20' fill='#00f'/>", "20 20 #0000ff; 2 2 -")]
    [InlineData("<circle cx='50' cy='50' r='20' fill='rgb(0,128,0)'/><ellipse cx='50' cy='15' rx='30' ry='5' fill='lime'/>", "50 50 #008000; 50 75 -; 75 15 #00ff00")]
    [InlineData("<polygon points='0,0 50,0 0,50' fill='red'/><polyline points='100,100 50,100 100,50' fill='blue'/>", "10 10 #ff0000; 45 45 -; 90 90 #0000ff")]
    [InlineData("<line x1='0' y1='50' x2='100' y2='50' stroke='red' stroke-width='10'/>", "50 50 #ff0000; 50 60 -")]
    [InlineData("<path d='M10 10h30v30h-30zm10 10v10h10v-10z' fill='red'/>", "15 15 #ff0000; 25 25 -")]
    [InlineData("<path d='M10 10h30v30h-30zM20 20h10v10h-10z' fill-rule='evenodd'/>", "15 15 #000000; 25 25 -")]
    [InlineData("<path d='M10 10h30v30h-30zM20 20h10v10h-10z'/>", "25 25 #000000")]
    [InlineData("<path d='M0 50a50 50 0 01100 0z' fill='red'/><path d='M50,60q20-.5.5 30T60 95z' fill='blue'/>", "50 25 #ff0000; 50 55 -; 57 70 #0000ff")]
    // Trazos.
    [InlineData("<rect x='20' y='20' width='60' height='60' fill='none' stroke='blue' stroke-width='4'/>", "20 50 #0000ff; 50 50 -")]
    [InlineData("<path d='M0 50h100' stroke='red' stroke-width='10' stroke-dasharray='20 20'/>", "10 50 #ff0000; 30 50 -; 50 50 #ff0000")]
    [InlineData("<path d='M0 50h100' stroke='red' stroke-width='10' stroke-dasharray='20' stroke-dashoffset='20'/>", "10 50 -; 30 50 #ff0000")]
    [InlineData("<path d='M20 50h60' stroke='red' stroke-width='20' stroke-linecap='square'/>", "12 50 #ff0000; 88 50 #ff0000; 5 50 -")]
    // Estilos: herencia, hojas, style y currentColor.
    [InlineData("<g fill='red'><rect width='20' height='20'/><rect x='30' width='20' height='20' fill='blue'/></g>", "10 10 #ff0000; 40 10 #0000ff")]
    [InlineData("<style>/* a */ .a, #b { fill: red } rect.c{fill:blue} g .d{fill:lime}</style><rect class='a' width='20' height='20' fill='black'/><rect id='b' x='30' width='20' height='20'/><rect class='x c' x='60' width='20' height='20'/><g><rect class='d' y='50' width='20' height='20'/></g><rect class='d' x='30' y='50' width='20' height='20'/>",
        "10 10 #ff0000; 40 10 #ff0000; 70 10 #0000ff; 10 60 #00ff00; 40 60 #000000")]
    [InlineData("<g color='red'><rect width='20' height='20' style='fill: currentColor; stroke:none' fill='blue'/></g>", "10 10 #ff0000")]
    [InlineData("<rect width='20' height='20' display='none'/><g visibility='hidden'><rect x='30' width='20' height='20'/><rect x='60' width='20' height='20' visibility='visible'/></g>", "10 10 -; 40 10 -; 70 10 #000000")]
    // Transparencias.
    [InlineData("<rect width='40' height='40' fill='#fff' fill-opacity='.5'/><g opacity='0.5'><rect x='50' width='30' height='30' fill='#fff'/><rect x='50' width='30' height='30' fill='#fff'/></g><rect y='50' width='40' height='40' fill='rgba(255,255,255,50%)'/>",
        "20 20 #80808080; 60 20 #80808080; 20 70 #80808080")]
    [InlineData("<rect width='60' height='60' fill='#ff0'/><rect x='20' width='60' height='60' fill='#0ff' style='mix-blend-mode:multiply'/><rect y='70' width='60' height='20' fill='#800'/><g transform='translate(0 70)' style='mix-blend-mode:screen'><rect width='30' height='20' fill='#00f'/></g>",
        "10 30 #ffff00; 40 30 #00ff00; 70 30 #00ffff; 15 80 #8800ff; 45 80 #880000")]
    // Transformaciones.
    [InlineData("<g transform='translate(50,50) scale(2)'><rect width='10' height='10' transform='rotate(180)'/></g>", "40 40 #000000; 60 60 -")]
    [InlineData("<rect width='20' height='20' transform='rotate(90 50 50)'/><rect width='10' height='10' transform='matrix(1 0 0 1 50 50)'/>", "90 10 #000000; 10 10 -; 55 55 #000000")]
    // Reutilizar.
    [InlineData("<defs><rect id='r' width='20' height='20'/></defs><use href='#r' x='50' fill='red'/><use xlink:href='#r' y='50' fill='blue'/>", "10 10 -; 60 10 #ff0000; 10 60 #0000ff")]
    [InlineData("<symbol id='s' viewBox='0 0 10 10'><rect width='5' height='10'/></symbol><use href='#s' x='20' y='20' width='40' height='40'/>", "30 40 #000000; 50 40 -; 10 10 -")]
    [InlineData("<svg x='50' y='50' width='50' height='50' viewBox='0 0 10 10'><rect width='20' height='5' fill='red'/></svg>", "75 60 #ff0000; 75 90 -; 40 60 -")]
    // Degradados y tramas.
    [InlineData("<linearGradient id='g'><stop offset='.5' stop-color='red'/><stop offset='.5' stop-color='blue'/></linearGradient><rect x='20' y='20' width='60' height='60' fill='url(#g)'/>", "30 50 #ff0000; 70 50 #0000ff")]
    [InlineData("<linearGradient id='a'><stop offset='50%' style='stop-color:red'/><stop offset='50%' stop-color='blue'/></linearGradient><linearGradient id='g' xlink:href='#a' gradientUnits='userSpaceOnUse' x1='0' y1='0' x2='0' y2='100'/><rect width='100' height='100' fill='url(#g)'/>", "50 20 #ff0000; 50 80 #0000ff")]
    [InlineData("<linearGradient id='g' gradientTransform='rotate(90)'><stop offset='.5' stop-color='red'/><stop offset='.5' stop-color='blue'/></linearGradient><rect x='20' y='20' width='40' height='40' fill='url(#g)'/>", "40 30 #ff0000; 40 55 #0000ff")]
    [InlineData("<radialGradient id='g'><stop offset='.5' stop-color='red'/><stop offset='.5' stop-color='blue'/></radialGradient><rect width='100' height='50' fill='url(#g)'/>", "50 25 #ff0000; 70 25 #ff0000; 80 25 #0000ff; 50 5 #0000ff")]
    [InlineData("<radialGradient id='g' gradientUnits='userSpaceOnUse' cx='50' cy='50' r='40'><stop offset='.5' stop-color='red'/><stop offset='.5' stop-color='blue'/></radialGradient><circle cx='50' cy='50' r='50' fill='none' stroke='url(#g)' stroke-width='20'/><path d='M40 40h20v20h-20z' fill='url(#g)'/>", "50 50 #ff0000; 5 50 #0000ff")]
    [InlineData("<pattern id='p' width='20' height='20' patternUnits='userSpaceOnUse'><rect width='10' height='20' fill='red'/></pattern><rect width='100' height='50' fill='url(#p)'/>", "5 25 #ff0000; 15 25 -; 45 25 #ff0000; 55 25 -; 5 75 -")]
    [InlineData("<pattern id='p' width='1' height='1' patternContentUnits='objectBoundingBox'><rect width='.5' height='1' fill='red'/></pattern><rect x='32' y='32' width='60' height='60' fill='url(#p)'/><rect x='14' y='10' width='10' height='10' fill='url(#p)'/>", "34 60 #ff0000; 60 60 #ff0000; 64 60 -; 90 60 -; 16 15 #ff0000; 22 15 -")]
    [InlineData("<rect width='20' height='20' fill='url(#nada) blue'/><rect x='30' width='20' height='20' fill='url(#nada)'/>", "10 10 #0000ff; 40 10 -")]
    // Recortes, máscaras y marcas.
    [InlineData("<clipPath id='c'><circle cx='50' cy='50' r='20'/></clipPath><rect width='100' height='100' clip-path='url(#c)'/>", "50 50 #000000; 20 20 -")]
    [InlineData("<clipPath id='c' clipPathUnits='objectBoundingBox'><rect width='.5' height='1'/></clipPath><g clip-path='url(#c)'><rect x='20' y='20' width='60' height='60'/></g>", "30 50 #000000; 70 50 -")]
    [InlineData("<mask id='m'><rect width='50' height='100' fill='white'/><rect x='50' width='50' height='100' fill='black'/></mask><rect width='100' height='100' fill='red' mask='url(#m)'/>", "25 50 #ff0000; 75 50 -")]
    [InlineData("<marker id='m' viewBox='0 0 10 10' refX='5' refY='5' markerWidth='10' markerHeight='10' orient='auto' markerUnits='userSpaceOnUse'><path d='M0 0h10v5h-10z' fill='red'/></marker><path d='M50 20v60' stroke='none' fill='none' marker-end='url(#m)'/>", "52 80 #ff0000; 47 80 -; 52 20 -")]
    // Texto.
    [InlineData("<text x='10' y='60' font-size='60' font-family='Arial' fill='red'>■</text><text x='98' y='60' font-size='40' font-family='Arial' text-anchor='end' style='font-weight:bold'><tspan fill='blue'>I</tspan></text>", "28 45 #ff0000; 92 45 #0000ff")]
    [InlineData("<text x='0' y='80' style='font:italic bold 100px/1 Arial;font-style:normal' fill='red'>I</text>", "14 40 #ff0000; 60 40 -")]
    // Filtros.
    [InlineData("<filter id='f' filterUnits='userSpaceOnUse' x='0' y='0' width='100' height='100'><feOffset dx='30' dy='0'/></filter><rect width='20' height='20' fill='red' filter='url(#f)'/>", "40 10 #ff0000; 10 10 -")]
    [InlineData("<filter id='f'><feFlood flood-color='blue'/><feComposite in2='SourceGraphic' operator='in'/></filter><rect x='10' y='10' width='20' height='20' fill='red' filter='url(#f)'/>", "20 20 #0000ff; 50 50 -")]
    [InlineData("<filter id='f'><feColorMatrix type='saturate' values='0'/></filter><rect width='20' height='20' fill='red' filter='url(#f)'/><filter id='s' color-interpolation-filters='sRGB'><feColorMatrix type='saturate' values='0'/></filter><rect x='50' width='20' height='20' fill='red' filter='url(#s)'/>", "10 10 #7f7f7f; 60 10 #363636")]
    [InlineData("<filter id='f'><feComponentTransfer><feFuncR type='table' tableValues='1 0'/><feFuncG type='table' tableValues='1 0'/><feFuncB type='linear' slope='0' intercept='1'/></feComponentTransfer></filter><rect width='20' height='20' fill='red' filter='url(#f)'/>", "10 10 #00ffff")]
    [InlineData("<filter id='f' filterUnits='userSpaceOnUse' x='0' y='0' width='100' height='100'><feOffset dx='50' result='o'/><feMerge><feMergeNode in='SourceGraphic'/><feMergeNode in='o'/></feMerge></filter><rect width='20' height='20' fill='red' filter='url(#f)'/>", "10 10 #ff0000; 60 10 #ff0000; 30 10 -")]
    [InlineData("<filter id='f' x='-1' y='-1' width='3' height='3'><feMorphology operator='dilate' radius='5'/></filter><rect x='40' y='40' width='20' height='20' filter='url(#f)'/><filter id='e'><feMorphology operator='erode' radius='5'/></filter><rect y='70' width='20' height='20' filter='url(#e)'/>", "37 50 #000000; 33 50 -; 10 80 #000000; 2 80 -")]
    [InlineData("<filter id='f' filterUnits='userSpaceOnUse' x='0' y='0' width='100' height='100'><feDropShadow dx='40' dy='0' stdDeviation='0' flood-color='blue'/></filter><rect width='20' height='20' fill='red' filter='url(#f)'/>", "10 10 #ff0000; 50 10 #0000ff; 30 10 -")]
    [InlineData("<filter id='f'><feFlood flood-color='#0ff'/><feBlend in2='SourceGraphic' mode='multiply'/></filter><rect width='20' height='20' fill='#ff0' filter='url(#f)'/>", "10 10 #00ff00")]
    [InlineData("<filter id='f'><feDiffuseLighting lighting-color='white'><feDistantLight elevation='90'/></feDiffuseLighting></filter><rect x='10' y='10' width='20' height='20' filter='url(#f)'/>", "20 20 #ffffff; 50 50 -")]
    [InlineData("<rect id='r' width='5' height='10' fill='lime'/><filter id='f' filterUnits='userSpaceOnUse' x='0' y='0' width='100' height='100'><feImage href='#r' x='0' y='0' width='10' height='10'/><feTile x='0' y='0' width='100' height='100'/></filter><rect x='50' y='50' width='5' height='5' filter='url(#f)'/>", "2 2 #00ff00; 22 42 #00ff00; 17 42 -")]
    [InlineData("<filter id='f'/><rect width='20' height='20' filter='url(#f)'/><rect x='50' width='20' height='20' fill='red' filter='url(#nada)'/>", "10 10 -; 60 10 #ff0000")]
    [InlineData("<rect width='20' height='20' fill='red' style='filter: grayscale(1)'/><rect x='30' width='20' height='20' fill='red' style='filter:invert(100%) opacity(.5)'/><rect x='60' width='20' height='20' fill='red' style='filter:hue-rotate(180deg) brightness(0)'/>", "10 10 #363636; 40 10 #80008080; 70 10 #000000")]
    [InlineData("<rect x='10' y='10' width='20' height='20' fill='red' style='filter: drop-shadow(40px 0 0 blue)'/>", "20 20 #ff0000; 60 20 #0000ff; 40 20 -")]
    // Lo que no es dibujo, y lo condicional.
    [InlineData("<title>T</title><metadata><rect width='100' height='100'/></metadata><switch><foreignObject width='100' height='100'/><rect width='20' height='20' fill='red'/><rect x='50' width='20' height='20'/></switch>", "10 10 #ff0000; 60 10 -")]
    public void Svg_is_drawn(string body, string points)
    {
        Headless.Run(() =>
        {
            using var bitmap = Draw(body)!;
            foreach (var point in points.Split(';', StringSplitOptions.TrimEntries))
            {
                var parts = point.Split(' ');
                var expected = parts[2] == "-" ? Colors.Transparent : Color.Parse(parts[2]);
                expected = expected.A == 0 ? default : expected;
                var found = At(bitmap, double.Parse(parts[0], CultureInfo.InvariantCulture), double.Parse(parts[1], CultureInfo.InvariantCulture));
                var distance = new[] { expected.A - found.A, expected.R - found.R, expected.G - found.G, expected.B - found.B }.Max(Math.Abs);
                Assert.True(distance <= 2, $"En {parts[0]},{parts[1]} hay {found} y no {expected}.");
            }
        });
    }

    [Fact]
    public void Svg_text_has_no_colored_edges()
    {
        // El suavizado por subpíxeles de la pantalla deja bordes oscuros sobre un fondo transparente.
        Headless.Run(() =>
        {
            using var bitmap = Draw("<text x='5' y='45.5' font-size='2' font-family='Arial' font-style='italic' fill='white'>Front Wheel and Brake</text>")!;
            Assert.All(Enumerable.Range(0, 2000), x => Assert.True(At(bitmap, x / 20.0, 45) is var c && c.R == c.A && c.G == c.A && c.B == c.A, $"{At(bitmap, x / 20.0, 45)}"));
        });
    }

    [Fact]
    public void Svg_text_keeps_its_emoji()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // Depende de la fuente de emoji del sistema.
        }

        Headless.Run(() =>
        {
            _ = new Avalonia.Media.Typeface("Segoe UI Symbol").GlyphTypeface; // Los tiene en blanco y negro, y otro documento puede haberla cargado.
            using var bitmap = Draw("<text x='0' y='50' font-size='40' font-family='Arial'>I😀</text>")!;
            Assert.Contains(Enumerable.Range(12, 60), x => At(bitmap, x, 40) is { A: 255 } color && color.R > 150 && color.B < 120);
        });
    }

    [Theory]
    [InlineData("width='200' height='100'", 200, 100)]
    [InlineData("width='1in' viewBox='0 0 10 20'", 96, 192)]
    [InlineData("width='100%' height='100%' viewBox='0 0 40 30'", 40, 30)]
    [InlineData("", 300, 150)]
    public void Svg_knows_its_natural_size(string attributes, double width, double height)
    {
        Headless.Run(() =>
        {
            var bytes = Encoding.UTF8.GetBytes($"<svg xmlns='http://www.w3.org/2000/svg' {attributes}><rect width='10' height='10'/></svg>");
            using var bitmap = Pictures.Decode(bytes)!;
            Assert.Equal(new Size(width, height), Pictures.NaturalSize(bytes, bitmap));
            Assert.Equal(Pictures.Side, Math.Max(bitmap.PixelSize.Width, bitmap.PixelSize.Height));
        });
    }

    [Fact]
    public void Svg_keeps_its_proportions_inside_its_box()
    {
        Headless.Run(() =>
        {
            using var centered = Draw("<rect width='10' height='10'/>", "width='200' height='100' viewBox='0 0 10 10'")!;
            Assert.Equal((0, 255, 0), (At(centered, 10, 50).A, At(centered, 50, 50).A, At(centered, 90, 50).A));
            using var stretched = Draw("<rect width='10' height='10'/>", "width='200' height='100' viewBox='0 0 10 10' preserveAspectRatio='none'")!;
            Assert.Equal(255, At(stretched, 10, 50).A);
        });
    }

    [Fact]
    public void Svg_shows_the_pictures_inside_it()
    {
        Headless.Run(() =>
        {
            var inner = Convert.ToBase64String(Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 1 1'><rect width='1' height='1' fill='red'/></svg>"));
            using var bitmap = Draw($"<image x='10' y='10' width='40' height='20' xlink:href='data:image/svg+xml;base64,{inner}'/><image width='100' height='100' href='http://example.com/a.png'/>")!;
            Assert.Equal([Colors.Red, default, default], new[] { At(bitmap, 30, 20), At(bitmap, 12, 20), At(bitmap, 80, 80) });
        });
    }

    [Theory]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'><rect width='10'")]
    [InlineData("<html><svg/></html>")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 0 0'/>")]
    public void Unreadable_svg_is_not_drawn(string svg) =>
        Headless.Run(() => Assert.Null(Pictures.Decode(Encoding.UTF8.GetBytes(svg))));

    [Fact]
    public void Svg_that_refers_to_itself_ends()
    {
        Headless.Run(() =>
        {
            using var bitmap = Draw("""
                <g id='a'><use href='#a'/><use href='#b'/><rect width='20' height='20' fill='red'/></g><g id='b'><use href='#a'/></g>
                <linearGradient id='g' href='#h'/><linearGradient id='h' href='#g'/><rect x='50' width='20' height='20' fill='url(#g)'/>
                <pattern id='p' width='5' height='5' patternUnits='userSpaceOnUse'><rect width='5' height='5' fill='url(#p)'/></pattern><rect y='50' width='20' height='20' fill='url(#p)'/>
                <clipPath id='c' clip-path='url(#c)'><rect width='9' height='9' clip-path='url(#c)'/></clipPath><rect width='20' height='20' clip-path='url(#c)'/>
                <mask id='m'><rect width='99' height='99' mask='url(#m)'/></mask><rect width='20' height='20' mask='url(#m)'/>
                """)!;
            Assert.Equal(Colors.Red, At(bitmap, 15, 15));
        });
    }

    private static readonly string[] Blurs =
    [
        "<filter id='f' x='-1' y='-1' width='3' height='3'><feGaussianBlur stdDeviation='5'/></filter><rect x='40' y='0' width='20' height='100' filter='url(#f)'/>",
        "<rect x='40' y='0' width='20' height='100' style='filter: blur(5px)'/>",
    ];

    [Fact]
    public void Svg_blur_spreads_and_fades()
    {
        Headless.Run(() =>
        {
            foreach (var body in Blurs)
            {
                using var bitmap = Draw(body)!;
                Assert.InRange(At(bitmap, 50, 50).A, 230, 255);
                Assert.InRange(At(bitmap, 40, 50).A, 100, 155);
                Assert.InRange(At(bitmap, 33, 50).A, 5, 90);
                Assert.InRange(At(bitmap, 15, 50).A, 0, 2);
                Assert.True(At(bitmap, 45, 50).A > At(bitmap, 38, 50).A);
            }
        });
    }

    [Fact]
    public void Svg_noise_and_lighting_are_drawn()
    {
        Headless.Run(() =>
        {
            using var noise = Draw("<filter id='f' filterUnits='userSpaceOnUse' x='0' y='0' width='100' height='100'><feTurbulence baseFrequency='0.05' numOctaves='2'/></filter><rect width='100' height='100' filter='url(#f)'/>")!;
            var colors = Enumerable.Range(0, 20).Select(i => At(noise, 2 + (i * 5), 2 + (i * 4))).ToList();
            Assert.True(colors.Distinct().Count() > 10);
            Assert.Contains(colors, c => c.A > 0);

            using var light = Draw("<filter id='f'><feGaussianBlur stdDeviation='4'/><feSpecularLighting specularExponent='20' lighting-color='white' surfaceScale='5'><fePointLight x='50' y='50' z='200'/></feSpecularLighting><feComposite in2='SourceAlpha' operator='in'/></filter><circle cx='50' cy='50' r='40' filter='url(#f)'/>")!;
            Assert.True(At(light, 50, 50).A > 200);
            Assert.Equal(0, At(light, 2, 2).A);
        });
    }

    [Fact]
    public void Svg_text_follows_its_path()
    {
        Headless.Run(() =>
        {
            // Texto en una línea vertical hacia abajo: las letras giran y bajan por x=50, no van a lo ancho en y=10.
            static int Ink(Bitmap bitmap, Func<int, (double X, double Y)> at) =>
                Enumerable.Range(0, 100).Count(i => At(bitmap, at(i).X, at(i).Y).A > 0);
            const string Down = "<path id='p' d='M50 0 V100'/>";
            using var path = Draw(Down + "<text font-size='14' font-family='Arial'><textPath href='#p'>MMMMMM</textPath></text>")!;
            Assert.True(Ink(path, i => (45, i)) + Ink(path, i => (50, i)) + Ink(path, i => (55, i)) > 20);
            Assert.Equal(0, Ink(path, i => (30, i)) + Ink(path, i => (70, i)));

            // Lo que no cabe en el trazo no se dibuja, y startOffset corre el comienzo.
            using var late = Draw(Down + "<text font-size='14' font-family='Arial'><textPath href='#p' startOffset='80%'>MMMMMM</textPath></text>")!;
            Assert.Equal(0, Ink(late, i => (i, 40)));
            Assert.True(Ink(late, i => (50, i)) > 0);

            // Sin trazo al que seguir, el texto no se dibuja.
            using var lost = Draw("<text font-size='14' x='10' y='50'><textPath href='#nada'>MMM</textPath></text>")!;
            Assert.Equal(0, Ink(lost, i => (i, 45)));
        });
    }

    [Fact]
    public void Hostile_svg_does_not_hang_or_crash()
    {
        static string Many(int count, Func<int, string> part) => string.Concat(Enumerable.Range(0, count).Select(part));
        string[] bodies =
        [
            Many(20_000, _ => "<g>") + "<rect width='9' height='9'/>" + Many(20_000, _ => "</g>"),
            "<text>" + Many(20_000, _ => "<tspan>") + "x" + Many(20_000, _ => "</tspan>") + "</text>",
            Many(20_000, i => $"<clipPath id='c{i}' clip-path='url(#c{i + 1})'><rect width='99' height='99'/></clipPath>") + "<rect width='9' height='9' clip-path='url(#c0)'/>",
            Many(20_000, i => $"<pattern id='p{i}' width='9' height='9'><rect width='9' height='9' fill='url(#p{i + 1})'/></pattern>") + "<rect width='9' height='9' fill='url(#p0)'/>",
            Many(30, i => $"<g id='u{i}'><use href='#u{i + 1}'/><use href='#u{i + 1}'/></g>") + "<g id='u30'><rect width='1' height='1'/></g>",
            "<style>" + string.Join(' ', Enumerable.Repeat("g", 30)) + " #no g{fill:red}</style>" + Many(150, _ => "<g>") + "<rect width='9' height='9'/>" + Many(150, _ => "</g>"),
            "<filter id='f'><feGaussianBlur stdDeviation='9'/><feTurbulence baseFrequency='.9' numOctaves='9'/><feMorphology radius='50'/></filter>" + Many(3_000, _ => "<rect width='100' height='100' filter='url(#f)'/>"),
            "<filter id='f'>" + Many(5_000, i => $"<feOffset dx='1' result='r{i}'/>") + "</filter><rect width='100' height='100' filter='url(#f)'/>",
            "<mask id='m'><rect width='99' height='99' fill='white'/></mask>" + Many(3_000, _ => "<rect width='9' height='9' mask='url(#m)' style='mix-blend-mode:multiply'/>"),
        ];
        Headless.Run(() =>
        {
            foreach (var body in bodies)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                Draw(body)?.Dispose();
                Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"Tarda {watch.Elapsed} en {body[..40]}");
            }
        });
    }

    [Fact]
    public void Svg_entities_are_read_but_never_files()
    {
        Headless.Run(() =>
        {
            const string Text = """
                <?xml version="1.0"?>
                <!DOCTYPE svg PUBLIC "-//W3C//DTD SVG 1.1//EN" "http://www.w3.org/Graphics/SVG/1.1/DTD/svg11.dtd" [ <!ENTITY st0 "fill:red"> ]>
                <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100"><rect style="&st0;" width="50" height="50"/></svg>
                """;
            var bytes = Encoding.UTF8.GetBytes(Text);
            Assert.True(SvgPicture.IsSvg(bytes));
            using var bitmap = Pictures.Decode(bytes)!;
            Assert.Equal(Colors.Red, At(bitmap, 25, 25));
        });
    }
}
