using System.Collections.Immutable;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.Pptx;

/// <content>Los SmartArt: el dibujo que guarda PowerPoint o, si no lo trae, el que se compone con su diseño.</content>
internal sealed partial class PptxReader
{
    private ImmutableArray<Shape> Diagram(XElement relations, Length width, Length height, Context context)
    {
        if ((string?)relations.Attribute(R + "dm") is not { } id)
        {
            return [];
        }

        XElement? Load(string name) => (string?)relations.Attribute(R + name) is { } relation && context.Index.Target(relation) is { } part ? Part(part) : null;
        XElement? drawing;
        if (context.Index.DiagramParts(id) is { } parts)
        {
            using var reader = XmlReader.Create(new MemoryStream(parts.Drawing), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            drawing = XElement.Load(reader);
        }
        else
        {
            drawing = Load("dm") is { } data && Load("lo") is { } layout && Load("cs") is { } colors && Load("qs") is { } styles
                ? DiagramComposer.Compose(data, layout, colors, styles, context.Look.Colors, width.Points, height.Points)
                : null;
        }

        // Su texto es de otra parte y no se escribe con la diapositiva.
        var own = context with { Slide = null };
        return drawing is null ? [] : [.. DiagramDrawing.Read(drawing, context.Look.Colors, context.Look.Theme.Styles).Zip(DiagramDrawing.Shapes(drawing), (shape, element) => WithText(shape, element, own))];
    }

    /// <summary>La forma de un SmartArt con su texto como lo escribe PowerPoint: viñetas, espacios, márgenes y su caja.</summary>
    private Shape WithText(Shape shape, XElement element, Context context)
    {
        if (element.Elements().FirstOrDefault(e => e.Name.LocalName == "txBody") is not { } body || !body.Descendants(A + "t").Any())
        {
            return shape with { Blocks = [] };
        }

        var look = context.Look.Text;
        var levels = Over(Referenced(Defaults(context.Look), element, look), body.Element(A + "lstStyle"), look);
        shape = shape with { TextColor = null, Blocks = ReadBody(body, levels, SlideRole.None, context) };
        if (((string?)element.Attribute(DiagramComposer.FitAttribute))?.Split(' ', 4) is [var largest, var margin, var inset, var group])
        {
            return shape with { Fit = new TextFit(group, double.Parse(largest, CultureInfo.InvariantCulture), double.Parse(margin, CultureInfo.InvariantCulture), double.Parse(inset, CultureInfo.InvariantCulture)) };
        }

        // La caja del texto puede ser menor que la forma; en una girada, sus márgenes son los del texto derecho.
        var (left, top, right, bottom) = (shape.PaddingLeft.Emu, shape.PaddingTop.Emu, shape.PaddingRight.Emu, shape.PaddingBottom.Emu);
        var turn = ((shape.TextAngle % 360) + 360) % 360;
        var turned = Math.Abs((turn % 180) - 90) < 45;
        var box = element.Elements().FirstOrDefault(e => e.Name.LocalName == "txXfrm");
        var (off, ext) = (box?.Element(A + "off"), box?.Element(A + "ext"));
        if (shape.Geometry != ShapeGeometry.Ellipse && DrawingReader.Emu(off, "x") is { } x && DrawingReader.Emu(off, "y") is { } y
            && DrawingReader.Emu(ext, "cx") is { } wide && DrawingReader.Emu(ext, "cy") is { } tall)
        {
            var (areaWidth, areaHeight) = turned ? (shape.Height.Emu, shape.Width.Emu) : (shape.Width.Emu, shape.Height.Emu);
            var (dx, dy) = (x.Emu - (shape.X.Emu + ((shape.Width.Emu - areaWidth) / 2)), y.Emu - (shape.Y.Emu + ((shape.Height.Emu - areaHeight) / 2)));
            (left, top, right, bottom) = (left + dx, top + dy, right + areaWidth - wide.Emu - dx, bottom + areaHeight - tall.Emu - dy);
        }

        (left, top, right, bottom) = !turned ? (left, top, right, bottom) : turn < 180 ? (bottom, left, top, right) : (top, right, bottom, left);
        return shape with { PaddingLeft = new Length(left), PaddingTop = new Length(top), PaddingRight = new Length(right), PaddingBottom = new Length(bottom) };
    }
}
