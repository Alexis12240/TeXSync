using System.Collections.Immutable;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.OpenXml;

/// <summary>
/// Lector de DrawingML común a Word y PowerPoint: contorno, relleno, línea, colores (directos, del tema o del estilo de
/// la forma), márgenes del texto, imágenes y grupos anidados. Los elementos de los dos formatos se llaman casi igual
/// (<c>wps:wsp</c> y <c>p:sp</c>, <c>wpg:grpSp</c> y <c>p:grpSp</c>), así que se leen por su nombre local.
/// </summary>
/// <param name="theme">Colores del tema en RGB. <c>tx1</c>, <c>bg1</c>... y <c>phClr</c> mandan si están; si no, son los de siempre.</param>
/// <param name="picture">Recurso al que apunta una relación (<c>r:embed</c> de una imagen).</param>
/// <param name="finish">Completa una forma leída con lo propio del formato: su texto y su elemento original.</param>
/// <param name="frame">Lee un <c>graphicFrame</c> dentro de un grupo; sin esto, no se muestra.</param>
/// <param name="styles">Estilos de formato del tema, a los que apunta el estilo de una forma.</param>
internal sealed partial class DrawingReader(
    IReadOnlyDictionary<string, string> theme,
    Func<string, string?, string?> picture,
    Func<XElement, Shape, Shape> finish,
    Func<XElement, Length, Length, Shape?>? frame = null,
    DrawingStyles? styles = null)
{
    private static readonly XNamespace A = OfficeNames.Drawing;

    /// <summary>Grosor de contorno de cada estilo de línea del tema de Office (<c>a:lnRef idx</c> 1, 2 y 3), en EMU, si no hay tema.</summary>
    private static readonly long[] ThemeLineWidths = [6350, 12700, 19050];

    /// <summary>Relleno del grupo en el que está la forma que se lee (<c>a:grpFill</c>).</summary>
    private Filling? _group;

    /// <summary>Hijo por su nombre local, del espacio de nombres de su padre (o de DrawingML).</summary>
    public static XElement? Part(XElement? parent, string name, bool drawing = false) => parent?.Element((drawing ? A : parent.Name.Namespace) + name);

    /// <summary>Un ángulo en [0, 360).</summary>
    public static double Degrees(double angle) => ((angle % 360) + 360) % 360;

    public static Length? Emu(XElement? element, string attribute) =>
        Measures.Integer((string?)element?.Attribute(attribute)) is { } value ? new Length(value) : null;

    private static Length Round(double emu) => new((long)Math.Round(emu));

    /// <summary>Una forma con su caja de <paramref name="width"/> por <paramref name="height"/>.</summary>
    public Shape Shape(XElement element, Length width, Length height)
    {
        var properties = Part(element, "spPr");
        var style = Part(element, "style");
        var transform = properties?.Element(A + "xfrm");
        var body = Part(element, "bodyPr") ?? Part(Part(element, "txBody"), "bodyPr", drawing: true);
        var shape = Contour(new Shape(width, height, []), properties);
        shape = Filled(shape, DrawingWriter.IsLine(shape) ? null : FillOf(properties, style));
        shape = Lined(shape, properties?.Element(A + "ln"), style?.Element(A + "lnRef")) with
        {
            Effects = EffectsOf(properties, style?.Element(A + "effectRef")),
            Rotation = Turn(transform),
            FlipHorizontal = On(transform?.Attribute("flipH")),
            FlipVertical = On(transform?.Attribute("flipV")),
            TextColor = Color(style?.Element(A + "fontRef")?.Elements().FirstOrDefault()),
            TextAnchor = (string?)body?.Attribute("anchor") switch
            {
                "ctr" => ShapeTextAnchor.Center,
                "b" => ShapeTextAnchor.Bottom,
                _ => ShapeTextAnchor.Top,
            },
            TextAngle = (string?)body?.Attribute("vert") switch { "vert" or "eaVert" => 90, "vert270" => 270, _ => 0 },
            Warp = Warp(body?.Element(A + "prstTxWarp")),
            WarpCurves = ShapeGeometries.Custom(PresetShapes.Custom(body?.Element(A + "prstTxWarp")), width, height),
            WarpAdjusts = [.. (body?.Element(A + "prstTxWarp")?.Element(A + "avLst")?.Elements(A + "gd") ?? [])
                .Select(g => Measures.Integer(((string?)g.Attribute("fmla"))?.Replace("val ", string.Empty, StringComparison.Ordinal))).OfType<long>()],
            PaddingLeft = Emu(body, "lIns") ?? Length.FromInches(0.1),
            PaddingTop = Emu(body, "tIns") ?? Length.FromInches(0.05),
            PaddingRight = Emu(body, "rIns") ?? Length.FromInches(0.1),
            PaddingBottom = Emu(body, "bIns") ?? Length.FromInches(0.05),
        };

        return finish(element, shape);
    }

    /// <summary>
    /// Un grupo: cada forma, imagen o grupo de dentro se coloca y se escala del sistema de coordenadas del grupo
    /// (<c>a:chOff</c>, <c>a:chExt</c>) a la caja que ocupa el grupo, de <paramref name="width"/> por
    /// <paramref name="height"/>. Lo demás (un gráfico, un lienzo) se conserva sin mostrarse.
    /// </summary>
    public Shape Group(XElement group, Length width, Length height)
    {
        var transform = Part(group, "grpSpPr")?.Element(A + "xfrm");
        var childOffset = transform?.Element(A + "chOff");
        var childExtent = transform?.Element(A + "chExt");
        var (ox, oy) = (Emu(childOffset, "x")?.Emu ?? 0, Emu(childOffset, "y")?.Emu ?? 0);
        var sx = Emu(childExtent, "cx") is { Emu: > 0 } ex ? width.Emu / (double)ex.Emu : 1;
        var sy = Emu(childExtent, "cy") is { Emu: > 0 } ey ? height.Emu / (double)ey.Emu : 1;

        var outer = _group;
        _group = FillOf(Part(group, "grpSpPr"), null) ?? outer;
        var children = ImmutableArray.CreateBuilder<Shape>();
        foreach (var child in group.Elements())
        {
            var kind = child.Name.LocalName;
            if (kind is not ("wsp" or "sp" or "cxnSp" or "pic" or "grpSp" or "graphicFrame"))
            {
                continue;
            }

            var own = Part(child, kind == "grpSp" ? "grpSpPr" : "spPr")?.Element(A + "xfrm") ?? Part(child, "xfrm");
            var off = own?.Element(A + "off");
            var ext = own?.Element(A + "ext");
            var (x, y) = (((Emu(off, "x")?.Emu ?? 0) - ox) * sx, ((Emu(off, "y")?.Emu ?? 0) - oy) * sy);
            var (w, h) = (Round((Emu(ext, "cx")?.Emu ?? 0) * sx), Round((Emu(ext, "cy")?.Emu ?? 0) * sy));
            var part = kind switch
            {
                "pic" => Picture(child, w, h),
                "grpSp" => Group(child, w, h) is { Children.IsEmpty: false } nested ? nested : null,
                "graphicFrame" => frame?.Invoke(child, w, h),
                _ => Shape(child, w, h),
            };
            if (part is not null)
            {
                children.Add(part with { X = Round(x), Y = Round(y) });
            }
        }

        _group = outer;
        var shape = new Shape(width, height, []) { Children = children.ToImmutable(), Line = null, Fill = null, Rotation = Turn(transform) };
        return finish(group, shape);
    }

    /// <summary>Una imagen con su recorte, su contorno, su línea, sus efectos y sus correcciones de color.</summary>
    public Shape Picture(XElement pic, Length width, Length height)
    {
        var fill = Part(pic, "blipFill");
        var blip = fill?.Element(A + "blip");
        var properties = Part(pic, "spPr");
        var transform = properties?.Element(A + "xfrm");
        var embed = (string?)blip?.Attribute(XName.Get("embed", OfficeNames.Relationships));
        var shape = Filled(Contour(new Shape(width, height, []), properties), FillOf(properties, null));
        shape = Lined(shape, properties?.Element(A + "ln"), Part(pic, "style")?.Element(A + "lnRef")) with
        {
            Picture = (embed is null ? null : picture(embed, BlipLink.VectorId(blip))) ?? string.Empty,
            Crop = Crop(fill?.Element(A + "srcRect")),
            PictureLook = LookOf(blip),
            Effects = EffectsOf(properties, Part(pic, "style")?.Element(A + "effectRef")),
            Rotation = Turn(transform),
            FlipHorizontal = On(transform?.Attribute("flipH")),
            FlipVertical = On(transform?.Attribute("flipV")),
            TextBox = null,
        };
        return finish(pic, shape);
    }

    /// <summary>Giro de un <c>a:xfrm</c>, en grados.</summary>
    private static double Turn(XElement? transform) => Degrees((Measures.Integer((string?)transform?.Attribute("rot")) ?? 0) / 60_000.0);

    /// <summary>El curvado de un <c>a:prstTxWarp</c>. Se llaman igual que en el modelo, con <c>text</c> delante.</summary>
    private static TextWarp Warp(XElement? warp) => (string?)warp?.Attribute("prst") switch
    {
        "textWave1" => TextWarp.Wave,
        { } name when name.StartsWith("text", StringComparison.Ordinal) && Enum.TryParse<TextWarp>(name.AsSpan(4), out var known) => known,
        _ => TextWarp.None,
    };

    private static ShapeGeometry Geometry(string? preset) => preset switch
    {
        "roundRect" or "flowChartAlternateProcess" => ShapeGeometry.RoundedRectangle,
        "ellipse" or "flowChartConnector" => ShapeGeometry.Ellipse,
        "triangle" or "flowChartExtract" => ShapeGeometry.Triangle,
        "rtTriangle" => ShapeGeometry.RightTriangle,
        "diamond" or "flowChartDecision" => ShapeGeometry.Diamond,
        "rightArrow" => ShapeGeometry.RightArrow,
        "leftArrow" => ShapeGeometry.LeftArrow,
        "upArrow" => ShapeGeometry.UpArrow,
        "downArrow" => ShapeGeometry.DownArrow,
        "pentagon" => ShapeGeometry.Pentagon,
        "hexagon" or "flowChartPreparation" => ShapeGeometry.Hexagon,
        "octagon" => ShapeGeometry.Octagon,
        "parallelogram" => ShapeGeometry.Parallelogram,
        "flowChartInputOutput" => ShapeGeometry.FlowchartData,
        "trapezoid" => ShapeGeometry.Trapezoid,
        "plus" => ShapeGeometry.Plus,
        "star4" => ShapeGeometry.Star4,
        "star5" => ShapeGeometry.Star5,
        "star6" => ShapeGeometry.Star6,
        "heart" => ShapeGeometry.Heart,
        "wedgeRectCallout" => ShapeGeometry.RectangularCallout,
        "wedgeRoundRectCallout" => ShapeGeometry.RoundedCallout,
        "wedgeEllipseCallout" => ShapeGeometry.OvalCallout,
        "flowChartTerminator" => ShapeGeometry.FlowchartTerminator,
        "flowChartDocument" => ShapeGeometry.FlowchartDocument,
        "flowChartPredefinedProcess" => ShapeGeometry.FlowchartPredefinedProcess,
        "flowChartManualInput" => ShapeGeometry.FlowchartManualInput,
        not null when preset == "line" || preset.Contains("Connector", StringComparison.Ordinal) => ShapeGeometry.Line,
        _ => ShapeGeometry.Rectangle,
    };

    private static bool On(XAttribute? attribute) => (string?)attribute is "1" or "true";

    /// <summary>Color de DrawingML en RGB, con sus modificadores; <c>null</c> si no se entiende o es transparente del todo.</summary>
    public string? Color(XElement? element) => PaintOf(element) is { Opacity: > 0 } paint ? paint.Rgb : null;
}
