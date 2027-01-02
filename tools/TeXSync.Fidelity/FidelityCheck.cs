using System.Collections.Immutable;
using System.Diagnostics;
using System.IO.Compression;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Pptx;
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
    /// <summary>Tablas editables (también anidadas).</summary>
    public int Tables { get; init; }

    /// <summary>Imágenes editables.</summary>
    public int Images { get; init; }

    /// <summary>El archivo no es un .docx o .pptx válido (dañado, cifrado o con DTD) y se rechazó sin abrirlo.</summary>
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
        var document = Load(package);
        var load = watch.Elapsed;
        var memory = Math.Max(0, GC.GetTotalMemory(forceFullCollection: true) - before);

        // 1. Sin cambios: debe salir idéntico byte a byte.
        watch.Restart();
        var untouched = Save(document);
        var save = watch.Elapsed;
        var untouchedIdentical = untouched.AsSpan().SequenceEqual(package);

        // 2. Con ediciones: texto y negritas en párrafos, una celda de tabla y el tamaño y la posición de una imagen.
        var edited = Edit(document);
        var editedBytes = Save(edited);
        var reloaded = Load(editedBytes);
        var editedTextMatches = Text(reloaded) == Text(edited);
        var otherParts = document.ArePlaced() ? OnlySlidesChanged(package, editedBytes) : OtherPartsIdentical(package, editedBytes, MainPartName(package));

        var originalErrors = validateSchema ? SchemaErrors(package) : 0;
        var editedErrors = validateSchema ? SchemaErrors(editedBytes) : 0;
        var editedReloads = OpensInSdk(editedBytes);

        var content = document.ArePlaced()
            ? [.. document.Blocks.SelectMany((_, i) => document.ObjectsOf(i)).SelectMany(o => o.Shape.Leaves()).SelectMany(l => l.Blocks)]
            : document.Blocks;
        var paragraphs = content.OfType<Paragraph>().ToList();
        var allBlocks = AllBlocks(content).ToList();
        var inlines = allBlocks.OfType<Paragraph>().SelectMany(p => p.Inlines).ToList();
        var editableChars = inlines.OfType<TextRun>().Sum(r => (long)r.Text.Length);
        var totalChars = allBlocks.Where(b => b is not Table).Sum(b => (long)b.PlainText.Length);
        var editedModelMatches = Images(edited).SequenceEqual(Images(reloaded));

        return new FidelityReport(
            name,
            package.Length,
            paragraphs.Count,
            document.Blocks.Count(b => b is PreservedBlock),
            inlines.Count(i => i is TextRun),
            inlines.Count(i => i is PreservedInline),
            totalChars == 0 ? 1 : (double)editableChars / totalChars,
            untouchedIdentical,
            editedReloads,
            editedTextMatches && editedModelMatches,
            otherParts,
            originalErrors,
            editedErrors,
            load,
            save,
            memory,
            null)
        {
            Tables = allBlocks.Count(b => b is Table),
            Images = inlines.Count(i => i is Image),
        };
    }

    /// <summary>
    /// Ediciones de prueba: añade texto y alterna negritas en el primer fragmento de uno de cada tres párrafos,
    /// cambia el texto de una celda de la primera tabla editable y agranda (y mueve, si flota) la primera imagen.
    /// </summary>
    public static Document Edit(Document document)
    {
        if (document.ArePlaced())
        {
            return EditSlides(document);
        }

        var blocks = document.Blocks.ToBuilder();
        for (var i = 0; i < blocks.Count; i += 3)
        {
            if (blocks[i] is Paragraph paragraph && EditFirstRun(paragraph, " [editado]", toggleBold: true) is { } changed)
            {
                blocks[i] = changed;
            }
        }

        for (var i = 0; i < blocks.Count; i++)
        {
            if (blocks[i] is Table table && EditFirstCell(table) is { } changed)
            {
                blocks[i] = changed;
                break;
            }
        }

        var done = false;
        var withImage = ResizeFirstImage(blocks.ToImmutable(), ref done);
        return document with { Blocks = withImage };
    }

    /// <summary>En una presentación: las mismas ediciones en el texto de cada objeto, y el primero de cada diapositiva se mueve y crece.</summary>
    private static Document EditSlides(Document document)
    {
        for (var slide = 0; slide < document.Blocks.Length; slide++)
        {
            var anchor = (Paragraph)document.Blocks[slide];
            var first = true;
            foreach (var (index, _) in document.ObjectsOf(slide).ToList())
            {
                if (anchor.Inlines[index] is not PreservedInline { Shape: { } shape } inline)
                {
                    continue;
                }

                var blocks = shape.TextLocked ? shape.Blocks : [.. shape.Blocks.Select(b => b switch
                {
                    Paragraph paragraph => EditFirstRun(paragraph, " [editado]", toggleBold: true) ?? b,
                    Table table => EditFirstCell(table) ?? b,
                    _ => b,
                })];
                var shift = Length.FromPoints(12);
                shape = shape with { Blocks = blocks };
                if (first && shape is { Floating: { } f, Children.IsEmpty: true, IsDrawnWhole: false })
                {
                    first = false;
                    shape = shape with { Width = shape.Width + shift, Height = shape.Height + shift, Floating = f with { OffsetX = (f.OffsetX ?? Length.Zero) + shift, OffsetY = (f.OffsetY ?? Length.Zero) + shift } };
                }

                anchor = anchor.ReplaceInline(index, inline with { Shape = shape });
            }

            document = document.ReplaceBlock(slide, anchor);
        }

        return document;
    }

    /// <summary>Texto del documento con el de sus formas y su sitio, que en una presentación es todo.</summary>
    private static string Text(Document document) => !document.ArePlaced() ? document.PlainText
        : string.Join('\n', document.Blocks.SelectMany((_, i) => document.ObjectsOf(i)).Select(o =>
            $"{o.Shape.Floating?.OffsetX}|{o.Shape.Floating?.OffsetY}|{o.Shape.Width}|{o.Shape.Height}|{string.Join('\n', o.Shape.Leaves().SelectMany(l => l.Blocks).Select(b => b.PlainText))}"));

    private static Paragraph? EditFirstRun(Paragraph paragraph, string suffix, bool toggleBold)
    {
        var index = paragraph.Inlines.IndexOf(paragraph.Inlines.FirstOrDefault(x => x is TextRun)!);
        if (index < 0)
        {
            return null;
        }

        var run = (TextRun)paragraph.Inlines[index];
        var format = toggleBold ? run.Format with { Bold = !run.Format.Bold } : run.Format;
        return paragraph.ReplaceInline(index, run with { Text = run.Text + suffix, Format = format });
    }

    private static Table? EditFirstCell(Table table)
    {
        for (var r = 0; r < table.Rows.Length; r++)
        {
            var cells = table.Rows[r].Cells;
            for (var c = 0; c < cells.Length; c++)
            {
                for (var b = 0; b < cells[c].Blocks.Length; b++)
                {
                    if (cells[c].Blocks[b] is Paragraph paragraph && EditFirstRun(paragraph, " [celda]", toggleBold: false) is { } changed)
                    {
                        return table.ReplaceCell(r, c, cells[c].ReplaceBlock(b, changed));
                    }
                }
            }
        }

        return null;
    }

    /// <summary>Agranda un 50 % la primera imagen (también dentro de tablas) y, si flota, la desplaza 12 pt en cada eje.</summary>
    private static ImmutableArray<Block> ResizeFirstImage(ImmutableArray<Block> blocks, ref bool done)
    {
        var result = blocks.ToBuilder();
        for (var i = 0; i < result.Count && !done; i++)
        {
            switch (result[i])
            {
                case Paragraph paragraph:
                    var index = paragraph.Inlines.IndexOf(paragraph.Inlines.FirstOrDefault(x => x is Image)!);
                    if (index >= 0)
                    {
                        var image = (Image)paragraph.Inlines[index];
                        var shift = Length.FromPoints(12);
                        var floating = image.Floating is { } f
                            ? f with { OffsetX = (f.OffsetX ?? Length.Zero) + shift, OffsetY = (f.OffsetY ?? Length.Zero) + shift }
                            : null;
                        result[i] = paragraph.ReplaceInline(index, image with { Width = image.Width * 1.5, Height = image.Height * 1.5, Floating = floating });
                        done = true;
                    }

                    break;
                case Table table:
                    var rows = table.Rows.ToBuilder();
                    for (var r = 0; r < rows.Count && !done; r++)
                    {
                        var cells = rows[r].Cells.ToBuilder();
                        for (var c = 0; c < cells.Count && !done; c++)
                        {
                            var inner = ResizeFirstImage(cells[c].Blocks, ref done);
                            if (done)
                            {
                                cells[c] = cells[c] with { Blocks = inner };
                                rows[r] = rows[r] with { Cells = cells.ToImmutable() };
                                result[i] = table with { Rows = rows.ToImmutable() };
                            }
                        }
                    }

                    break;
            }
        }

        return result.ToImmutable();
    }

    /// <summary>Todos los bloques, incluidos los de las celdas de tabla.</summary>
    public static IEnumerable<Block> AllBlocks(IEnumerable<Block> blocks)
    {
        foreach (var block in blocks)
        {
            yield return block;
            if (block is Table table)
            {
                foreach (var inner in AllBlocks(table.Rows.SelectMany(r => r.Cells).SelectMany(c => c.Blocks)))
                {
                    yield return inner;
                }
            }
        }
    }

    private static List<(Length, Length, FloatingPlacement?)> Images(Document document) =>
        [.. AllBlocks(document.Blocks).OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Image>().Select(i => (i.Width, i.Height, i.Floating))];

    private static byte[] Save(Document document)
    {
        using var output = new MemoryStream();
        if (document.ArePlaced())
        {
            PptxFile.Save(document, output);
        }
        else
        {
            DocxFile.Save(document, output);
        }

        return output.ToArray();
    }

    /// <summary>La parte principal es la de una presentación.</summary>
    private static bool IsPresentation(byte[] package)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
            return zip.GetEntry("ppt/presentation.xml") is not null;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static Document Load(byte[] package) => IsPresentation(package) ? PptxFile.Load(new MemoryStream(package)) : DocxFile.Load(new MemoryStream(package));

    private static bool OpensInSdk(byte[] package)
    {
        try
        {
            if (IsPresentation(package))
            {
                using var slides = PresentationDocument.Open(new MemoryStream(package), false);
                return slides.PresentationPart?.Presentation is not null;
            }

            using var doc = WordprocessingDocument.Open(new MemoryStream(package), false);
            return doc.MainDocumentPart?.Document?.Body is not null;
        }
        catch (Exception exception) when (exception is OpenXmlPackageException or System.Xml.XmlException or InvalidDataException
            or IOException or InvalidOperationException or ArgumentException or FormatException)
        {
            return false;
        }
    }

    internal static int SchemaErrors(byte[] package)
    {
        if (IsPresentation(package))
        {
            using var slides = PresentationDocument.Open(new MemoryStream(package), false);
            return new OpenXmlValidator(FileFormatVersions.Microsoft365) { MaxNumberOfErrors = 10_000 }.Validate(slides).Count();
        }

        using var doc = WordprocessingDocument.Open(new MemoryStream(package), false);
        var validator = new OpenXmlValidator(FileFormatVersions.Microsoft365) { MaxNumberOfErrors = 10_000 };
        return validator.Validate(doc.MainDocumentPart!).Count();
    }

    /// <summary>El primer error de esquema del documento, con su sitio, para saber por dónde empezar.</summary>
    internal static string? FirstSchemaError(byte[] package)
    {
        using OpenXmlPackage file = IsPresentation(package) ? PresentationDocument.Open(new MemoryStream(package), false) : WordprocessingDocument.Open(new MemoryStream(package), false);
        var validator = new OpenXmlValidator(FileFormatVersions.Microsoft365) { MaxNumberOfErrors = 1 };
        return (file is WordprocessingDocument word ? validator.Validate(word.MainDocumentPart!) : validator.Validate(file)).Select(e => $"{e.Description} en {e.Path?.XPath}").FirstOrDefault();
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

        // Guardar un documento editado solo puede cambiar las demás partes para reparar defectos de esquema.
        return a.Where(kv => kv.Key != mainPart).All(kv => DocxFile.RepairedPart(kv.Key, kv.Value).AsSpan().SequenceEqual(b[kv.Key]));
    }

    /// <summary>Al editar texto y cajas solo cambian las diapositivas: las demás partes, ni un byte.</summary>
    private static bool OnlySlidesChanged(byte[] original, byte[] edited)
    {
        var (a, b) = (Parts(original), Parts(edited));
        return a.Keys.ToHashSet().SetEquals(b.Keys)
            && a.Where(p => !p.Key.StartsWith("ppt/slides/slide", StringComparison.Ordinal)).All(p => p.Value.AsSpan().SequenceEqual(b[p.Key]));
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
