using Avalonia; using Avalonia.Headless; using Avalonia.Media; using TeXSync.App; using TeXSync.Model; using TeXSync.Rendering; using TeXSync.Formats.Latex;
AppBuilder.Configure<Application>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithEmojiFont().SetupWithoutStarting();
switch (args[0])
{
    case "fonts":
        foreach (var f in OfficeFonts.Families) Console.WriteLine(f + " -> " + string.Join(" | ", new[] { (FontStyle.Normal, FontWeight.Normal), (FontStyle.Normal, FontWeight.Bold), (FontStyle.Italic, FontWeight.Normal) }.Select(x => { try { return new Typeface(OfficeFonts.Family(f, "Calibri"), x.Item1, x.Item2).GlyphTypeface.FamilyName; } catch (Exception e) { return e.Message; } })));
        break;
    case "templates": // carpeta
        Directory.CreateDirectory(args[1]);
        foreach (var t in Templates.All.Where(t => !t.IsBlank))
        {
            var d = t.Create("Control de temperatura de un horno");
            DocumentFile.Save(d, Path.Combine(args[1], (t.Format[1..] + "-" + t.Name + t.Format).Replace(' ', '-')));
        }
        break;
    case "fill": // carpeta salida: rellena índices
        Directory.CreateDirectory(args[2]);
        foreach (var f in Directory.GetFiles(args[1])) { var d = ContentsTables.Update(DocumentFile.Load(f)); DocumentFile.Save(d, Path.Combine(args[2], Path.GetFileName(f))); }
        break;
    case "to": // salida entrada...: cada archivo a todos los formatos
        foreach (var file in args.Skip(2))
        {
            var name = Path.GetFileNameWithoutExtension(file); var from = Path.GetExtension(file)[1..];
            var dir = Path.Combine(args[1], name); Directory.CreateDirectory(dir);
            async Task Pdf(Document d, string to) { using var o = File.Create(Path.Combine(dir, to)); await PdfExport.WriteAsync(d, o, name); }
            void Try(string what, Action a) { try { a(); } catch (Exception e) { Console.WriteLine($"ERROR {name} {what}: {e.GetType().Name} {e.Message}\n{e.StackTrace?.Split('\n').FirstOrDefault()}"); } }
            var doc = Open(file);
            Try("pdf", () => Pdf(doc, $"{from}.pdf").Wait());
            foreach (var ext in (Environment.GetEnvironmentVariable("ONLY") ?? "docx tex pptx").Split(' ').Where(e => e != from))
            {
                Try(ext, () =>
                {
                    var sub = ext == "tex" ? Directory.CreateDirectory(Path.Combine(dir, "tex")).FullName : dir;
                    var path = Path.Combine(sub, $"{from}-{ext}.{ext}");
                    foreach (var w in DocumentFile.Save(doc, path)) Console.WriteLine($"  aviso {name} → {ext}: {w}");
                    var back = Open(path);
                    Pdf(back, $"{from}-{ext}.pdf").Wait();
                    var again = $"{from}-{ext}-{from}.{from}";
                    DocumentFile.Save(back, Path.Combine(from == "tex" ? sub : dir, again));
                    Pdf(DocumentFile.Load(Path.Combine(from == "tex" ? sub : dir, again)), $"{from}-{ext}-{from}.pdf").Wait();
                });
            }
            if (Environment.GetEnvironmentVariable("ONLY") is null) Try("pdf→", () =>
            {
                var p = DocumentFile.Load(Path.Combine(dir, $"{from}.pdf"));
                foreach (var ext in new[] { "docx", "tex", "pptx" }.Where(e => (p.Kind == DocumentKind.Presentation) == (e == "pptx") || e == "tex"))
                {
                    var sub = ext == "tex" ? Directory.CreateDirectory(Path.Combine(dir, "tex")).FullName : dir;
                    DocumentFile.Save(p, Path.Combine(sub, $"pdf-{ext}.{ext}"));
                    Pdf(DocumentFile.Load(Path.Combine(sub, $"pdf-{ext}.{ext}")), $"pdf-{ext}.pdf").Wait();
                }
            });
        }
        break;
}

static Document Open(string path) { var d = DocumentFile.Load(path); return d.LiveFields ? new DocumentEditor(d).Document : d; }
