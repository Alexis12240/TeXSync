using System.Collections.Immutable;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TeXSync.Model;
using D = DocumentFormat.OpenXml.Drawing;
using S = DocumentFormat.OpenXml.Presentation;

namespace TeXSync.Formats.Pptx;

/// <summary>
/// Escribe una diapositiva. Los objetos que no cambian se copian del texto original; en los demás se cambia solo lo
/// editado (su caja, su relleno, un párrafo...) y el resto de su XML queda igual.
/// </summary>
internal sealed partial class SlideWriter
{
    private static readonly XNamespace P = PptxNames.Main;
    private static readonly XNamespace A = OfficeNames.Drawing;
    private static readonly XNamespace R = OfficeNames.Relationships;

    /// <summary>Marca de una relación ya creada en la diapositiva de destino mientras se copia un objeto de otra.</summary>
    private const string NewRelation = "destino:";

    private readonly Document _document;
    private readonly PptxSource _source;
    private readonly ZipArchive _input;
    private readonly NewParts _parts;

    /// <summary>La diapositiva original de la que sale esta; <c>null</c> si es nueva.</summary>
    private readonly SlidePart? _part;

    /// <summary>La copia de una diapositiva que sigue en la presentación: sus gráficos editados no pueden cambiar los de la otra.</summary>
    private readonly bool _copy;

    /// <summary>De qué diapositiva se está copiando el texto: la misma, u otra al pegar o mover un objeto.</summary>
    private SlidePart? _from;

    /// <summary>Estilos cambiados desde que se abrió la presentación.</summary>
    private readonly IReadOnlySet<string> _restyled;

    private int _lastId;

    public SlideWriter(Document document, PptxSource source, ZipArchive input, NewParts parts, SlidePart? part, bool copy, IReadOnlySet<string> restyled)
    {
        (_document, _source, _input, _parts, _part, _copy, _restyled) = (document, source, input, parts, part, copy, restyled);
        _from = part;
        _lastId = part?.Root.Descendants().Where(e => e.Name.LocalName == "cNvPr").Select(e => (int)(Measures.Integer((string?)e.Attribute("id")) ?? 0)).DefaultIfEmpty(1).Max() ?? 1;
    }

    /// <summary>Gráficos editados de esta diapositiva, por su parte.</summary>
    public Dictionary<string, Chart> Charts { get; } = new(StringComparer.Ordinal);

    /// <summary>El fondo propio de una diapositiva nueva; <c>null</c> si es el de su maqueta.</summary>
    public Shape? Background { get; init; }

    private string Backdrop() => Background is { } own ? $"<p:bg><p:bgPr>{DrawingWriter.Fill(own, PictureLink)}<a:effectLst/></p:bgPr></p:bg>" : string.Empty;

    /// <summary>El XML de la diapositiva con los objetos de su ancla.</summary>
    public string Write(Paragraph anchor)
    {
        var objects = Objects(anchor);
        var used = new HashSet<SlideNode>();
        var items = new List<(SlideNode? Node, string Text)>();
        foreach (var inline in objects)
        {
            var shape = Slides.AsShape(inline)!;
            var node = (inline is Image ? _source.Find(inline) : null) ?? _source.Find(shape);
            if (node is not null && node.Part == _part && _part!.Objects.Contains(node) && used.Add(node))
            {
                items.Add((node, Existing(node, shape)));
            }
            else
            {
                items.Add((null, node is not null && inline is not Image ? Clone(node, shape) : New(shape)));
            }
        }

        if (_part is null)
        {
            return $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n<p:sld xmlns:a=\"{A}\" xmlns:r=\"{R}\" xmlns:p=\"{P}\"><p:cSld>{Backdrop()}<p:spTree>"
                + "<p:nvGrpSpPr><p:cNvPr id=\"1\" name=\"\"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"0\" cy=\"0\"/><a:chOff x=\"0\" y=\"0\"/><a:chExt cx=\"0\" cy=\"0\"/></a:xfrm></p:grpSpPr>"
                + string.Concat(items.Select(i => i.Text)) + "</p:spTree></p:cSld><p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sld>";
        }

        return Assemble(items, used);
    }

    /// <summary>Los objetos de la diapositiva por orden de apilado. Lo escrito o pegado en el ancla va en un cuadro de texto.</summary>
    private static List<Inline> Objects(Paragraph anchor)
    {
        var objects = anchor.Inlines.Where(i => Slides.AsShape(i) is not null)
            .OrderBy(i => Slides.AsShape(i)!.Floating?.Order ?? long.MaxValue).ToList();
        var loose = anchor.Inlines.Where(i => Slides.AsShape(i) is null && (i.PlainText.Trim().Length > 0 || i is Equation)).ToImmutableArray();
        if (!loose.IsEmpty)
        {
            objects.Add(Slides.Place(new Shape(Length.FromInches(4), Length.FromInches(0.5), [new Paragraph(null, loose)]) { Line = null, Fill = null, Floating = Slides.At(Length.FromInches(0.5), Length.FromInches(0.5), long.MaxValue) }));
        }

        return objects;
    }

    /// <summary>Coloca los objetos: los que siguen, en sus sitios (cambiados si se reordenaron); los nuevos, tras el que los precede.</summary>
    private string Assemble(List<(SlideNode? Node, string Text)> items, HashSet<SlideNode> used)
    {
        var xml = _part!.Xml;
        var edits = new TextEdits(xml);
        var slots = _part.Objects.Where(used.Contains).ToList();
        var texts = new List<StringBuilder> { new() }; // El primero, lo que va antes de todos.
        foreach (var (node, text) in items)
        {
            if (node is not null)
            {
                texts.Add(new StringBuilder());
            }

            texts[^1].Append(text);
        }

        for (var k = 0; k < slots.Count; k++)
        {
            edits.Replace(slots[k].Element, (k == 0 ? texts[0].ToString() : string.Empty) + texts[k + 1]);
        }

        var tree = _part.Root.Element(P + "cSld")!.Element(P + "spTree")!;
        if (slots.Count == 0 && texts[0].Length > 0)
        {
            var at = tree.Element(P + "extLst") is { } extensions ? XmlSpans.Of(extensions).Start : XmlSpans.Of(tree).CloseStart;
            edits.Replace(at, at, texts[0].ToString());
        }

        var removed = _part.Objects.Except(slots).ToList();
        foreach (var node in removed)
        {
            edits.Replace(node.Element, string.Empty);
        }

        if (removed.Count > 0 && _part.Root.Element(P + "timing") is { } timing)
        {
            var ids = removed.SelectMany(n => n.Element.DescendantsAndSelf()).Where(e => e.Name.LocalName == "cNvPr").Select(e => (string?)e.Attribute("id")).OfType<string>().ToHashSet(StringComparer.Ordinal);
            if (timing.Descendants().Any(e => (string?)e.Attribute("spid") is { } id && ids.Contains(id)))
            {
                edits.Replace(timing, Timing(timing, ids));
            }
        }

        return edits.Apply(0, xml.Length);
    }

    /// <summary>
    /// Las animaciones sin las de los objetos borrados: PowerPoint repara el archivo si una se refiere a un objeto que no
    /// está. Con cada efecto se van los contenedores que deja vacíos.
    /// </summary>
    private static string Timing(XElement original, HashSet<string> ids)
    {
        var timing = Fragments.Copy(original);
        while (timing.Descendants().FirstOrDefault(e => (string?)e.Attribute("spid") is { } id && ids.Contains(id)) is { } target)
        {
            // El efecto entero (p:par con su p:cTn presetClass) o, si no lo hay, la acción o la línea de la lista de construcción.
            var effect = target.Ancestors(P + "par").FirstOrDefault(p => p.Element(P + "cTn")?.Attribute("presetClass") is not null)
                ?? target.AncestorsAndSelf().LastOrDefault(e => e.Parent?.Name.LocalName is "childTnLst" or "bldLst") ?? timing;
            while (effect.Parent is { } parent && effect != timing)
            {
                effect.Remove();
                if (parent.HasElements)
                {
                    break;
                }

                // Una lista vacía no es válida: se quita con el nodo de tiempo que la tenía.
                effect = parent.Name.LocalName == "bldLst" ? parent : parent.Ancestors().FirstOrDefault(e => e.Name.LocalName is "par" or "seq" or "excl") ?? timing;
            }

            if (effect == timing || timing.Element(P + "tnLst") is not { HasElements: true })
            {
                return string.Empty;
            }
        }

        return Fragments.Write(timing, original.Parent!);
    }

    /// <summary>Un objeto que ya estaba: su texto con los cambios.</summary>
    private string Existing(SlideNode node, Shape shape)
    {
        var span = XmlSpans.Of(node.Element);
        var before = (Shape)node.Snapshot!;
        if (Equals(before, shape) && _restyled.Count == 0)
        {
            return _from!.Xml[span.Start..span.End];
        }

        var edits = new TextEdits(_from!.Xml);
        var (x, y) = Position(shape);
        var (oldX, oldY) = Position(before);
        var box = (x, y, shape.Width, shape.Height, shape.Rotation, shape.FlipHorizontal, shape.FlipVertical);
        if (box != (oldX, oldY, before.Width, before.Height, before.Rotation, before.FlipHorizontal, before.FlipVertical))
        {
            // En todas las alternativas, para que se vea igual en cualquier versión de PowerPoint.
            foreach (var drawn in node.Element == node.Drawn ? [node.Drawn] : node.Element.Elements().SelectMany(e => e.Elements()).Where(e => PptxReader.Transform(e) is not null || e == node.Drawn))
            {
                Place(drawn, shape, x, y, edits);
            }
        }

        Contents(node, before, shape, edits);
        var text = edits.Apply(span.Start, span.End);
        if (node.Element == node.Drawn)
        {
            return Alternative(text);
        }

        // La otra alternativa (una imagen para versiones antiguas) ya no es lo que se ve.
        if (node.Drawn.Parent?.Name.LocalName == "Choice" && node.Element.Elements().FirstOrDefault(e => e.Name.LocalName == "Fallback") is { HasElements: true } fallback
            && (before.TextFingerprint != shape.TextFingerprint || before.Fill != shape.Fill))
        {
            edits.Replace(XmlSpans.Of(fallback).OpenEnd, XmlSpans.Of(fallback).CloseStart, string.Empty);
            text = edits.Apply(span.Start, span.End);
        }

        return text;
    }

    /// <summary>PowerPoint guarda una forma con ecuaciones como alternativa para las versiones que las entienden (2010 en adelante).</summary>
    private static string Alternative(string text) => !text.Contains("<a14:m ", StringComparison.Ordinal) || text.StartsWith("<mc:", StringComparison.Ordinal) ? text
        : $"<mc:AlternateContent xmlns:mc=\"{PptxNames.Compatibility}\"><mc:Choice xmlns:a14=\"{Math2010}\" Requires=\"a14\">{text}</mc:Choice><mc:Fallback>{InWords(text)}</mc:Fallback></mc:AlternateContent>";

    /// <summary>La forma con sus ecuaciones escritas en una línea: sin ella, LibreOffice y otros programas no enseñan ni su texto.</summary>
    private static string InWords(string text) => Equations().Replace(text, m => new XElement("t", Linear(XElement.Parse(m.Value))).ToString(SaveOptions.DisableFormatting) is var line
        ? "<a:r><a:t>" + line["<t>".Length..^"</t>".Length] + "</a:t></a:r>" : string.Empty);

    /// <summary>Una ecuación en una línea, como en un teclado: <c>(a+b)/2</c>, <c>x_i</c>, <c>√(x)</c>.</summary>
    private static string Linear(XElement math)
    {
        string Part(string name) => string.Concat(math.Elements().Where(e => e.Name.LocalName == name).Select(Linear));
        string Grouped(string name) => Part(name) is { Length: > 1 } part ? "(" + part + ")" : Part(name);
        string Mark(string name, string otherwise) => math.Descendants().FirstOrDefault(e => e.Name.LocalName == name && e.Parent?.Parent == math)?.Attributes().FirstOrDefault(a => a.Name.LocalName == "val")?.Value ?? otherwise;
        string Script(string mark, string name) => Part(name).Length > 0 ? mark + Grouped(name) : string.Empty;
        return math.Name.LocalName switch
        {
            "t" => math.Value,
            "f" => Grouped("num") + "/" + Grouped("den"),
            "nary" => Mark("chr", "∫") + Script("_", "sub") + Script("^", "sup") + " " + Part("e"),
            "sSub" or "sSup" or "sSubSup" => Part("e") + Script("_", "sub") + Script("^", "sup"),
            "rad" => Part("deg") + "√(" + Part("e") + ")",
            "d" => Mark("begChr", "(") + string.Join(", ", math.Elements().Where(e => e.Name.LocalName == "e").Select(Linear)) + Mark("endChr", ")"),
            _ => string.Concat(math.Elements().Select(Linear)),
        };
    }

    [GeneratedRegex("<a14:m .*?</a14:m>", RegexOptions.Singleline)]
    private static partial Regex Equations();

    /// <summary>Esquina del objeto en la diapositiva o en su grupo.</summary>
    private (Length X, Length Y) Position(Shape shape)
    {
        if (shape.Floating is not { } floating)
        {
            return (shape.X, shape.Y);
        }

        var page = _document.Page ?? PageSetup.Default;
        return (Axis(floating.OffsetX, floating.AlignX, page.Width, shape.Width), Axis(floating.OffsetY, floating.AlignY, page.Height, shape.Height));

        static Length Axis(Length? offset, PositionAlignment alignment, Length page, Length size) => alignment switch
        {
            PositionAlignment.Center => new Length((page.Emu - size.Emu) / 2),
            PositionAlignment.End or PositionAlignment.Outside => new Length(page.Emu - size.Emu),
            PositionAlignment.Start or PositionAlignment.Inside => default,
            _ => offset ?? default,
        };
    }

    /// <summary>Cambia la caja de un objeto; si la heredaba de la maqueta, la pone.</summary>
    private static void Place(XElement drawn, Shape shape, Length x, Length y, TextEdits edits)
    {
        if (PptxReader.Transform(drawn) is { } transform)
        {
            var copy = Fragments.Copy(transform);
            copy.SetAttributeValue("rot", shape.Rotation == 0 ? null : (long)Math.Round(shape.Rotation * 60_000));
            copy.SetAttributeValue("flipH", shape.FlipHorizontal ? "1" : null);
            copy.SetAttributeValue("flipV", shape.FlipVertical ? "1" : null);
            Corner("off", ("x", x), ("y", y));
            Corner("ext", ("cx", shape.Width), ("cy", shape.Height));
            edits.Replace(transform, Fragments.Write(copy, transform.Parent!));

            void Corner(string name, params (string Name, Length Value)[] values)
            {
                if (copy.Element(A + name) is not { } corner)
                {
                    copy.AddFirst(corner = new XElement(A + name));
                }

                foreach (var (attribute, value) in values)
                {
                    corner.SetAttributeValue(attribute, value.Emu);
                }
            }
        }
        else if (drawn.Element(P + "spPr") is { } properties)
        {
            var copy = Fragments.Copy(properties);
            SchemaOrder.Set<S.ShapeProperties>(copy, A + "xfrm", XElement.Parse(DrawingWriter.Transform(shape, x, y).Insert("<a:xfrm".Length, $" xmlns:a=\"{A}\"")));
            edits.Replace(properties, Fragments.Write(copy, drawn));
        }
    }

    /// <summary>Todo menos la caja: aspecto, texto, tabla, gráfico, imagen y formas de un grupo.</summary>
    private void Contents(SlideNode node, Shape before, Shape shape, TextEdits edits)
    {
        var drawn = node.Drawn;
        switch (drawn.Name.LocalName)
        {
            case "graphicFrame":
                if (shape.Chart is { } chart && before.Chart?.Fingerprint != chart.Fingerprint && drawn.Descendants(XName.Get("chart", OpenXml.Charts.Uri)).FirstOrDefault() is { } reference
                    && (string?)reference.Attribute(R + "id") is { } id && Relations(node.Part).Target(id) is { } part)
                {
                    if (_copy || node.Part != _part)
                    {
                        edits.Replace(reference, OpenXml.Charts.Graphic(Fresh(NewChart(chart))));
                    }
                    else
                    {
                        Charts[part] = chart;
                    }
                }
                else if (drawn.Descendants(A + "tbl").FirstOrDefault() is { } table && shape.Blocks.OfType<Table>().FirstOrDefault() is { } edited)
                {
                    edits.Replace(table, TableXml(table, edited));
                }

                break;
            case "grpSp":
                Group(drawn, shape, edits);
                break;
            case "pic":
                Picture(drawn, before, shape, edits);
                Appearance(drawn, before, shape, edits);
                break;
            default:
                Appearance(drawn, before, shape, edits);
                Text(node, before, shape, edits);
                break;
        }
    }

    private PackageIndex Relations(SlidePart part) => PackageIndex.ForPart(_input, part.Name);

    /// <summary>Contorno, relleno, línea y sombra.</summary>
    private void Appearance(XElement drawn, Shape before, Shape shape, TextEdits edits)
    {
        if (drawn.Element(P + "spPr") is not { } properties)
        {
            return;
        }

        var copy = Fragments.Copy(properties);
        var wanted = XElement.Parse($"<p:spPr xmlns:p=\"{P}\" xmlns:a=\"{A}\" xmlns:r=\"{R}\">{DrawingWriter.Properties(shape, default, default, PictureLink)}</p:spPr>");
        if (before.Geometry != shape.Geometry || before.Corner != shape.Corner || !before.Paths.SequenceEqual(shape.Paths))
        {
            Swap(n => n is "prstGeom" or "custGeom");
        }

        if (before.Fill != shape.Fill || !Equals(before.Gradient, shape.Gradient) || before.FillPicture != shape.FillPicture || before.FillTiled != shape.FillTiled
            || before.FillOpacity != shape.FillOpacity || before.Pattern != shape.Pattern)
        {
            Swap(n => n.EndsWith("Fill", StringComparison.Ordinal));
        }

        if (before.Line != shape.Line || before.LineWidth != shape.LineWidth || before.HeadArrow != shape.HeadArrow || before.TailArrow != shape.TailArrow
            || before.Dash != shape.Dash || before.LineOpacity != shape.LineOpacity || !Equals(before.LineGradient, shape.LineGradient))
        {
            // Del trazo se conserva lo que el modelo no dice: guiones a medida, uniones y remates.
            var line = wanted.Element(A + "ln")!;
            foreach (var kept in copy.Element(A + "ln")?.Elements().Where(e => (e.Name.LocalName == "prstDash" && before.Dash == shape.Dash) || e.Name.LocalName is "custDash" or "round" or "bevel" or "miter").ToList() ?? [])
            {
                SchemaOrder.Set<D.Outline>(line, kept.Name, new XElement(kept));
            }

            Swap(n => n == "ln");
        }

        if (before.Effects?.Shadow is null != shape.Effects?.Shadow is null)
        {
            Swap(n => n is "effectLst" or "effectDag");
        }

        if (!XNode.DeepEquals(copy, properties))
        {
            // Si además cambió de sitio o de tamaño, su caja nueva ya está escrita: va con lo demás.
            var box = edits.Take(properties) is { } placed ? Box().Match(placed).Value : null;
            var written = Fragments.Write(copy, drawn);
            if (box is { Length: > 0 })
            {
                written = Box().Replace(written, string.Empty, 1);
                written = written.Insert(written.IndexOf('>', StringComparison.Ordinal) + 1, box);
            }

            edits.Replace(properties, written);
        }

        void Swap(Func<string, bool> group)
        {
            copy.Elements().Where(e => group(e.Name.LocalName)).Remove();
            if (wanted.Elements().FirstOrDefault(e => group(e.Name.LocalName)) is { } value)
            {
                SchemaOrder.Set<S.ShapeProperties>(copy, value.Name, new XElement(value));
            }
        }
    }

    [GeneratedRegex(@"<(?<p>(?:\w+:)?)xfrm\b[^>]*?(?:/>|(?<!/)>.*?</\k<p>xfrm>)", RegexOptions.Singleline)]
    private static partial Regex Box();

    private void Text(SlideNode node, Shape before, Shape shape, TextEdits edits)
    {
        var drawn = node.Drawn;
        if (drawn.Element(P + "txBody") is not { } body)
        {
            if (drawn.Name.LocalName == "sp" && shape.Blocks.Any(b => b.PlainText.Length > 0))
            {
                var last = drawn.Element(P + "style") ?? drawn.Element(P + "spPr") ?? drawn.Elements().First();
                var at = XmlSpans.Of(last).End;
                edits.Replace(at, at, Fragments.Declare(NewBody(shape, node.Levels ?? _source.Levels, null), drawn));
            }

            return;
        }

        var text = Body(body, shape.Blocks, node.Levels ?? _source.Levels);
        if (body.Element(A + "bodyPr") is { } settings && Settings(settings, before, shape) is { } changed)
        {
            // Los ajustes van antes que los párrafos: se cambian sobre el texto ya hecho sin mover sus rangos.
            var (start, own) = (XmlSpans.Of(body).Start, XmlSpans.Of(settings));
            text = text[..(own.Start - start)] + changed + text[(own.End - start)..];
        }

        edits.Replace(body, text);
    }

    /// <summary>Un <c>a:bodyPr</c> con los ajustes cambiados; <c>null</c> si son los mismos.</summary>
    private static string? Settings(XElement original, Shape before, Shape shape)
    {
        var copy = Fragments.Copy(original);
        void Set<T>(string name, T was, T value, object? text)
        {
            if (!EqualityComparer<T>.Default.Equals(was, value))
            {
                copy.SetAttributeValue(name, text);
            }
        }

        Set("anchor", before.TextAnchor, shape.TextAnchor, DrawingWriter.Anchor(shape.TextAnchor));
        Set("lIns", before.PaddingLeft, shape.PaddingLeft, shape.PaddingLeft.Emu);
        Set("tIns", before.PaddingTop, shape.PaddingTop, shape.PaddingTop.Emu);
        Set("rIns", before.PaddingRight, shape.PaddingRight, shape.PaddingRight.Emu);
        Set("bIns", before.PaddingBottom, shape.PaddingBottom, shape.PaddingBottom.Emu);
        Set("wrap", before.NoWrap, shape.NoWrap, shape.NoWrap ? "none" : "square");
        if (before.Warp != shape.Warp)
        {
            SchemaOrder.Set<D.BodyProperties>(copy, A + "prstTxWarp", DrawingWriter.Parse(DrawingWriter.Warp(shape)).FirstOrDefault());
        }

        return XNode.DeepEquals(copy, original) ? null : Fragments.Write(copy, original.Parent!);
    }

    /// <summary>La imagen y su recorte.</summary>
    private void Picture(XElement drawn, Shape before, Shape shape, TextEdits edits)
    {
        if (drawn.Element(P + "blipFill") is not { } fill || (before.Picture == shape.Picture && before.Crop == shape.Crop))
        {
            return;
        }

        var copy = Fragments.Copy(fill);
        if (before.Picture != shape.Picture && shape.Picture is { Length: > 0 } picture && copy.Element(A + "blip") is { } blip)
        {
            PictureLink(picture).Set(blip);
        }

        if (before.Crop != shape.Crop)
        {
            SchemaOrder.Set<S.BlipFill>(copy, A + "srcRect", Crop(shape));
        }

        edits.Replace(fill, Fragments.Write(copy, drawn));
    }

    private static XElement? Crop(Shape shape)
    {
        if (shape.Crop is not { } crop)
        {
            return null;
        }

        XAttribute? Side(string name, double value) => value == 0 ? null : new XAttribute(name, (long)Math.Round(value * 100_000));
        return new XElement(A + "srcRect", Side("l", crop.Left), Side("t", crop.Top), Side("r", crop.Right), Side("b", crop.Bottom));
    }

    /// <summary>
    /// Las formas de un grupo. Su caja está en el sistema de coordenadas del grupo: se compara la que tendrían ahora con la
    /// del archivo, que no cambia al estirar el grupo entero.
    /// </summary>
    private void Group(XElement drawn, Shape group, TextEdits edits)
    {
        var transform = drawn.Element(P + "grpSpPr")?.Element(A + "xfrm");
        var (origin, extent) = (transform?.Element(A + "chOff"), transform?.Element(A + "chExt"));
        var (ox, oy) = (DrawingReader.Emu(origin, "x")?.Emu ?? 0, DrawingReader.Emu(origin, "y")?.Emu ?? 0);
        var sx = DrawingReader.Emu(extent, "cx") is { Emu: > 0 } ex ? group.Width.Emu / (double)ex.Emu : 1;
        var sy = DrawingReader.Emu(extent, "cy") is { Emu: > 0 } ey ? group.Height.Emu / (double)ey.Emu : 1;
        Shape Own(Shape child) => child with
        {
            X = new Length((long)Math.Round((child.X.Emu / Math.Max(sx, 1e-9)) + ox)),
            Y = new Length((long)Math.Round((child.Y.Emu / Math.Max(sy, 1e-9)) + oy)),
            Width = new Length((long)Math.Round(child.Width.Emu / Math.Max(sx, 1e-9))),
            Height = new Length((long)Math.Round(child.Height.Emu / Math.Max(sy, 1e-9))),
        };

        var kept = new HashSet<XElement>();
        var after = XmlSpans.Of(drawn).CloseStart;
        foreach (var child in group.Children)
        {
            if (_source.Find(child) is not { } node || node.Element.Parent != drawn || !kept.Add(node.Element))
            {
                edits.Replace(after, after, New(Own(child)));
                continue;
            }

            var own = Own(child);
            var file = PptxReader.Transform(node.Drawn);
            bool Moved(string corner, string attribute, Length value, double scale) =>
                Math.Abs((DrawingReader.Emu(file?.Element(A + corner), attribute)?.Emu ?? 0) - value.Emu) > Math.Max(2, 1.5 / Math.Max(scale, 1e-9));
            var before = (Shape)node.Snapshot!;
            if (Moved("off", "x", own.X, sx) || Moved("off", "y", own.Y, sy) || Moved("ext", "cx", own.Width, sx) || Moved("ext", "cy", own.Height, sy)
                || before.Rotation != child.Rotation || before.FlipHorizontal != child.FlipHorizontal || before.FlipVertical != child.FlipVertical)
            {
                Place(node.Drawn, own, own.X, own.Y, edits);
            }

            Contents(node, before, child, edits);
        }

        foreach (var gone in ((Shape)_source.Find(group)!.Snapshot!).Children.Select(_source.Find).OfType<SlideNode>().Where(n => !kept.Contains(n.Element)))
        {
            edits.Replace(gone.Element, string.Empty);
        }
    }

    /// <summary>
    /// La copia de un objeto que ya está en la presentación (pegado, movido a otra diapositiva o sacado de su grupo): conserva
    /// lo que el modelo no muestra, con identificadores nuevos y sus relaciones en esta diapositiva.
    /// </summary>
    private string Clone(SlideNode node, Shape shape)
    {
        var from = _from;
        _from = node.Part;
        string text;
        try
        {
            text = Existing(node, shape);
        }
        finally
        {
            _from = from;
        }

        // Se lee con los prefijos de su diapositiva.
        var scope = string.Concat(node.Element.Ancestors().SelectMany(e => e.Attributes()).Where(a => a.IsNamespaceDeclaration).DistinctBy(a => a.Name).Select(a => " " + a));
        var element = XmlSpans.Load($"<x{scope}>{text}</x>").Elements().First();
        element.Descendants(P + "custDataLst").Remove();
        var relations = Relations(node.Part);
        foreach (var attribute in element.DescendantsAndSelf().Attributes().Where(a => a.Name.Namespace == R).ToList())
        {
            if (attribute.Value.StartsWith(NewRelation, StringComparison.Ordinal))
            {
                attribute.Value = attribute.Value[NewRelation.Length..];
            }
            else if (node.Part != _part && Rebind(relations, attribute.Value) is { } id)
            {
                attribute.Value = id;
            }
            else if (attribute.Value.Length > 0 && node.Part == _part && relations.TypeOf(attribute.Value) == OpenXml.Charts.Relationship && relations.Target(attribute.Value) is { } chart)
            {
                attribute.Value = CopyPart(OpenXml.Charts.Relationship, chart, "charts/chart.xml");
            }
        }

        foreach (var properties in element.DescendantsAndSelf().Where(e => e.Name.LocalName == "cNvPr"))
        {
            properties.SetAttributeValue("id", ++_lastId);
        }

        return Fragments.Write(element, _part?.Root ?? Fragments.NewScope);
    }

    /// <summary>La relación equivalente en esta diapositiva; <c>null</c> si no se encuentra.</summary>
    private string? Rebind(PackageIndex relations, string id)
    {
        if (relations.Link(id) is { } address)
        {
            return _parts.LinkFor(address);
        }

        if (relations.TypeOf(id) is not { } type || relations.Target(id) is not { } target)
        {
            return null;
        }

        if (type == OpenXml.Charts.Relationship)
        {
            return CopyPart(type, target, "charts/chart.xml");
        }

        if (!type.EndsWith("/diagramData", StringComparison.Ordinal))
        {
            return _parts.Relate(type, target);
        }

        // Los datos de un SmartArt dicen con qué relación de la diapositiva se llega a su dibujo.
        var data = Encoding.UTF8.GetString(PackageIndex.ReadBytes(_input, PackageIndex.Entry(_input, target)!));
        data = DiagramDrawing().Replace(data, m => relations.TypeOf(m.Groups[1].Value) is { } drawing && relations.Target(m.Groups[1].Value) is { } part
            ? m.Value.Replace(m.Groups[1].Value, _parts.Relate(drawing, part), StringComparison.Ordinal) : m.Value);
        return _parts.AddPart(type, "diagrams/data.xml", relations.ContentTypeOf(target), Encoding.UTF8.GetBytes(data), []).Id;
    }

    [GeneratedRegex("(?<=dataModelExt\\b[^>]*?)relId=\"([^\"]+)\"")]
    private static partial Regex DiagramDrawing();

    /// <summary>Una copia de una parte del paquete con las suyas (la hoja de datos de un gráfico, su estilo).</summary>
    private string CopyPart(string type, string part, string path)
    {
        var index = PackageIndex.ForPart(_input, part);
        var content = PackageIndex.ReadBytes(_input, PackageIndex.Entry(_input, part)!);
        var children = new List<(string, string, string, byte[])>();
        var text = Encoding.UTF8.GetString(content);
        foreach (var (id, childType, target) in index.Relationships)
        {
            if (PackageIndex.Entry(_input, target) is { } entry)
            {
                // Las de la copia se numeran en orden; una marca evita confundirlas mientras se cambian.
                children.Add((childType, "embeddings/" + Path.GetFileName(target), index.ContentTypeOf(target), PackageIndex.ReadBytes(_input, entry)));
                text = text.Replace($"\"{id}\"", string.Create(CultureInfo.InvariantCulture, $"\"copia:{children.Count}\""), StringComparison.Ordinal);
            }
        }

        return _parts.AddPart(type, path, index.ContentTypeOf(part), Encoding.UTF8.GetBytes(text.Replace("\"copia:", "\"rId", StringComparison.Ordinal)), children).Id;
    }

    /// <summary>El identificador de una relación nueva, marcado si se está copiando un objeto de otra diapositiva.</summary>
    private string Fresh(string id) => _from == _part ? id : NewRelation + id;

    private BlipLink PictureLink(string resource)
    {
        if (_document.Resources.Find(resource) is not { } found)
        {
            return new BlipLink(string.Empty);
        }

        return new BlipLink(Fresh(_parts.RelationshipFor(resource, found)), found.Vector is { ContentType: "image/svg+xml" } vector ? Fresh(_parts.RelationshipFor(resource + ".svg", vector)) : null);
    }

    private string NewChart(Chart chart) => _parts.AddPart(OpenXml.Charts.Relationship, "charts/chart.xml", OpenXml.Charts.ContentType, OpenXml.Charts.Write(chart, "rId1"),
        [(OpenXml.Charts.WorkbookRelationship, "embeddings/Microsoft_Excel_Worksheet.xlsx", OpenXml.Charts.WorkbookContentType, OpenXml.Charts.Workbook(chart))]).Id;

    /// <summary>Un objeto que no estaba en la presentación.</summary>
    private string New(Shape shape) => Fragments.Declare(Alternative(NewObject(shape)), _part?.Root ?? Fragments.NewScope);

    private string NewObject(Shape shape)
    {
        var (x, y) = Position(shape);
        var id = ++_lastId;
        string Names(string kind) => string.Create(CultureInfo.InvariantCulture, $"<p:cNvPr id=\"{id}\" name=\"{kind} {id - 1}\"/>");
        string Frame(string kind, string uri, string graphic) => $"<p:graphicFrame><p:nvGraphicFramePr>{Names(kind)}<p:cNvGraphicFramePr/><p:nvPr/></p:nvGraphicFramePr>"
            + DrawingWriter.Transform(shape, x, y).Replace("a:xfrm", "p:xfrm", StringComparison.Ordinal)
            + $"<a:graphic><a:graphicData uri=\"{uri}\">{graphic}</a:graphicData></a:graphic></p:graphicFrame>";

        if (shape.Chart is { } chart)
        {
            return Frame("Gráfico", OpenXml.Charts.Uri, OpenXml.Charts.Graphic(Fresh(NewChart(chart))));
        }

        var children = shape.Children.IsEmpty ? shape.Diagram : shape.Children;
        if (!children.IsEmpty)
        {
            // Un SmartArt de otro documento va como el grupo de sus formas.
            var transform = DrawingWriter.Transform(shape, x, y);
            transform = transform.Insert(transform.LastIndexOf("</a:xfrm>", StringComparison.Ordinal), string.Create(CultureInfo.InvariantCulture, $"<a:chOff x=\"0\" y=\"0\"/><a:chExt cx=\"{shape.Width.Emu}\" cy=\"{shape.Height.Emu}\"/>"));
            return $"<p:grpSp><p:nvGrpSpPr>{Names("Grupo")}<p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr>{transform}</p:grpSpPr>{string.Concat(children.Select(NewObject))}</p:grpSp>";
        }

        if (shape.Blocks is [Table table, .. var after] && after.All(b => b.PlainText.Length == 0))
        {
            return Frame("Tabla", PptxNames.TableUri, NewTable(table));
        }

        if (shape.Picture is { Length: > 0 } picture)
        {
            var crop = Crop(shape) is { } rect ? Fragments.Write(rect, Fragments.NewScope) : string.Empty;
            var blip = DrawingWriter.Blip(PictureLink(picture), shape.PictureLook);
            return $"<p:pic><p:nvPicPr>{Names("Imagen")}<p:cNvPicPr><a:picLocks noChangeAspect=\"1\"/></p:cNvPicPr><p:nvPr/></p:nvPicPr><p:blipFill>{blip}{crop}<a:stretch><a:fillRect/></a:stretch></p:blipFill>"
                + $"<p:spPr>{DrawingWriter.Properties(shape with { Fill = null, Gradient = null, Pattern = null, FillPicture = null }, x, y, PictureLink)}</p:spPr></p:pic>";
        }

        if (shape.Source is PlaceholderSource placeholder)
        {
            var type = placeholder.Type is null ? string.Empty : $" type=\"{placeholder.Type}\"";
            var index = placeholder.Index is null ? string.Empty : $" idx=\"{placeholder.Index}\"";
            var box = (x, y, shape.Width, shape.Height) == placeholder.Box ? "<p:spPr/>" : $"<p:spPr>{DrawingWriter.Transform(shape, x, y)}</p:spPr>";
            var name = Escape.Attribute(placeholder.Name);
            return $"<p:sp><p:nvSpPr><p:cNvPr id=\"{id}\" name=\"{name}\"/><p:cNvSpPr><a:spLocks noGrp=\"1\"/></p:cNvSpPr><p:nvPr><p:ph{type}{index}/></p:nvPr></p:nvSpPr>{box}{NewBody(shape, placeholder.Levels, IsPlacedAlike(shape, placeholder.Read) ? Fit(shape) is { Length: > 0 } fit ? $"<a:bodyPr>{fit}</a:bodyPr>" : "<a:bodyPr/>" : null)}</p:sp>";
        }

        if (DrawingWriter.IsLine(shape))
        {
            return $"<p:cxnSp><p:nvCxnSpPr>{Names("Conector")}<p:cNvCxnSpPr/><p:nvPr/></p:nvCxnSpPr><p:spPr>{DrawingWriter.Properties(shape, x, y, PictureLink)}</p:spPr></p:cxnSp>";
        }

        var plain = shape is { Fill: null, Gradient: null, FillPicture: null, Line: null };
        return $"<p:sp><p:nvSpPr>{Names(plain ? "CuadroTexto" : "Forma")}<p:cNvSpPr{(plain ? " txBox=\"1\"" : string.Empty)}/><p:nvPr/></p:nvSpPr><p:spPr>{DrawingWriter.Properties(shape, x, y, PictureLink)}</p:spPr>{NewBody(shape, _source.Levels, null)}</p:sp>";
    }

    /// <summary>El texto va en la caja igual que en su maqueta; si no, hay que decirlo.</summary>
    private static bool IsPlacedAlike(Shape shape, Shape layout) => shape.TextAnchor == layout.TextAnchor && shape.PaddingLeft == layout.PaddingLeft && shape.PaddingTop == layout.PaddingTop
        && shape.PaddingRight == layout.PaddingRight && shape.PaddingBottom == layout.PaddingBottom && shape.NoWrap == layout.NoWrap && shape.CentersText == layout.CentersText;

    /// <summary>El ajuste que reduce el texto para que quepa en su forma, si lo tiene.</summary>
    private static string Fit(Shape shape) =>
        shape is { TextScale: < 1 } or { LineReduction: > 0 }
            ? string.Create(CultureInfo.InvariantCulture, $"<a:normAutofit fontScale=\"{Math.Round(shape.TextScale * 100_000)}\"{(shape.LineReduction > 0 ? $" lnSpcReduction=\"{Math.Round(shape.LineReduction * 100_000)}\"" : string.Empty)}/>")
            : string.Empty;

    private string NewBody(Shape shape, TextLevel[] levels, string? settings)
    {
        settings ??= string.Create(CultureInfo.InvariantCulture,
            $"<a:bodyPr vert=\"{DrawingWriter.Direction(shape)}\" wrap=\"{(shape.NoWrap ? "none" : "square")}\" lIns=\"{shape.PaddingLeft.Emu}\" tIns=\"{shape.PaddingTop.Emu}\" rIns=\"{shape.PaddingRight.Emu}\" bIns=\"{shape.PaddingBottom.Emu}\" anchor=\"{DrawingWriter.Anchor(shape.TextAnchor)}\"")
            + $">{DrawingWriter.Warp(shape)}{Fit(shape)}</a:bodyPr>";
        var blocks = shape.TextColor is { } own ? shape.RestyleText(f => f.Color is null ? f with { Color = own } : f).Blocks : shape.Blocks;
        return $"<p:txBody>{settings}<a:lstStyle/>{string.Concat(Paragraphs(blocks).Select(p => ParagraphXml(p, levels, Fragments.NewScope)))}</p:txBody>";
    }
}
