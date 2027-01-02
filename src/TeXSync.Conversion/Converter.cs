using System.Collections.Immutable;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Formats.Pdf;
using TeXSync.Formats.Pptx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Conversion;

/// <summary>Lo que un documento no dice y el formato de destino pide: su página si no la trae y el idioma de lo nuevo.</summary>
/// <param name="Page">Página de un artículo que viene de diapositivas.</param>
/// <param name="Language">Idioma del texto de una presentación nueva (etiqueta BCP 47) si el documento no lo dice.</param>
public sealed record ConversionDefaults(PageSetup Page, string Language);

/// <summary>
/// El motor de conversión: lee cualquier formato como documento del modelo y lo escribe en cualquier otro. Es el único sitio
/// donde se decide qué hay que preparar para cada destino; cada formato solo sabe ir y volver del modelo.
/// </summary>
public static partial class Converter
{
    /// <summary>LaTeX no admite gráficos ni imágenes SVG, EMF, GIF...: las lleva dibujadas.</summary>
    public static LatexPainter Painter { get; } = new(Pictures.ToPng, Pictures.Draw);

    /// <summary>Las letras de Windows, de Office y de TeXSync, para que un PDF se abra con la suya.</summary>
    private static PdfFonts InstalledFonts => new(OfficeFonts.All, (family, bold, italic) => OfficeFonts.Measure(family, bold, italic) is var (above, below, advance) ? new PdfFontMeasure(above, below, advance) : null) { FormulaHeight = FormulaView.HeightOf };

    public static Document Load(string path, FileFormat format, ConversionDefaults? defaults = null) => format switch
    {
        FileFormat.Pdf => PdfImport.Load(path, InstalledFonts),
        FileFormat.Latex => LatexFile.Load(path),
        FileFormat.PowerPoint => PptxFile.Load(path),
        FileFormat.Markdown or FileFormat.Html or FileFormat.Rtf or FileFormat.Text => Import(File.ReadAllBytes(path), format, Path.GetDirectoryName(Path.GetFullPath(path)), defaults),
        _ => DocxFile.Load(path),
    };

    /// <param name="directory">Dónde busca un <c>.tex</c> sus figuras; <c>null</c> si no está en el disco.</param>
    /// <param name="name">Nombre del archivo, con el que un <c>.tex</c> encuentra su bibliografía.</param>
    public static Document Load(byte[] content, FileFormat format, string? directory = null, string? name = null, ConversionDefaults? defaults = null) => format switch
    {
        FileFormat.Pdf => PdfImport.Load(content, InstalledFonts),
        FileFormat.Latex => LatexFile.Load(content, directory, name),
        FileFormat.PowerPoint => PptxFile.Load(new MemoryStream(content)),
        FileFormat.Markdown or FileFormat.Html or FileFormat.Rtf or FileFormat.Text => Import(content, format, directory, defaults),
        _ => DocxFile.Load(new MemoryStream(content)),
    };

    /// <summary>
    /// El documento con el tipo que guarda su formato (en Word todo es un artículo, y en PowerPoint, una presentación) y las
    /// figuras que no entiende Office, con su copia en PNG. LaTeX no necesita preparación: lleva su <see cref="Painter"/>.
    /// </summary>
    public static Document Prepare(Document document, FileFormat target, ConversionDefaults defaults)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(defaults);
        var language = document.Styles.DefaultParagraph.Language ?? defaults.Language;
        switch (target)
        {
            case FileFormat.Word or FileFormat.Markdown or FileFormat.Html or FileFormat.Rtf or FileFormat.Text:
                document = document.AsArticle(defaults.Page);
                break;
            case FileFormat.PowerPoint when !document.ArePlaced():
                // Una de Beamer conserva su proporción; un artículo estrena una panorámica.
                var width = document is { Kind: DocumentKind.Presentation, Page: { } page } ? Slides.WideHeight * (page.Width.Emu / (double)page.Height.Emu) : Slides.WideWidth;
                document = document.AsSlides(PptxFile.New(width, Slides.WideHeight, language));
                break;
            case FileFormat.PowerPoint when !PptxFile.IsSourceOf(document) && document.Page is { } sheet:
                document = document.OnTemplate(PptxFile.New(sheet.Width, sheet.Height, language)); // La de un .tex con diseño (ADR-0047).
                break;
            case FileFormat.Latex:
                return document;
        }

        return Pictures.WithPixels(document);
    }

    /// <summary>
    /// Lo que <paramref name="prepared"/> deja fuera o escribe de otra forma, dicho para quien guarda. Solo mira lo preparado, sin
    /// escribir ni volver a leer el archivo, así que sirve en cada guardado.
    /// </summary>
    public static ImmutableArray<string> Lost(Document document, Document prepared, FileFormat target)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(prepared);
        if (target != FileFormat.Latex && document.Blocks == prepared.Blocks)
        {
            return [];
        }

        var before = DocumentContents.Of(document);
        if (target == FileFormat.Latex)
        {
            // Lo demás que LaTeX no admite lo avisa su escritor.
            return !LatexFile.IsSourceOf(document) && before[ContentKind.Comments] is > 0 and var comments ? [Counted(comments, "el comentario no pasó", "comentarios no pasaron")] : [];
        }

        return Described(before.MissingFrom(DocumentContents.Of(prepared)), target);
    }

    internal static ImmutableArray<string> Described(ImmutableArray<ContentLoss> losses, FileFormat target)
    {
        var lost = ImmutableArray.CreateBuilder<string>();
        foreach (var loss in losses)
        {
            switch (loss.Kind)
            {
                case ContentKind.Headings or ContentKind.Lists:
                    break; // Su texto está: en el formato nuevo solo cambian de aspecto.
                case ContentKind.Notes:
                    lost.Add(Counted(loss.Count, "la nota al pie va entre paréntesis en el texto", "notas al pie van entre paréntesis en el texto"));
                    break;
                case ContentKind.Comments:
                    lost.Add(Counted(loss.Count, "el comentario no pasó", "comentarios no pasaron"));
                    break;
                case ContentKind.Equations when target == FileFormat.Html:
                    lost.Add(Counted(loss.Count, "la ecuación va como código LaTeX", "ecuaciones van como código LaTeX"));
                    break;
                case ContentKind.Links:
                    lost.Add(Counted(loss.Count, "un vínculo quedó como texto", "vínculos quedaron como texto"));
                    break;
                case ContentKind.Tables:
                    lost.Add(Counted(loss.Count, "una tabla que solo repartía el espacio quedó como texto", "tablas que solo repartían el espacio quedaron como texto"));
                    break;
                default:
                    lost.Add("no pasaron " + loss.Text + (loss.Example is { } example ? $" ({example}...)" : string.Empty));
                    break;
            }
        }

        return lost.ToImmutable();
    }

    private static string Counted(int count, string one, string many) => count == 1 ? one : $"{count} {many}";

    /// <summary>
    /// Convierte el documento y comprueba el resultado: lo vuelve a leer y cuenta qué no llegó. Escribe lo mismo que guardar en
    /// ese formato, con las imágenes de un <c>.tex</c> aparte.
    /// </summary>
    /// <exception cref="NotSupportedException">El destino es un PDF: se exporta dibujando sus páginas.</exception>
    /// <param name="figureFolder">Carpeta de las imágenes que van aparte, junto al archivo.</param>
    public static ConversionResult Convert(Document document, FileFormat target, ConversionDefaults defaults, string figureFolder = "figuras")
    {
        ArgumentNullException.ThrowIfNull(document);
        var prepared = Prepare(document, target, defaults);
        using var output = new MemoryStream();
        var figures = ImmutableArray<CompanionFile>.Empty;
        var warnings = ImmutableArray<string>.Empty;
        Document result;
        switch (target)
        {
            case FileFormat.Word:
                DocxFile.Save(prepared, output);
                result = DocxFile.Load(new MemoryStream(output.ToArray()));
                break;
            case FileFormat.PowerPoint:
                PptxFile.Save(prepared, output);
                result = PptxFile.Load(new MemoryStream(output.ToArray()));
                break;
            case FileFormat.Latex:
                var export = LatexFile.Export(prepared, figureFolder, Painter);
                (figures, warnings) = ([.. export.Figures.Select(f => new CompanionFile(f.Path, f.Bytes))], export.Warnings);
                output.Write(new System.Text.UTF8Encoding(false).GetBytes(export.Tex));
                result = LatexCode.Apply(prepared, export.Tex, null, Painter) ?? LatexFile.Load(output.ToArray());
                break;
            case FileFormat.Markdown or FileFormat.Html or FileFormat.Rtf or FileFormat.Text:
                (var content, figures) = Export(prepared, target, figureFolder);
                output.Write(content);
                result = Import(content, target, null, defaults, figures);
                break;
            default:
                throw new NotSupportedException("Un PDF se exporta dibujando sus páginas, no convirtiendo el documento.");
        }

        var after = DocumentContents.Of(result);
        after = target == FileFormat.Latex ? after.WithText(System.Text.Encoding.UTF8.GetString(output.ToArray())) : after;
        return new ConversionResult(output.ToArray(), result, figures, warnings, Real(DocumentContents.Of(document).MissingFrom(after), target));
    }
}

/// <summary>Una conversión hecha y comprobada.</summary>
/// <param name="Content">El archivo.</param>
/// <param name="Document">El archivo vuelto a leer.</param>
/// <param name="Figures">Las imágenes que acompañan a un <c>.tex</c> o un <c>.md</c>.</param>
/// <param name="Warnings">Lo que avisó el propio formato al escribir.</param>
/// <param name="Losses">Lo que estaba en el original y no se encontró al volver a leer.</param>
public sealed record ConversionResult(byte[] Content, Document Document, ImmutableArray<CompanionFile> Figures, ImmutableArray<string> Warnings, ImmutableArray<ContentLoss> Losses)
{
    /// <summary>Todos los avisos, dichos para quien guarda.</summary>
    public ImmutableArray<string> Notices(FileFormat target) => Warnings.AddRange(Converter.Described(Losses, target));
}

/// <summary>Un archivo que va junto al convertido: su ruta relativa (con barras <c>/</c>) y sus bytes.</summary>
public sealed record CompanionFile(string Path, ReadOnlyMemory<byte> Bytes);
