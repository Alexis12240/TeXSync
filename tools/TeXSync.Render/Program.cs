using System.Globalization;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using TeXSync.Render;
using TeXSync.Rendering;

// Dibuja las páginas de un .docx o un .pptx a PNG con la misma maquetación y el mismo Skia que la app.
//   <archivo.docx> <carpeta> [--pages 1-3] [--scale 1.5]
//   <archivo.docx> <salida.pdf>: lo exporta a PDF como la app.
//   edit <archivo|carpeta>...: pasada de robustez; abre, edita, guarda y reabre cada .docx y .pptx (EditSession).

if (args.Length < 2)
{
    Console.WriteLine("Uso: <archivo.docx> <carpeta> [--pages 1-3] [--scale 1.5]");
    return 2;
}

AppBuilder.Configure<Application>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithEmojiFont()
    .SetupWithoutStarting();

if (args[0] == "edit")
{
    var files = args.Skip(1).SelectMany(path => Directory.Exists(path)
        ? Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Where(f => Path.GetExtension(f) is ".docx" or ".pptx" or ".potx").Order()
        : (IEnumerable<string>)[path]).ToList();
    var failed = 0;
    foreach (var file in files)
    {
        // Lo que ni se abre (dañado, cifrado o inseguro) ya lo rechaza la comprobación de fidelidad: aquí no cuenta.
        byte[] bytes = File.ReadAllBytes(file);
        try
        {
            _ = EditSession.Load(bytes);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or System.Xml.XmlException or NotSupportedException or UnauthorizedAccessException)
        {
            Console.WriteLine($"🚫 {Path.GetFileName(file)}: {exception.Message}");
            continue;
        }

        var error = EditSession.Run(bytes);
        failed += error is null ? 0 : 1;
        Console.WriteLine(error is null ? $"✅ {Path.GetFileName(file)}" : $"❌ {Path.GetFileName(file)}: {error}");
    }

    Console.WriteLine($"{files.Count - failed} de {files.Count} documentos editados sin errores.");
    return failed == 0 ? 0 : 1;
}

if (args[1].EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
{
    using var output = File.Create(args[1]);
    Console.WriteLine($"{await PdfExport.WriteAsync(EditSession.Load(File.ReadAllBytes(args[0])), output, Path.GetFileNameWithoutExtension(args[0]))} páginas en {args[1]}");
    return 0;
}

Directory.CreateDirectory(args[1]);
var document = EditSession.Load(File.ReadAllBytes(args[0]));
var normal = document.Styles.DefaultParagraph;
Console.WriteLine($"Estilo normal: {normal.Name} · {normal.FontFamily} {normal.FontSize} pt");
var pages = PageLayout.Paginate(document);
var scale = Option("--scale") is { } s ? double.Parse(s, CultureInfo.InvariantCulture) : 1.5;
var (first, last) = Option("--pages") is { } range
    ? (int.Parse(range.Split('-')[0], CultureInfo.InvariantCulture), int.Parse(range.Split('-')[^1], CultureInfo.InvariantCulture))
    : (1, pages.Length);

for (var number = Math.Max(first, 1); number <= Math.Min(last, pages.Length); number++)
{
    var page = pages[number - 1];
    var size = new PixelSize((int)Math.Ceiling(page.Size.Width * scale), (int)Math.Ceiling(page.Size.Height * scale));
    using var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
    using (var context = bitmap.CreateDrawingContext())
    using (context.PushTransform(Matrix.CreateScale(scale, scale)))
    {
        context.FillRectangle(Brushes.White, new Rect(page.Size));
        foreach (var item in page.Backdrop.Concat(page.Decorations))
        {
            item.Draw(context);
        }

        foreach (var item in page.Items)
        {
            item.Draw(context);
        }
    }

    var path = Path.Combine(args[1], $"pagina-{number}.png");
    bitmap.Save(path, PngBitmapEncoderOptions.Default);
    Console.WriteLine(path);
}

Console.WriteLine($"{pages.Length} páginas.");
return 0;

string? Option(string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}
