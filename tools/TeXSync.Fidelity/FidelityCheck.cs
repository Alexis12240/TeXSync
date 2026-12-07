using System.Diagnostics;
using System.IO.Compression;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using TeXSync.Formats.Docx;
using TeXSync.Model;

namespace TeXSync.Fidelity;

/// <summary>Resultado de medir un documento: qué se puede editar, qué se conserva y si algo se pierde.</summary>
public sealed record FidelityReport(
    string Name,
    long SizeBytes,
    int Paragraphs,
    int PreservedBlocks,
    int TextRuns,
    int PreservedInlines,
    double EditableTextShare,
    bool UntouchedIdentical,
    bool EditedReloads,
    bool EditedTextMatches,
    bool OtherPartsIdentical,
    int OriginalSchemaErrors,
    int EditedSchemaErrors,
    TimeSpan Load,
    TimeSpan Save,
    long ManagedMemoryBytes,
    string? Failure)
{
    /// <summary>El archivo no es un .docx válido (dañado, cifrado o con DTD) y se rechazó sin abrirlo.</summary>
    public bool Rejected { get; init; }

    /// <summary>Verdadero si no se perdió nada y la edición no añadió errores de esquema.</summary>
    public bool Passed => Failure is null && UntouchedIdentical && EditedReloads && EditedTextMatches && OtherPartsIdentical
        && EditedSchemaErrors <= OriginalSchemaErrors;
}

public static class FidelityCheck
{
    public static FidelityReport Run(string name, byte[] package, bool validateSchema = true)
    {
        // El SDK oficial carga el DOM de forma recursiva: un documento con miles de tablas anidadas
        // (deep-table-cell.docx de POI) desborda la pila normal de 1 MB y tumba el proceso.
        FidelityReport? report = null;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                report = RunGuarded(name, package, validateSchema);
            }
            catch (Exception exception)
            {
                error = exception;
            }
        }, maxStackSize: 512 * 1024 * 1024);
        thread.Start();
        thread.Join();
        return error is null ? report! : throw new InvalidOperationException($"Fallo inesperado con {name}.", error);
    }

    private static FidelityReport RunGuarded(string name, byte[] package, bool validateSchema)
    {
        try
        {
            return RunCore(name, package, validateSchema);
        }
        catch (Exception exception) when (exception is InvalidDataException or System.Xml.XmlException or NotSupportedException or InvalidOperationException or OpenXmlPackageException)
        {
            // Si el SDK oficial tampoco lo abre, el archivo está dañado o cifrado: rechazarlo es lo correcto.
            var reason = OpensInSdk(package) ? "No se pudo abrir" : "Archivo dañado, cifrado o inseguro, rechazado (el SDK oficial tampoco lo abre)";
            return new FidelityReport(name, package.Length, 0, 0, 0, 0, 0, false, false, false, false, 0, 0, default, default, 0,
                $"{reason}. {exception.GetType().Name}: {exception.Message}") { Rejected = !OpensInSdk(package) };
        }
    }

    private static FidelityReport RunCore(string name, byte[] package, bool validateSchema)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        var before = GC.GetTotalMemory(forceFullCollection: true);
        var watch = Stopwatch.StartNew();
        var document = DocxFile.Load(new MemoryStream(package));
        var load = watch.Elapsed;
        var memory = Math.Max(0, GC.GetTotalMemory(forceFullCollection: true) - before);

        // 1. Sin cambios: debe salir idéntico byte a byte.
        watch.Restart();
        var untouched = Save(document);
        var save = watch.Elapsed;
        var untouchedIdentical = untouched.AsSpan().SequenceEqual(package);

        // 2. Con ediciones: texto y negritas en uno de cada tres párrafos.
        var edited = Edit(document);
        var editedBytes = Save(edited);
        var reloaded = DocxFile.Load(new MemoryStream(editedBytes));
        var editedTextMatches = reloaded.PlainText == edited.PlainText;
        var otherParts = OtherPartsIdentical(package, editedBytes, MainPartName(package));

        var originalErrors = validateSchema ? SchemaErrors(package) : 0;
        var editedErrors = validateSchema ? SchemaErrors(editedBytes) : 0;
        var editedReloads = OpensInSdk(editedBytes);

        var paragraphs = document.Blocks.OfType<Paragraph>().ToList();
        var inlines = paragraphs.SelectMany(p => p.Inlines).ToList();
        var editableChars = inlines.OfType<TextRun>().Sum(r => (long)r.Text.Length);
        var totalChars = document.Blocks.Sum(b => (long)b.PlainText.Length);

        return new FidelityReport(
            name,
            package.Length,
            paragraphs.Count,
            document.Blocks.Length - paragraphs.Count,
            inlines.Count(i => i is TextRun),
            inlines.Count(i => i is PreservedInline),
            totalChars == 0 ? 1 : (double)editableChars / totalChars,
            untouchedIdentical,
            editedReloads,
            editedTextMatches,
            otherParts,
            originalErrors,
            editedErrors,
            load,
            save,
            memory,
            null);
    }

    /// <summary>Añade texto y alterna negritas en el primer fragmento de uno de cada tres párrafos.</summary>
    public static Document Edit(Document document)
    {
        var blocks = document.Blocks.ToBuilder();
        for (var i = 0; i < blocks.Count; i += 3)
        {
            if (blocks[i] is not Paragraph paragraph)
            {
                continue;
            }

            var index = paragraph.Inlines.IndexOf(paragraph.Inlines.FirstOrDefault(x => x is TextRun)!);
            if (index < 0)
            {
                continue;
            }

            var run = (TextRun)paragraph.Inlines[index];
            var changed = run with { Text = run.Text + " [editado]", Format = run.Format with { Bold = !run.Format.Bold } };
            blocks[i] = paragraph.ReplaceInline(index, changed);
        }

        return document with { Blocks = blocks.ToImmutable() };
    }

    private static byte[] Save(Document document)
    {
        using var output = new MemoryStream();
        DocxFile.Save(document, output);
        return output.ToArray();
    }

    private static bool OpensInSdk(byte[] package)
    {
        try
        {
            using var doc = WordprocessingDocument.Open(new MemoryStream(package), false);
            return doc.MainDocumentPart?.Document?.Body is not null;
        }
        catch (Exception exception) when (exception is OpenXmlPackageException or System.Xml.XmlException or InvalidDataException
            or IOException or InvalidOperationException or ArgumentException or FormatException)
        {
            return false;
        }
    }

    private static int SchemaErrors(byte[] package)
    {
        using var doc = WordprocessingDocument.Open(new MemoryStream(package), false);
        var validator = new OpenXmlValidator(FileFormatVersions.Microsoft365) { MaxNumberOfErrors = 10_000 };
        return validator.Validate(doc.MainDocumentPart!).Count();
    }

    private static string MainPartName(byte[] package)
    {
        using var doc = WordprocessingDocument.Open(new MemoryStream(package), false);
        return doc.MainDocumentPart!.Uri.OriginalString.TrimStart('/');
    }

    /// <summary>Compara el contenido descomprimido de todas las partes salvo el documento principal.</summary>
    private static bool OtherPartsIdentical(byte[] original, byte[] edited, string mainPart)
    {
        var a = Parts(original);
        var b = Parts(edited);
        if (!a.Keys.ToHashSet().SetEquals(b.Keys))
        {
            return false;
        }

        return a.Where(kv => kv.Key != mainPart).All(kv => kv.Value.AsSpan().SequenceEqual(b[kv.Key]));
    }

    private static Dictionary<string, byte[]> Parts(byte[] package)
    {
        using var zip = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
        var parts = new Dictionary<string, byte[]>();
        foreach (var entry in zip.Entries)
        {
            using var stream = entry.Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            parts[entry.FullName] = buffer.ToArray();
        }

        return parts;
    }
}
