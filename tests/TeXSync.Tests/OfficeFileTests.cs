using System.IO.Compression;
using System.Text;
using TeXSync.App;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Pptx;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>Plantillas y archivos con macros de Word y PowerPoint: abrirlos, no pisarlos y guardar lo que traen.</summary>
public sealed class OfficeFileTests
{
    private const string WordMain = "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml";
    private const string SlidesMain = "application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml";
    private const string Vba = "application/vnd.ms-office.vbaProject";

    public OfficeFileTests() => Headless.Start();

    private static byte[] New(bool slides)
    {
        using var stream = new MemoryStream();
        if (slides)
        {
            PptxFile.Save(PptxFile.New("es-ES"), stream);
        }
        else
        {
            DocxFile.Save(DocxFile.New(PageSetup.Default, "es-ES"), stream);
        }

        return stream.ToArray();
    }

    /// <summary>El paquete con otro tipo en su parte principal y, si se pide, un proyecto de Visual Basic.</summary>
    private static byte[] Package(string type, bool macros)
    {
        var slides = !type.Contains("word", StringComparison.Ordinal);
        var (main, folder, part) = slides ? (SlidesMain, "ppt", "presentation.xml") : (WordMain, "word", "document.xml");
        var stream = new MemoryStream();
        stream.Write(New(slides));
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            Change(zip, "[Content_Types].xml", x => (macros ? x.Replace("</Types>", $"<Default Extension=\"bin\" ContentType=\"{Vba}\"/></Types>", StringComparison.Ordinal) : x).Replace(main, type, StringComparison.Ordinal));
            if (macros)
            {
                Change(zip, $"{folder}/_rels/{part}.rels", x => x.Replace("</Relationships>",
                    "<Relationship Id=\"rIdVba\" Type=\"http://schemas.microsoft.com/office/2006/relationships/vbaProject\" Target=\"vbaProject.bin\"/></Relationships>", StringComparison.Ordinal));
                using var project = zip.CreateEntry(folder + "/vbaProject.bin").Open();
                project.Write("macros"u8);
            }
        }

        return stream.ToArray();
    }

    internal static void Change(ZipArchive zip, string name, Func<string, string> change)
    {
        var entry = zip.GetEntry(name)!;
        string text;
        using (var reader = new StreamReader(entry.Open()))
        {
            text = reader.ReadToEnd();
        }

        var changed = change(text);
        Assert.NotEqual(text, changed);
        entry.Delete();
        using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        writer.Write(changed);
    }

    internal static string Text(byte[] package, string name)
    {
        using var zip = new ZipArchive(new MemoryStream(package));
        using var reader = new StreamReader(zip.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    private static bool Contains(byte[] package, string name)
    {
        using var zip = new ZipArchive(new MemoryStream(package));
        return zip.GetEntry(name) is not null;
    }

    [Theory]
    [InlineData("a.dotx", "application/vnd.openxmlformats-officedocument.wordprocessingml.template.main+xml", false)]
    [InlineData("a.DOTM", "application/vnd.ms-word.template.macroEnabledTemplate.main+xml", true)]
    [InlineData("a.docm", "application/vnd.ms-word.document.macroEnabled.main+xml", true)]
    [InlineData("a.potx", "application/vnd.openxmlformats-officedocument.presentationml.template.main+xml", false)]
    [InlineData("a.potm", "application/vnd.ms-powerpoint.template.macroEnabled.main+xml", true)]
    [InlineData("a.pptm", "application/vnd.ms-powerpoint.presentation.macroEnabled.main+xml", true)]
    public void Templates_and_macro_files_open_and_save_as_plain_or_macro_documents(string name, string type, bool macros)
    {
        var slides = name.Contains(".p", StringComparison.OrdinalIgnoreCase);
        var document = DocumentFile.Load(new MemoryStream(Package(type, macros)), name);
        Assert.Equal(slides ? DocumentKind.Presentation : DocumentKind.Article, document.Kind);
        Assert.Equal(macros, DocumentFile.HasMacros(document));
        Assert.Equal(type.Contains("template", StringComparison.OrdinalIgnoreCase), DocumentFile.IsTemplate(name));

        // Como documento normal: sin rastro de la plantilla ni de las macros, y se avisa de las que no caben.
        var (extension, main, part) = slides ? (".pptx", SlidesMain, "ppt/") : (".docx", WordMain, "word/");
        using var plain = new MemoryStream();
        var warnings = DocumentFile.Save(document, plain, "b" + extension);
        Assert.Contains(main, Text(plain.ToArray(), "[Content_Types].xml"), StringComparison.Ordinal);
        Assert.DoesNotContain("vba", Text(plain.ToArray(), "[Content_Types].xml") + Text(plain.ToArray(), slides ? "ppt/_rels/presentation.xml.rels" : "word/_rels/document.xml.rels"), StringComparison.OrdinalIgnoreCase);
        Assert.False(Contains(plain.ToArray(), part + "vbaProject.bin"));
        Assert.Equal(macros ? 1 : 0, warnings.Length);
        Assert.Equal(document.Blocks.Length, DocumentFile.Load(new MemoryStream(plain.ToArray()), "b" + extension).Blocks.Length);
        if (!macros)
        {
            return;
        }

        // Con macros: el proyecto, tal cual.
        using var kept = new MemoryStream();
        var target = "b" + DocumentFile.ExtensionFor(extension, document);
        Assert.Equal(slides ? "b.pptm" : "b.docm", target);
        Assert.Empty(DocumentFile.Save(document, kept, target));
        Assert.Contains("macroEnabled.main+xml", Text(kept.ToArray(), "[Content_Types].xml"), StringComparison.Ordinal);
        Assert.Equal("macros", Text(kept.ToArray(), part + "vbaProject.bin"));
    }

    [Fact]
    public void A_macro_document_saved_again_untouched_does_not_change()
    {
        var package = Package("application/vnd.ms-word.document.macroEnabled.main+xml", macros: true);
        using var again = new MemoryStream();
        DocumentFile.Save(DocumentFile.Load(new MemoryStream(package), "a.docm"), again, "a.docm");
        Assert.Equal(package, again.ToArray());
    }

    [Fact]
    public void A_template_opens_as_a_new_document_without_a_name() => Headless.Run(() =>
    {
        var window = new MainWindow();
        window.Show();
        window.Show(PptxFile.New("es-ES"), null, "Trimestre.potx");
        Assert.StartsWith("Presentación", window.Title, StringComparison.Ordinal);
        Assert.Contains("a partir de Trimestre.potx", window.Status.Text, StringComparison.Ordinal);
        window.Close();
    });

    [Fact]
    public void What_cannot_be_opened_is_explained_in_plain_words()
    {
        string Why(byte[] content, string name) => FileErrors.ExplainOpening(Assert.ThrowsAny<Exception>(() => DocumentFile.Load(new MemoryStream(content), name)));
        byte[] Old(string stream) => [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, .. new byte[504], .. Encoding.Unicode.GetBytes(stream)];

        Assert.Contains("vacío", Why([], "a.docx"), StringComparison.Ordinal);
        Assert.Contains("contraseña", Why(Old("EncryptedPackage"), "a.pptx"), StringComparison.Ordinal);
        Assert.Contains("antiguo de PowerPoint", Why(Old("PowerPoint Document"), "a.ppt"), StringComparison.Ordinal);
        Assert.Contains("antiguo de Word", Why(Old("WordDocument"), "a.doc"), StringComparison.Ordinal);
        Assert.Contains("de otro tipo", Why("hola"u8.ToArray(), "a.txt"), StringComparison.Ordinal);
        Assert.Contains("El archivo es de PowerPoint", Why(New(slides: true), "a.docx"), StringComparison.Ordinal);
        Assert.Contains("El archivo es de Word", Why(New(slides: false), "a.potx"), StringComparison.Ordinal);
        Assert.Contains("no se descargó entero", Why(New(slides: false)[..2000], "a.docx"), StringComparison.Ordinal);
        Assert.Contains("ya no está", FileErrors.ExplainOpening(new FileNotFoundException()), StringComparison.Ordinal);
    }
}
