using System.Globalization;
using System.Text;
using TeXSync.Conversion;
using TeXSync.Fidelity;

// Banco de fidelidad de TeXSync.
//   generate <carpeta> [--pages N]   crea el corpus reproducible (features, controls, sections, equations y long-N)
//   check <archivo|carpeta>... [--out informe.md] [--no-schema]
//                                    abre, guarda y compara cada .docx y .pptx e imprime un informe
//   latex <archivo|carpeta>... [--out carpeta] [--compile lualatex]
//                                    exporta cada .docx a LaTeX y, con --compile, comprueba que compile
//   latex-read <archivo|carpeta>... [--compile lualatex]
//                                    abre cada .tex, lo rearma, lo edita y lo vuelve a leer; con --compile, además compila
//                                    una copia con muchas ediciones (nombre-editado.tex)
//   convert <archivo|carpeta>... [--to Word,PowerPoint,Latex,Pdf] [--part 1/4] [--out carpeta]
//                                    pasa cada documento a los demás formatos, lo vuelve a leer y cuenta qué no llegó (ADR-0052)
//   edit <archivo|carpeta>... [--seeds N] [--part 1/4]
//                                    hace ediciones al azar (las mismas con la misma semilla), guarda, reabre y compara

Console.OutputEncoding = Encoding.UTF8;
if (args.Length == 0)
{
    Console.WriteLine("Uso: generate <carpeta> [--pages N] | check <archivo|carpeta>... [--out informe.md] [--no-schema] | latex <archivo|carpeta>... [--out carpeta] [--compile motor] | latex-read <archivo|carpeta>... [--compile motor] | convert <archivo|carpeta>... [--to Word,PowerPoint,Latex,Pdf] [--part 1/4] [--out carpeta] | edit <archivo|carpeta>... [--seeds N] [--part 1/4]");
    return 2;
}

switch (args[0])
{
    case "generate":
    {
        var folder = args.Length > 1 ? args[1] : "corpus";
        var pages = Option(args, "--pages") is { } p ? int.Parse(p, CultureInfo.InvariantCulture) : 1000;
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "features.docx"), CorpusGenerator.Features());
        File.WriteAllBytes(Path.Combine(folder, "controls.docx"), CorpusGenerator.Controls());
        File.WriteAllBytes(Path.Combine(folder, "sections.docx"), CorpusGenerator.Sections());
        File.WriteAllBytes(Path.Combine(folder, "equations.docx"), CorpusGenerator.Equations());
        File.WriteAllBytes(Path.Combine(folder, "lists.docx"), CorpusGenerator.Lists());
        File.WriteAllBytes(Path.Combine(folder, "shapes.docx"), CorpusGenerator.Shapes());
        File.WriteAllBytes(Path.Combine(folder, $"long-{pages}.docx"), CorpusGenerator.LongDocument(pages));
        Console.WriteLine($"Corpus generado en {Path.GetFullPath(folder)}");
        return 0;
    }

    case "check":
    {
        var output = Option(args, "--out");
        var validate = !args.Contains("--no-schema");
        var files = args.Skip(1).TakeWhile(a => !a.StartsWith("--", StringComparison.Ordinal))
            .SelectMany(path => Directory.Exists(path)
                ? Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Where(f => Path.GetExtension(f) is ".docx" or ".pptx" or ".potx").Order()
                : (IEnumerable<string>)[path])
            .ToList();
        var reports = files.Select(f => FidelityCheck.Run(Path.GetFileName(f), File.ReadAllBytes(f), validate)).ToList();
        var markdown = Markdown(reports);
        Console.WriteLine(markdown);
        if (output is not null)
        {
            File.WriteAllText(output, markdown);
        }

        return reports.All(r => r.Passed || r.Rejected) ? 0 : 1;
    }

    case "latex":
    {
        var output = Option(args, "--out") ?? Path.Combine(Path.GetTempPath(), "texsync-latex");
        var files = args.Skip(1).TakeWhile(a => !a.StartsWith("--", StringComparison.Ordinal))
            .SelectMany(path => Directory.Exists(path)
                ? Directory.EnumerateFiles(path, "*.docx", SearchOption.AllDirectories).Order()
                : (IEnumerable<string>)[path])
            .ToList();
        Console.WriteLine(LatexCheck.Run(files, output, Option(args, "--compile")));
        return 0;
    }

    case "latex-read":
    {
        var files = args.Skip(1).TakeWhile(a => !a.StartsWith("--", StringComparison.Ordinal))
            .SelectMany(path => Directory.Exists(path)
                ? Directory.EnumerateFiles(path, "*.tex", SearchOption.AllDirectories).Order()
                : (IEnumerable<string>)[path])
            .ToList();
        Console.WriteLine(LatexReadCheck.Run(files, Option(args, "--compile")));
        return 0;
    }

    case "convert":
    {
        // --part reparte los documentos entre varios procesos: el dibujo usa un solo hilo.
        var (part, parts) = Option(args, "--part")?.Split('/') is [var k, var n] ? (int.Parse(k, CultureInfo.InvariantCulture), int.Parse(n, CultureInfo.InvariantCulture)) : (1, 1);
        var files = args.Skip(1).TakeWhile(a => !a.StartsWith("--", StringComparison.Ordinal))
            .SelectMany(path => Directory.Exists(path) ? Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Order() : (IEnumerable<string>)[path])
            .Where(f => ConversionCheck.FormatOf(f) is not null).Where((_, i) => i % parts == part - 1).ToList();
        var targets = Option(args, "--to")?.Split(',').Select(t => Enum.Parse<FileFormat>(t, ignoreCase: true)).ToList() ?? [];
        var (report, passed) = await ConversionCheck.RunAsync(files, targets, Option(args, "--out"));
        Console.WriteLine(report);
        return passed ? 0 : 1;
    }

    case "edit":
    {
        var (part, parts) = Option(args, "--part")?.Split('/') is [var k, var n] ? (int.Parse(k, CultureInfo.InvariantCulture), int.Parse(n, CultureInfo.InvariantCulture)) : (1, 1);
        var files = args.Skip(1).TakeWhile(a => !a.StartsWith("--", StringComparison.Ordinal))
            .SelectMany(path => Directory.Exists(path) ? Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Order() : (IEnumerable<string>)[path])
            .Where(f => ConversionCheck.FormatOf(f) is FileFormat.Word or FileFormat.PowerPoint).Where((_, i) => i % parts == part - 1).ToList();
        var (report, passed) = RandomEdits.Run(files, int.Parse(Option(args, "--seeds") ?? "5", CultureInfo.InvariantCulture));
        Console.WriteLine(report);
        return passed ? 0 : 1;
    }

    default:
        Console.WriteLine($"Orden desconocida: {args[0]}");
        return 2;
}

static string? Option(string[] args, string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}

static string Markdown(IReadOnlyList<FidelityReport> reports)
{
    var c = CultureInfo.InvariantCulture;
    var text = new StringBuilder();
    text.AppendLine("| Documento | Tamaño | Párrafos | Tablas | Imágenes | Bloques conservados | Texto editable | Sin cambios = idéntico | Edición sin pérdidas | Errores de esquema (antes → después) | Abrir | Guardar | Memoria | Resultado |");
    text.AppendLine("|---|---:|---:|---:|---:|---:|---:|:---:|:---:|:---:|---:|---:|---:|:---:|");
    foreach (var r in reports)
    {
        if (r.Failure is not null)
        {
            var mark = r.Rejected ? "🚫" : "❌";
            text.AppendLine(c, $"| {r.Name} | {r.SizeBytes / 1024} KB | | | | | | | | | | | | {mark} {r.Failure.Replace('|', '/')} |");
            continue;
        }

        var lossless = r.EditedReloads && r.EditedTextMatches && r.OtherPartsIdentical;
        text.AppendLine(c,
            $"| {r.Name} | {r.SizeBytes / 1024} KB | {r.Paragraphs} | {r.Tables} | {r.Images} | {r.PreservedBlocks} | {r.EditableTextShare:P0} | {Mark(r.UntouchedIdentical)} | {Mark(lossless)} | {r.OriginalSchemaErrors} → {r.EditedSchemaErrors} | {r.Load.TotalMilliseconds:F0} ms | {r.Save.TotalMilliseconds:F0} ms | {r.ManagedMemoryBytes / (1024.0 * 1024):F1} MB | {Mark(r.Passed)} |");
    }

    var passed = reports.Count(r => r.Passed);
    var rejected = reports.Count(r => r.Rejected);
    var valid = reports.Count - rejected;
    var opened = reports.Where(r => r.Failure is null).ToList();
    var share = opened.Count == 0 ? 0 : opened.Average(r => r.EditableTextShare);
    text.AppendLine().AppendLine(c, $"{passed} de {valid} documentos válidos sin pérdidas. {rejected} archivos dañados, cifrados o inseguros rechazados (🚫).");
    text.AppendLine(c, $"Texto editable medio: {share:P1}. Tablas editables: {opened.Sum(r => r.Tables)}. Imágenes editables: {opened.Sum(r => r.Images)}.");
    return text.ToString();
}

static string Mark(bool ok) => ok ? "✅" : "❌";
