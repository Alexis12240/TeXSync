using System.Collections.Immutable;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.Pptx;

/// <summary>
/// Lector de <c>.pptx</c>. Cada diapositiva es un párrafo ancla con sus objetos flotando en la página (<see cref="Slides"/>):
/// lo que hereda de su maqueta, de su patrón y del tema llega ya resuelto, para que la vista no conozca PowerPoint. Cada
/// objeto, párrafo, tramo, fila y celda recuerda su elemento original, con el que se reescribe al guardar.
/// </summary>
internal sealed partial class PptxReader
{
    private static readonly XNamespace P = PptxNames.Main;
    private static readonly XNamespace A = OfficeNames.Drawing;
    private static readonly XNamespace R = OfficeNames.Relationships;
    private static readonly XNamespace Mc = PptxNames.Compatibility;

    private readonly byte[] _package;
    private readonly ZipArchive _zip;
    private readonly PackageIndex _index;
    private readonly PptxSource _source;
    private readonly StyleBook _styles;
    private readonly XElement _presentation;
    private readonly ImmutableDictionary<string, Resource>.Builder _resources = ImmutableDictionary.CreateBuilder<string, Resource>(StringComparer.Ordinal);
    private readonly Dictionary<string, ThemePart> _themes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DesignPart> _designs = new(StringComparer.Ordinal);
    /// <summary>Letras escritas en cada idioma: el que más tiene es el del documento.</summary>
    private readonly Dictionary<string, int> _languages = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SlideSheet> _sheets = new(StringComparer.Ordinal);
    private XElement? _tableStyles;

    private PptxReader(byte[] package, ZipArchive zip)
    {
        _package = package;
        _zip = zip;
        _index = PackageIndex.Read(zip);
        _presentation = Part(_index.MainPart) ?? throw new InvalidDataException($"Falta la parte {_index.MainPart}.");
        if (_presentation.Name != P + "presentation")
        {
            throw new InvalidDataException(_presentation.Name.LocalName == "presentation"
                ? "La presentación usa el formato estricto de Open XML, que TeXSync no abre. Guárdala en PowerPoint como «Presentación de PowerPoint (.pptx)»."
                : "El archivo no es una presentación de PowerPoint.");
        }

        var size = _presentation.Element(P + "sldSz");
        _source = new PptxSource
        {
            Package = package,
            Part = _index.MainPart,
            Size = (DrawingReader.Emu(size, "cx") ?? Length.FromInches(10), DrawingReader.Emu(size, "cy") ?? Length.FromInches(7.5)),
        };
        _styles = new StyleBook(_source);
    }

    public static Document Import(byte[] package)
    {
        using var zip = new ZipArchive(new MemoryStream(package, writable: false), ZipArchiveMode.Read);
        return new PptxReader(package, zip).Read();
    }

    private Document Read()
    {
        var layouts = ImmutableArray.CreateBuilder<SlideLayout>();
        foreach (var id in _presentation.Element(P + "sldMasterIdLst")?.Elements(P + "sldMasterId") ?? [])
        {
            if (Target(_index, id) is not { } name || Master(name) is not { } master)
            {
                continue;
            }

            foreach (var layout in master.Root.Element(P + "sldLayoutIdLst")?.Elements(P + "sldLayoutId") ?? [])
            {
                if (Target(master.Index, layout) is { } part && Layout(part) is { } design)
                {
                    layouts.Add(NewSlide(design));
                }
            }
        }

        var slides = new List<(Paragraph, PageSetup)>();
        foreach (var id in _presentation.Element(P + "sldIdLst")?.Elements(P + "sldId") ?? [])
        {
            if (Target(_index, id) is { } name && PackageIndex.Entry(_zip, name) is not null)
            {
                slides.Add(ReadSlide(name, slides.Count));
            }
        }

        _source.Levels = Defaults(_designs.Values.FirstOrDefault()?.Look ?? new SlideLook(new ThemePart(null, _index), null));
        var document = new Document([], _source) { Kind = DocumentKind.Presentation, SlideLayouts = layouts.ToImmutable() };
        if (slides.Count == 0)
        {
            // Sin diapositivas PowerPoint invita a crear la primera; aquí se empieza con ella.
            var page = Slides.Page(_source.Size.Width, _source.Size.Height, new SlideSheet(null, null, []));
            document = document with { Page = page };
            slides.Add(layouts.Count > 0 ? document.Create(layouts[0]) : (Slides.Anchor([], null), page));
        }

        var styles = _source.Sheet = _styles.Build(_source.Levels[0], Language());
        return document.WithSlides(slides) with { Styles = styles, Resources = new ResourceSet(_resources.ToImmutable()) };
    }

    /// <summary>El idioma en el que está escrito casi todo o, si ningún texto lo dice, el que la presentación da por defecto.</summary>
    private string? Language() => _languages.Count > 0
        ? _languages.MaxBy(l => l.Value).Key
        : (string?)_presentation.Element(P + "defaultTextStyle")?.Element(A + "defPPr")?.Element(A + "defRPr")?.Attribute("lang");

    private static string? Target(PackageIndex index, XElement element) => (string?)element.Attribute(R + "id") is { } id ? index.Target(id) : null;

    private XElement? Part(string name) => PackageIndex.Entry(_zip, name) is { } entry ? XmlSpans.Load(PackageIndex.ReadText(_zip, entry)) : null;

    /// <summary>Relaciones de una parte, con sus imágenes en los recursos del documento.</summary>
    private PackageIndex IndexOf(string part)
    {
        var index = PackageIndex.ForPart(_zip, part);
        index.AddImages(_package, _zip, _resources);
        return index;
    }

    private ThemePart Theme(PackageIndex owner)
    {
        var name = owner.PartOfType("/theme") ?? string.Empty;
        if (!_themes.TryGetValue(name, out var theme))
        {
            _themes[name] = theme = name.Length == 0 ? new ThemePart(null, owner) : new ThemePart(Part(name), IndexOf(name));
        }

        return theme;
    }

    private DesignPart? Master(string name)
    {
        if (!_designs.TryGetValue(name, out var master) && Part(name) is { } root)
        {
            var index = IndexOf(name);
            var look = new SlideLook(Theme(index), root.Element(P + "clrMap"));
            (index.Theme, index.Styles) = (look.Colors, look.Theme.Styles);
            _designs[name] = master = new DesignPart(name, root, index, look, null);
        }

        return master;
    }

    private DesignPart? Layout(string name)
    {
        if (!_designs.TryGetValue(name, out var layout) && Part(name) is { } root)
        {
            var index = IndexOf(name);
            if (index.PartOfType("/slideMaster") is not { } part || Master(part) is not { } master)
            {
                return null;
            }

            var look = Override(root, master.Look);
            (index.Theme, index.Styles) = (look.Colors, look.Theme.Styles);
            _designs[name] = layout = new DesignPart(name, root, index, look, master);
        }

        return layout;
    }

    /// <summary>El aspecto heredado o, si la parte trae su mapa de colores, el suyo.</summary>
    private static SlideLook Override(XElement root, SlideLook inherited) =>
        root.Element(P + "clrMapOvr")?.Element(A + "overrideClrMapping") is { } map ? new SlideLook(inherited.Theme, map) : inherited;

    /// <summary>Lo que se ve detrás de los objetos de una diapositiva con esta maqueta.</summary>
    private SlideSheet Sheet(DesignPart layout)
    {
        if (!_sheets.TryGetValue(layout.Name, out var sheet))
        {
            var master = layout.Master!;
            var background = layout.Background is { } own ? layout.Look.Background(own, layout.Index, _source.Size.Width, _source.Size.Height)
                : master.Background is { } inherited ? layout.Look.Background(inherited, master.Index, _source.Size.Width, _source.Size.Height) : null;
            _sheets[layout.Name] = sheet = new SlideSheet(layout.Name, background, [.. layout.ShowsMaster ? Drawings(master) : [], .. Drawings(layout)]);
        }

        return sheet;
    }

    /// <summary>Los dibujos fijos de un patrón o de una maqueta: todo menos sus marcadores de posición.</summary>
    private List<Shape> Drawings(DesignPart design)
    {
        var context = new Context(null, design.Index, design.Look, design.Master is null ? null : design, design.Master ?? design);
        return [.. design.Objects.Where(e => PptxNames.Placeholder(e) is null).Select(e => ReadObject(e, context)).OfType<Shape>()];
    }

    /// <summary>La maqueta como diapositiva nueva: sus marcadores de posición vacíos, sin fecha, pie ni número, como PowerPoint.</summary>
    private SlideLayout NewSlide(DesignPart layout)
    {
        var context = new Context(null, layout.Index, layout.Look, layout, layout.Master!);
        var shapes = ImmutableArray.CreateBuilder<Shape>();
        foreach (var element in layout.Placeholders)
        {
            var placeholder = PptxNames.Placeholder(element)!;
            var role = PptxNames.Role(placeholder);
            if (role == SlideRole.Footer || ReadObject(element, context) is not { } read)
            {
                continue;
            }

            var levels = Levels(element, context);
            var name = (string?)PptxNames.NonVisual(element)?.Element(P + "cNvPr")?.Attribute("name") ?? string.Empty;
            shapes.Add(read with
            {
                Blocks = [new Paragraph(_styles.Style(levels, 0, role), [])],
                Source = new PlaceholderSource((string?)placeholder.Attribute("type"), (string?)placeholder.Attribute("idx"), name, (read.X, read.Y, read.Width, read.Height), levels, read),
            });
        }

        return new SlideLayout(layout.Name, (string?)layout.Root.Element(P + "cSld")?.Attribute("name") ?? Path.GetFileNameWithoutExtension(layout.Name), Sheet(layout), shapes.ToImmutable());
    }

    /// <summary>De dónde se lee un objeto: su parte y de quién hereda.</summary>
    /// <param name="Slide">Diapositiva, o <c>null</c> en un patrón o maqueta: sus objetos no se editan.</param>
    /// <param name="Number">Número que muestra la diapositiva.</param>
    /// <param name="Paper">Color del fondo, si es de uno solo.</param>
    private sealed record Context(SlidePart? Slide, PackageIndex Index, SlideLook Look, DesignPart? Layout, DesignPart Master, int Number = 0, string? Paper = null);

    private (Paragraph, PageSetup) ReadSlide(string name, int position)
    {
        var bytes = PackageIndex.ReadBytes(_zip, PackageIndex.Entry(_zip, name)!);
        string xml;
        using (var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
        {
            xml = reader.ReadToEnd();
        }

        var root = XmlSpans.LoadWithSpans(xml);
        foreach (var run in root.Descendants(A + "r"))
        {
            if ((string?)run.Element(A + "rPr")?.Attribute("lang") is { Length: > 0 } language)
            {
                _languages[language] = _languages.GetValueOrDefault(language) + ((string?)run.Element(A + "t") ?? string.Empty).Length;
            }
        }

        var index = IndexOf(name);
        var layout = index.PartOfType("/slideLayout") is { } part ? Layout(part) : null;
        var master = layout?.Master ?? (_index.PartOfType("/slideMaster") is { } first ? Master(first) : null)
            ?? throw new InvalidDataException("La presentación no tiene patrón de diapositivas.");
        var look = Override(root, layout?.Look ?? master.Look);
        (index.Theme, index.Styles) = (look.Colors, look.Theme.Styles);
        var slide = new SlidePart { Name = name, Xml = xml, HadBom = bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]), Root = root, Notes = index.PartOfType("/notesSlide") is { } notes ? NotesPart.Read(_zip, notes) : null };
        _source.Slides.Add(slide);
        var own = _source.Add(new SlideNode(slide, root));

        var number = position + (int)(Measures.Integer((string?)_presentation.Attribute("firstSlideNum")) ?? 1);
        var sheet = layout is null ? new SlideSheet(null, null, []) : Sheet(layout);
        if (root.Element(P + "cSld")?.Element(P + "bg") is { } background)
        {
            sheet = sheet with { Background = look.Background(background, index, _source.Size.Width, _source.Size.Height) };
        }

        if ((string?)root.Attribute("showMasterSp") is "0" or "false")
        {
            sheet = sheet with { Objects = [] };
        }

        if ((string?)root.Attribute("show") is "0" or "false")
        {
            sheet = sheet with { Hidden = true };
        }

        var context = new Context(slide, index, look, layout, master, number, sheet.Background is { Gradient: null, FillPicture: null } plain ? plain.Fill : null);
        var objects = new List<Inline>();
        foreach (var element in root.Element(P + "cSld")?.Element(P + "spTree")?.Elements() ?? [])
        {
            if (ReadObject(element, context) is not { Source: SlideNode node } read)
            {
                continue;
            }

            var shape = read with { X = default, Y = default, Floating = Slides.At(read.X, read.Y, objects.Count + 1) };
            node.Element = element; // Con todas sus alternativas, si las tiene.
            node.Snapshot = shape;
            slide.Objects.Add(node);

            // Una imagen sin giro ni contorno es una imagen del modelo: se recorta, se cambia y se redimensiona como en Word.
            Inline inline = shape is { Picture: { Length: > 0 } picture, IsPlainPicture: true, Role: SlideRole.None }
                && element == node.Drawn && element.Name == P + "pic"
                ? new Image(picture, shape.Width, shape.Height, shape.Floating, shape.Crop)
                : Slides.Place(shape);
            objects.Add(inline with { Origin = new Origin(node.Key, inline.Fingerprint) });
        }

        return (Slides.Anchor(objects, null) with { Origin = new Origin(own.Key, 0), Notes = slide.Notes?.Text is { Length: > 0 } text ? text : null }, Slides.Page(_source.Size.Width, _source.Size.Height, sheet));
    }

    /// <summary>Un objeto de una diapositiva, de una maqueta o de un patrón, con su posición; <c>null</c> si no se muestra.</summary>
    private Shape? ReadObject(XElement element, Context context)
    {
        var drawn = element.Name == Mc + "AlternateContent" ? Alternative(element) : element;
        if (drawn is null || drawn.Name.LocalName is not ("sp" or "pic" or "cxnSp" or "grpSp" or "graphicFrame"))
        {
            return null;
        }

        var shown = Inherit(drawn, context);
        var transform = Transform(shown);
        var (off, ext) = (transform?.Element(A + "off"), transform?.Element(A + "ext"));
        var (width, height) = (DrawingReader.Emu(ext, "cx") ?? default, DrawingReader.Emu(ext, "cy") ?? default);
        var reader = new DrawingReader(context.Look.Colors, context.Index.Picture, (e, s) => Finish(e, s, context), (e, w, h) => Frame(e, w, h, context), context.Look.Theme.Styles);
        var shape = shown.Name.LocalName switch
        {
            "pic" => reader.Picture(shown, width, height),
            "grpSp" => reader.Group(shown, width, height),
            "graphicFrame" => Frame(shown, width, height, context),
            _ => reader.Shape(shown, width, height),
        };
        return shape with { X = DrawingReader.Emu(off, "x") ?? default, Y = DrawingReader.Emu(off, "y") ?? default };
    }

    /// <summary>El <c>a:xfrm</c> de un objeto (<c>p:xfrm</c> en un marco).</summary>
    internal static XElement? Transform(XElement element) => element.Name.LocalName switch
    {
        "graphicFrame" => element.Element(P + "xfrm"),
        "grpSp" => element.Element(P + "grpSpPr")?.Element(A + "xfrm"),
        _ => element.Element(P + "spPr")?.Element(A + "xfrm"),
    };

    /// <summary>La alternativa que se muestra de un <c>mc:AlternateContent</c>: la primera que se entiende.</summary>
    private static XElement? Alternative(XElement content) =>
        content.Elements().SelectMany(e => e.Elements()).FirstOrDefault(e => e.Name.LocalName is "sp" or "pic" or "cxnSp" or "grpSp"
            || (e.Name.LocalName == "graphicFrame" && ((string?)e.Descendants(A + "graphicData").FirstOrDefault()?.Attribute("uri") is Charts.Uri or ExtendedCharts.Uri or DiagramDrawing.Uri or PptxNames.TableUri
                || e.Descendants(P + "pic").Any())));

    /// <summary>
    /// El objeto con lo que hereda de los marcadores de su maqueta y de su patrón: posición, contorno, relleno, línea y
    /// ajustes del texto. El resultado recuerda el original.
    /// </summary>
    private static XElement Inherit(XElement element, Context context)
    {
        if (PptxNames.Placeholder(element) is not { } placeholder || element.Name.LocalName is not ("sp" or "pic")
            || Ancestors(placeholder, context) is not { Count: > 0 } ancestors)
        {
            return element;
        }

        var merged = new XElement(element);
        merged.AddAnnotation(new Original(element));
        var properties = merged.Element(P + "spPr");
        if (properties is null)
        {
            merged.Add(properties = new XElement(P + "spPr"));
        }

        foreach (var ancestor in ancestors)
        {
            var inherited = ancestor.Element(P + "spPr");
            foreach (var group in PropertyGroups)
            {
                if (!properties.Elements().Any(e => group(e.Name.LocalName)) && inherited?.Elements().FirstOrDefault(e => group(e.Name.LocalName)) is { } value)
                {
                    properties.Add(new XElement(value));
                }
            }

            if (merged.Element(P + "txBody")?.Element(A + "bodyPr") is { } body && ancestor.Element(P + "txBody")?.Element(A + "bodyPr") is { } from)
            {
                foreach (var attribute in from.Attributes().Where(a => body.Attribute(a.Name) is null))
                {
                    body.Add(new XAttribute(attribute));
                }

                static bool Fits(XElement e) => e.Name.LocalName is "noAutofit" or "normAutofit" or "spAutoFit";
                if (!body.Elements().Any(Fits) && from.Elements().FirstOrDefault(Fits) is { } fit)
                {
                    body.Add(new XElement(fit));
                }
            }

            if (merged.Element(P + "style") is null && ancestor.Element(P + "style") is { } style)
            {
                properties.AddAfterSelf(new XElement(style));
            }
        }

        return merged;
    }

    private static readonly Func<string, bool>[] PropertyGroups =
    [
        n => n == "xfrm",
        n => n is "prstGeom" or "custGeom",
        n => n is "noFill" or "solidFill" or "gradFill" or "blipFill" or "pattFill" or "grpFill",
        n => n == "ln",
        n => n is "effectLst" or "effectDag",
        n => n == "scene3d",
        n => n == "sp3d",
    ];

    /// <summary>El elemento del archivo del que sale uno completado con lo que hereda.</summary>
    private sealed record Original(XElement Element);

    private static XElement OriginalOf(XElement element) => element.Annotation<Original>()?.Element ?? element;

    /// <summary>Los marcadores de los que hereda otro: el de la maqueta y el del patrón, en ese orden.</summary>
    private static List<XElement> Ancestors(XElement placeholder, Context context)
    {
        var ancestors = new List<XElement>();
        if (context.Layout?.Find(placeholder) is { } layout && PptxNames.Placeholder(layout) is var found && found != placeholder)
        {
            // Al leer la maqueta misma, el que encuentra es él.
            ancestors.Add(layout);
            placeholder = found!;
        }

        if (context.Master.Find(placeholder) is { } master)
        {
            ancestors.Add(master);
        }

        return ancestors;
    }

    /// <summary>Completa una forma, imagen o grupo con su papel, su texto y su elemento original.</summary>
    private Shape Finish(XElement element, Shape shape, Context context)
    {
        var original = OriginalOf(element);
        var placeholder = PptxNames.Placeholder(element);
        var role = PptxNames.Role(placeholder);
        if (shape.Picture is not null)
        {
            return Remember(shape with { Role = role }, original, context);
        }

        if (element.Name.LocalName == "grpSp" || (original.Element(P + "txBody") is null && placeholder is null))
        {
            return Remember(shape with { TextColor = null }, original, context, element.Name.LocalName == "sp" ? Levels(original, context) : null);
        }

        var levels = Levels(original, context);
        var body = original.Element(P + "txBody");
        var settings = element.Element(P + "txBody")?.Element(A + "bodyPr");
        return Remember(shape with
        {
            Role = role,
            TextColor = null, // Ya está en sus estilos.
            Blocks = body is null ? [] : ReadBody(body, levels, role, context),
            TextScale = (Measures.Integer((string?)settings?.Element(A + "normAutofit")?.Attribute("fontScale")) ?? 100_000) / 100_000.0,
            LineReduction = (Measures.Integer((string?)settings?.Element(A + "normAutofit")?.Attribute("lnSpcReduction")) ?? 0) / 100_000.0,
            Columns = (int)Math.Clamp(Measures.Integer((string?)settings?.Attribute("numCol")) ?? 1, 1, 16),
            ColumnGap = DrawingReader.Emu(settings, "spcCol") ?? default,
            CentersText = (string?)settings?.Attribute("anchorCtr") is "1" or "true",
            KeepsOuterSpacing = (string?)settings?.Attribute("spcFirstLastPara") is "1" or "true",
            NoWrap = (string?)settings?.Attribute("wrap") == "none",
            TextAngle = ((string?)settings?.Attribute("vert") switch { "vert" or "eaVert" => 90, "vert270" => 270, _ => 0 })
                + ((Measures.Integer((string?)settings?.Attribute("rot")) ?? 0) / 60_000.0),
        }, original, context, levels);
    }

    /// <summary>La forma con su elemento original, si es de una diapositiva.</summary>
    private Shape Remember(Shape shape, XElement original, Context context, TextLevel[]? levels = null)
    {
        if (context.Slide is not { } slide)
        {
            return shape;
        }

        var node = _source.Add(new SlideNode(slide, original) { Levels = levels });
        shape = shape with { Source = node };
        node.Snapshot = shape;
        return shape;
    }

    /// <summary>Un marco con una tabla, un gráfico, un SmartArt o un objeto incrustado, del que se ve su imagen.</summary>
    private Shape Frame(XElement frame, Length width, Length height, Context context)
    {
        var data = frame.Element(A + "graphic")?.Element(A + "graphicData");
        var shape = new Shape(width, height, []) { Line = null, Fill = null, Role = PptxNames.Role(PptxNames.Placeholder(frame)) };
        switch ((string?)data?.Attribute("uri"))
        {
            case PptxNames.TableUri when data!.Element(A + "tbl") is { } table:
                shape = shape with { Blocks = [ReadTable(table, context)], PaddingLeft = default, PaddingTop = default, PaddingRight = default, PaddingBottom = default };
                break;
            case Charts.Uri when (string?)data!.Elements().FirstOrDefault()?.Attribute(R + "id") is { } id:
                shape = shape with { Chart = context.Index.Chart(id) };
                break;
            case ExtendedCharts.Uri when (string?)data!.Elements().FirstOrDefault()?.Attribute(R + "id") is { } id:
                // Si es de una clase que no se dibuja, se ve la imagen que el archivo guarda para quien no los conoce.
                shape = context.Index.Chart(id) is { } chart ? shape with { Chart = chart }
                    : frame.Parent?.Parent?.Elements().LastOrDefault(e => e.Name.LocalName == "Fallback")?.Descendants(P + "pic").FirstOrDefault() is { } reserve
                        ? new DrawingReader(context.Look.Colors, context.Index.Picture, (_, s) => s).Picture(reserve, width, height) with { Role = shape.Role }
                        : shape;
                break;
            case DiagramDrawing.Uri when data!.Elements().FirstOrDefault() is { } relations:
                shape = shape with { Diagram = Diagram(relations, width, height, context) };
                break;
            default:
                if (data?.Descendants(P + "pic").FirstOrDefault() is { } picture)
                {
                    shape = new DrawingReader(context.Look.Colors, context.Index.Picture, (_, s) => s).Picture(picture, width, height) with { Role = shape.Role };
                }

                break;
        }

        return Remember(shape, frame, context);
    }
}
