using System.Collections.Immutable;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.OpenXml;

/// <summary>
/// El dibujo que Office guarda de un SmartArt (<c>dsp:drawing</c>): sus formas en su sitio dentro del marco del diagrama y
/// con su texto, para mostrarlo. El diagrama mismo queda en el archivo.
/// </summary>
internal static class DiagramDrawing
{
    /// <summary>El <c>a:graphicData/@uri</c> de un SmartArt.</summary>
    public const string Uri = "http://schemas.openxmlformats.org/drawingml/2006/diagram";

    private static readonly XNamespace Dsp = "http://schemas.microsoft.com/office/drawing/2008/diagram";
    private static readonly XNamespace A = OfficeNames.Drawing;

    /// <summary>Las formas del dibujo que se leen como formas del modelo: las que tienen tamaño, en su orden.</summary>
    public static IEnumerable<XElement> Shapes(XElement drawing) =>
        drawing.Descendants(Dsp + "sp").Where(sp => sp.Element(Dsp + "spPr")?.Element(A + "xfrm")?.Element(A + "ext") is { } ext && ext.Attribute("cx") is not null && ext.Attribute("cy") is not null);

    /// <summary>Las formas de <see cref="Shapes"/>, con el texto sin poder cambiarse: quien entiende los datos del diagrama lo permite.</summary>
    public static ImmutableArray<Shape> Read(XElement root, IReadOnlyDictionary<string, string> theme, DrawingStyles? styles = null)
    {
        var read = new DrawingReader(theme, (_, _) => null, (_, shape) => shape, styles: styles);
        var shapes = ImmutableArray.CreateBuilder<Shape>();
        foreach (var sp in Shapes(root))
        {
            var transform = sp.Element(Dsp + "spPr")?.Element(A + "xfrm");
            var width = DrawingReader.Emu(transform?.Element(A + "ext"), "cx") ?? default;
            var height = DrawingReader.Emu(transform?.Element(A + "ext"), "cy") ?? default;

            var body = sp.Element(Dsp + "txBody");
            var shape = read.Shape(sp, width, height);
            var blocks = (body?.Elements(A + "p") ?? []).Select(p => (Block)new Paragraph(null, [.. p.Elements(A + "r").Select(r =>
                new TextRun(r.Element(A + "t")?.Value ?? string.Empty, new RunFormat(
                    Bold: (string?)r.Element(A + "rPr")?.Attribute("b") is "1" or "true",
                    Italic: (string?)r.Element(A + "rPr")?.Attribute("i") is "1" or "true",
                    Size: Measures.Integer((string?)r.Element(A + "rPr")?.Attribute("sz")) is { } size ? size / 100.0 : null)))])
            {
                Alignment = (string?)p.Element(A + "pPr")?.Attribute("algn") switch
                {
                    "ctr" => ParagraphAlignment.Center,
                    "r" => ParagraphAlignment.Right,
                    _ => null,
                },
            }).Where(p => p.PlainText.Length > 0).ToImmutableArray();
            shapes.Add(shape with
            {
                Blocks = blocks,
                X = DrawingReader.Emu(transform?.Element(A + "off"), "x") ?? default,
                Y = DrawingReader.Emu(transform?.Element(A + "off"), "y") ?? default,
                TextAnchor = blocks.IsEmpty ? shape.TextAnchor : ShapeTextAnchor.Center,
                TextAngle = ((Measures.Integer((string?)sp.Element(Dsp + "txXfrm")?.Attribute("rot")) ?? 0) / 60_000.0) % 360,
                TextLocked = true,
            });
        }

        return shapes.ToImmutable();
    }
}
