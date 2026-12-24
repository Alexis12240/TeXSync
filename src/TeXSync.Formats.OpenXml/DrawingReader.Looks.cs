using System.Collections.Immutable;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.OpenXml;

/// <summary>Contornos, rellenos, líneas y efectos de las formas, directos o del estilo del tema al que apuntan.</summary>
internal sealed partial class DrawingReader
{
    /// <summary>Un relleno leído: de un color, degradado, de trama o de imagen.</summary>
    internal sealed record Filling
    {
        public string? Color { get; init; }

        public double Opacity { get; init; } = 1;

        public ShapeGradient? Gradient { get; init; }

        public ShapePattern? Pattern { get; init; }

        public string? Picture { get; init; }

        public PictureTile? Tile { get; init; }

        public ImageCrop? Insets { get; init; }

        public ImageCrop? Crop { get; init; }

        public PictureLook? Look { get; init; }

        /// <summary>El que deja ver lo de detrás (<c>a:noFill</c>).</summary>
        public static Filling None { get; } = new();
    }

    /// <summary>
    /// El contorno de unas propiedades de forma y el rectángulo de su texto. Las predefinidas sin ajustes que el modelo
    /// conoce van por su nombre; las demás, con sus trazados.
    /// </summary>
    private static Shape Contour(Shape shape, XElement? properties)
    {
        if (properties?.Element(A + "custGeom") is { } custom)
        {
            return shape with { Paths = ShapeGeometries.Custom(custom, shape.Width, shape.Height), TextBox = ShapeGeometries.Text(custom, shape.Width, shape.Height) };
        }

        if (properties?.Element(A + "prstGeom") is not { } preset || (string?)preset.Attribute("prst") is not { } name)
        {
            return shape;
        }

        shape = shape with { Geometry = Geometry(name) };
        if (name is "rect" or "line" or "straightConnector1")
        {
            return shape;
        }

        var outline = PresetShapes.Custom(preset);
        shape = shape with { TextBox = ShapeGeometries.Text(outline, shape.Width, shape.Height) };
        if (name == "roundRect")
        {
            var radius = Measures.Integer(((string?)preset.Element(A + "avLst")?.Element(A + "gd")?.Attribute("fmla"))?.Split(' ')[^1]);
            return radius is { } own ? shape with { Corner = Math.Clamp(own, 0, 50_000) / 100_000.0 } : shape;
        }

        var named = shape.Geometry is not (ShapeGeometry.Rectangle or ShapeGeometry.Line) || name == "flowChartProcess";
        return named && PresetShapes.IsPlain(preset) ? shape : shape with { Paths = ShapeGeometries.Custom(outline, shape.Width, shape.Height) };
    }

    private Paint? PaintOf(XElement? element, Paint? placeholder = null)
    {
        if (element?.Name.LocalName == "schemeClr" && placeholder is { } given && (string?)element.Attribute("val") == "phClr")
        {
            // El color de la referencia, con los modificadores que le pone el estilo.
            var color = DrawingColor.Read(new XElement(A + "srgbClr", new XAttribute("val", given.Rgb), element.Elements()), Theme);
            return color is { } read ? read with { Opacity = read.Opacity * given.Opacity } : null;
        }

        return DrawingColor.Read(element, Theme);
    }

    private string? Theme(string name) => theme.GetValueOrDefault(name) ?? theme.GetValueOrDefault(name switch
    {
        "tx1" => "dk1",
        "bg1" => "lt1",
        "tx2" => "dk2",
        "bg2" => "lt2",
        _ => name,
    }) ?? name switch
    {
        "dk1" or "tx1" => "000000",
        "lt1" or "bg1" => "FFFFFF",
        _ => null,
    };

    private static bool IsFill(XElement element) =>
        element.Name.Namespace == A && element.Name.LocalName is "noFill" or "solidFill" or "gradFill" or "pattFill" or "blipFill" or "grpFill";

    /// <summary>El relleno de unas propiedades o, si no dicen nada, el de su estilo; <c>null</c> si no lo dice nadie.</summary>
    public Filling? FillOf(XElement? properties, XElement? style)
    {
        if (properties?.Elements().FirstOrDefault(IsFill) is { } own)
        {
            return FillFrom(own, null, picture);
        }

        var reference = style?.Element(A + "fillRef");
        if (Measures.Integer((string?)reference?.Attribute("idx")) is not (> 0 and var index))
        {
            return null;
        }

        var color = PaintOf(reference!.Elements().FirstOrDefault());
        return styles?.Fill(index) is { } fill ? FillFrom(fill, color, styles.Picture) : Solid(color);
    }

    private static Filling Solid(Paint? paint) => paint is { Opacity: > 0 } color ? new Filling { Color = color.Rgb, Opacity = color.Opacity } : Filling.None;

    /// <summary>Un elemento de relleno (<c>a:solidFill</c>, <c>a:gradFill</c>...).</summary>
    /// <param name="placeholder">Color que ocupa el lugar de <c>phClr</c> en un relleno del tema.</param>
    private Filling FillFrom(XElement fill, Paint? placeholder, Func<string, string?, string?> resource)
    {
        switch (fill.Name.LocalName)
        {
            case "solidFill":
                return Solid(PaintOf(fill.Elements().FirstOrDefault(), placeholder));
            case "gradFill" when Gradient(fill, placeholder) is { } gradient:
                return new Filling { Gradient = gradient, Color = gradient.Stops[0].Color };
            case "gradFill":
                return Solid(PaintOf(fill.Element(A + "gsLst")?.Element(A + "gs")?.Elements().FirstOrDefault(), placeholder));
            case "pattFill":
                var front = PaintOf(fill.Element(A + "fgClr")?.Elements().FirstOrDefault(), placeholder)?.Rgb ?? "000000";
                var back = PaintOf(fill.Element(A + "bgClr")?.Elements().FirstOrDefault(), placeholder)?.Rgb ?? "FFFFFF";
                return new Filling { Color = front, Pattern = new ShapePattern(Dots((string?)fill.Attribute("prst")), front, back) };
            case "blipFill":
                var blip = fill.Element(A + "blip");
                var found = (string?)blip?.Attribute(XName.Get("embed", OfficeNames.Relationships)) is { } embed ? resource(embed, BlipLink.VectorId(blip)) : null;
                return found is null ? Filling.None : new Filling
                {
                    Picture = found,
                    Look = LookOf(blip, placeholder),
                    Crop = Crop(fill.Element(A + "srcRect")),
                    Tile = Tile(fill.Element(A + "tile")),
                    Insets = Crop(fill.Element(A + "stretch")?.Element(A + "fillRect")),
                };
            case "grpFill":
                return _group ?? Filling.None;
            default:
                return Filling.None;
        }
    }

    /// <summary>Relleno, línea y efectos de unas propiedades sueltas, como las de las partes de un gráfico.</summary>
    /// <param name="placeholder">Color que ocupa el lugar de <c>phClr</c>.</param>
    public Shape Look(XElement properties, string? placeholder = null)
    {
        var fill = properties.Elements().FirstOrDefault(IsFill) is { } own ? FillFrom(own, placeholder is null ? null : new Paint(placeholder, 1), picture) : null;
        return Lined(Filled(new Shape(default, default, []), fill), properties.Element(A + "ln"), null) with { Effects = EffectsOf(properties, null) };
    }

    /// <summary>La forma con ese relleno.</summary>
    private static Shape Filled(Shape shape, Filling? fill) => shape with
    {
        Fill = fill?.Color,
        FillOpacity = fill?.Opacity ?? 1,
        Gradient = fill?.Gradient,
        Pattern = fill?.Pattern,
        FillPicture = fill?.Picture,
        FillTiled = fill?.Tile is not null,
        Tile = fill?.Tile,
        FillInsets = fill?.Insets,
        FillCrop = fill?.Crop,
        PictureLook = fill?.Look,
    };

    /// <summary>Un <c>a:gradFill</c>: sus paradas en orden y por dónde avanza; <c>null</c> con menos de dos.</summary>
    public ShapeGradient? Gradient(XElement? fill, Paint? placeholder = null)
    {
        var stops = (fill?.Element(A + "gsLst")?.Elements(A + "gs") ?? [])
            .Select(gs => (Offset: (Measures.Integer((string?)gs.Attribute("pos")) ?? 0) / 100_000.0, Paint: PaintOf(gs.Elements().FirstOrDefault(), placeholder)))
            .Where(s => s.Paint is not null)
            .OrderBy(s => s.Offset)
            .Select(s => new GradientStop(s.Offset, s.Paint!.Value.Rgb, s.Paint.Value.Opacity))
            .ToImmutableArray();
        if (stops.Length < 2)
        {
            return null;
        }

        var line = fill!.Element(A + "lin");
        var path = fill.Element(A + "path");
        var gradient = new ShapeGradient(stops, (Measures.Integer((string?)line?.Attribute("ang")) ?? 0) / 60_000.0, path is not null)
        {
            Scaled = On(line?.Attribute("scaled")),
            Turns = (string?)fill.Attribute("rotWithShape") is not ("0" or "false"),
            Tile = Crop(fill.Element(A + "tileRect")) is { } tile ? new InnerBox(tile.Left, tile.Top, 1 - tile.Right, 1 - tile.Bottom) : null,
        };
        if (path is null)
        {
            return gradient;
        }

        var focus = Crop(path.Element(A + "fillToRect")) ?? default;
        return gradient with
        {
            Path = (string?)path.Attribute("path") switch { "rect" => GradientPath.Rectangle, "shape" => GradientPath.Shape, _ => GradientPath.Circle },
            FocusX = (focus.Left + 1 - focus.Right) / 2,
            FocusY = (focus.Top + 1 - focus.Bottom) / 2,
        };
    }

    /// <summary>Un rectángulo dado por lo que entra desde cada lado (<c>a:srcRect</c>, <c>a:fillRect</c>...); <c>null</c> si no entra nada.</summary>
    private static ImageCrop? Crop(XElement? rect)
    {
        double Part(string side) => (Measures.Integer((string?)rect?.Attribute(side)) ?? 0) / 100_000d;
        var crop = new ImageCrop(Part("l"), Part("t"), Part("r"), Part("b"));
        return crop == default ? null : crop;
    }

    /// <summary>Punto de la caja que dice una alineación (<c>tl</c>, <c>ctr</c>, <c>b</c>...), en fracciones de ella.</summary>
    private static (double X, double Y) AnchorOf(string? alignment) => (
        alignment is "tl" or "l" or "bl" ? 0 : alignment is "tr" or "r" or "br" ? 1 : 0.5,
        alignment is "tl" or "t" or "tr" ? 0 : alignment is "bl" or "b" or "br" ? 1 : 0.5);

    private static PictureTile? Tile(XElement? tile)
    {
        if (tile is null)
        {
            return null;
        }

        double Scale(string name) => (Measures.Integer((string?)tile.Attribute(name)) ?? 100_000) / 100_000d;
        var flip = (string?)tile.Attribute("flip");
        var (x, y) = AnchorOf((string?)tile.Attribute("algn") ?? "tl");
        return new PictureTile(Scale("sx"), Scale("sy"), Emu(tile, "tx") ?? default, Emu(tile, "ty") ?? default, flip is "x" or "xy", flip is "y" or "xy", x, y);
    }

    /// <summary>Correcciones de color de un <c>a:blip</c>.</summary>
    private PictureLook? LookOf(XElement? blip, Paint? placeholder = null)
    {
        var look = new PictureLook();
        foreach (var effect in blip?.Elements() ?? [])
        {
            double Percent(string name, double missing) => Measures.Integer((string?)effect.Attribute(name)) is { } value ? value / 100_000.0 : missing;
            look = effect.Name.LocalName switch
            {
                "lum" => look with { Brightness = Percent("bright", 0), Contrast = Percent("contrast", 0) },
                "grayscl" => look with { Grayscale = true },
                "biLevel" => look with { Threshold = Percent("thresh", 0.5) },
                "alphaModFix" => look with { Opacity = Percent("amt", 1) },
                "duotone" when effect.Elements().Select(c => PaintOf(c, placeholder)?.Rgb).ToList() is [{ } dark, { } light] => look with { Duotone = (dark, light) },
                "clrChange" when PaintOf(effect.Element(A + "clrFrom")?.Elements().FirstOrDefault()) is { } from
                    && PaintOf(effect.Element(A + "clrTo")?.Elements().FirstOrDefault()) is { Opacity: <= 0 } => look with { Transparent = from.Rgb },
                _ => look,
            };
        }

        return look == new PictureLook() ? null : look;
    }

    /// <summary>La forma con su línea: la de sus propiedades, completada con la del estilo del tema.</summary>
    private Shape Lined(Shape shape, XElement? line, XElement? reference)
    {
        var index = (int)(Measures.Integer((string?)reference?.Attribute("idx")) ?? 0);
        var themed = index > 0 ? styles?.Lines.ElementAtOrDefault(index - 1) : null;
        var color = index > 0 ? PaintOf(reference!.Elements().FirstOrDefault()) : null;
        var fill = line?.Elements().FirstOrDefault(IsFill) is { } own ? FillFrom(own, null, picture)
            : themed?.Elements().FirstOrDefault(IsFill) is { } inherited ? FillFrom(inherited, color, picture)
            : index > 0 ? Solid(color) : Filling.None;
        XElement? Child(params string[] names) => line?.Elements().FirstOrDefault(e => names.Contains(e.Name.LocalName)) ?? themed?.Elements().FirstOrDefault(e => names.Contains(e.Name.LocalName));
        var width = Emu(line, "w") ?? Emu(themed, "w") ?? (index is >= 1 and <= 3 ? new Length(ThemeLineWidths[index - 1]) : Length.FromPoints(0.75));
        var (head, tail) = (End(Child("headEnd")), End(Child("tailEnd")));
        return shape with
        {
            Line = fill.Color,
            LineOpacity = fill.Opacity,
            LineGradient = fill.Gradient,
            LineWidth = width.Points,
            Dash = Dash((string?)Child("prstDash")?.Attribute("val")),
            LineBands = Bands((string?)(line?.Attribute("cmpd") ?? themed?.Attribute("cmpd"))),
            RoundJoin = Child("round", "miter", "bevel")?.Name.LocalName is null or "round",
            HeadArrow = head is not null,
            TailArrow = tail is not null,
            HeadEnd = head == new LineEnd() ? null : head,
            TailEnd = tail == new LineEnd() ? null : tail,
        };
    }

    private static LineDash Dash(string? preset) => preset switch
    {
        "dot" => LineDash.Dot,
        "dash" => LineDash.Dash,
        "lgDash" => LineDash.LongDash,
        "dashDot" => LineDash.DashDot,
        "lgDashDot" => LineDash.LongDashDot,
        "lgDashDotDot" => LineDash.LongDashDotDot,
        "sysDash" => LineDash.ShortDash,
        "sysDot" => LineDash.ShortDot,
        "sysDashDot" => LineDash.ShortDashDot,
        "sysDashDotDot" => LineDash.ShortDashDotDot,
        _ => LineDash.Solid,
    };

    private static ImmutableArray<double> Bands(string? compound) => compound switch
    {
        "dbl" => [1 / 3.0, 1 / 3.0, 1 / 3.0],
        "thickThin" => [0.6, 0.2, 0.2],
        "thinThick" => [0.2, 0.2, 0.6],
        "tri" => [1 / 6.0, 1 / 6.0, 1 / 3.0, 1 / 6.0, 1 / 6.0],
        _ => [],
    };

    private static LineEnd? End(XElement? end)
    {
        LineEndKind? kind = (string?)end?.Attribute("type") switch
        {
            "triangle" => LineEndKind.Triangle,
            "stealth" => LineEndKind.Stealth,
            "diamond" => LineEndKind.Diamond,
            "oval" => LineEndKind.Oval,
            "arrow" => LineEndKind.Arrow,
            _ => null,
        };
        static int Size(string? value) => value switch { "sm" => 1, "lg" => 3, _ => 2 };
        return kind is { } known ? new LineEnd(known, Size((string?)end!.Attribute("w")), Size((string?)end.Attribute("len"))) : null;
    }

    /// <summary>Efectos y bisel de unas propiedades; lo que no dicen lo pone el estilo del tema.</summary>
    private ShapeEffects? EffectsOf(XElement? properties, XElement? reference)
    {
        var index = (int)(Measures.Integer((string?)reference?.Attribute("idx")) ?? 0);
        var themed = index > 0 ? styles?.Effects.ElementAtOrDefault(index - 1) : null;
        var color = themed is null ? null : PaintOf(reference!.Elements().FirstOrDefault());
        var effects = properties?.Element(A + "effectLst") is { } own ? Effects(own, null) : Effects(themed?.Element(A + "effectLst"), color);
        var solid = properties?.Element(A + "sp3d") ?? themed?.Element(A + "sp3d");
        var scene = properties?.Element(A + "scene3d") ?? themed?.Element(A + "scene3d");
        return Bevel(solid, scene) is { } bevel ? (effects ?? new ShapeEffects()) with { Bevel = bevel } : effects;
    }

    /// <summary>Los efectos de un <c>a:effectLst</c>; <c>null</c> si no tiene ninguno que se vea.</summary>
    public ShapeEffects? Effects(XElement? list, Paint? placeholder)
    {
        var effects = new ShapeEffects();
        foreach (var effect in list?.Elements() ?? [])
        {
            double Points(string name) => (Emu(effect, name) ?? default).Points;
            double Percent(string name, double missing) => Measures.Integer((string?)effect.Attribute(name)) is { } value ? value / 100_000.0 : missing;
            double Angle(string name) => (Measures.Integer((string?)effect.Attribute(name)) ?? 0) / 60_000.0;
            var paint = PaintOf(effect.Elements().FirstOrDefault(), placeholder) ?? new Paint("000000", 1);
            ShapeShadow Shadow()
            {
                var (x, y) = AnchorOf((string?)effect.Attribute("algn") ?? "b");
                return new ShapeShadow(paint.Rgb, paint.Opacity, Points("blurRad"), Points("dist"), Angle("dir"))
                {
                    ScaleX = Percent("sx", 1),
                    ScaleY = Percent("sy", 1),
                    SkewX = Angle("kx"),
                    SkewY = Angle("ky"),
                    AnchorX = x,
                    AnchorY = y,
                    Turns = (string?)effect.Attribute("rotWithShape") is not ("0" or "false"),
                };
            }

            effects = effect.Name.LocalName switch
            {
                "outerShdw" => effects with { Shadow = Shadow() },
                "innerShdw" => effects with { InnerShadow = Shadow() },
                "prstShdw" => effects with { Shadow = new ShapeShadow(paint.Rgb, paint.Opacity, 0, Points("dist"), Angle("dir")) },
                "glow" => effects with { Glow = new ShapeGlow(paint.Rgb, paint.Opacity, Points("rad")) },
                "softEdge" => effects with { SoftEdge = Points("rad") },
                "reflection" => effects with
                {
                    Reflection = new ShapeReflection(Percent("stA", 1), Percent("endA", 0), Percent("stPos", 0), Percent("endPos", 1), Points("dist"), Points("blurRad"))
                    {
                        Direction = Angle("dir"),
                        ScaleY = Percent("sy", 1),
                    },
                },
                _ => effects,
            };
        }

        return effects == new ShapeEffects() ? null : effects;
    }

    private static ShapeBevel? Bevel(XElement? solid, XElement? scene)
    {
        if (solid?.Element(A + "bevelT") is not { } bevel)
        {
            return null;
        }

        var profile = Profiles.GetValueOrDefault((string?)bevel.Attribute("prst") ?? "circle");
        var light = scene?.Element(A + "lightRig");
        var direction = (string?)light?.Attribute("dir") switch { "tl" => -45, "tr" => 45, "l" => -90, "r" => 90, "bl" => -135, "br" => 135, "b" => 180, _ => 0d };
        direction += (Measures.Integer((string?)light?.Element(A + "rot")?.Attribute("rev")) ?? 0) / 60_000.0;
        return new ShapeBevel((Emu(bevel, "w") ?? new Length(76_200)).Points, (Emu(bevel, "h") ?? new Length(76_200)).Points, profile, direction)
        {
            Gloss = (string?)solid.Attribute("prstMaterial") switch { "matte" or "flat" or "legacyMatte" => 0, "plastic" or "metal" or "dkEdge" => 1, _ => 0.5 },
        };
    }

    /// <summary>Los puntos de cada trama de Office (<see cref="ShapePattern"/>).</summary>
    private static readonly Dictionary<string, ulong> Patterns = new(StringComparer.Ordinal)
    {
        ["pct50"] = 0xAA55AA55AA55AA55,
        ["pct5"] = 0x8000000008000000,
        ["pct10"] = 0x8000080080000800,
        ["pct20"] = 0x8800220088002200,
        ["pct25"] = 0x8822882288228822,
        ["pct30"] = 0xAA44AA11AA44AA11,
        ["pct40"] = 0xAA55AA51AA55AA15,
        ["pct60"] = 0xEE55BB55EE55BB55,
        ["pct70"] = 0x77DD77DD77DD77DD,
        ["pct75"] = 0x77FFDDFF77FFDDFF,
        ["pct80"] = 0xEFFFFEFFEFFFFEFF,
        ["pct90"] = 0xFFFFFFF7FFFFFF7F,
        ["horz"] = 0xFF00000000000000,
        ["vert"] = 0x8080808080808080,
        ["ltHorz"] = 0xFF000000FF000000,
        ["ltVert"] = 0x8888888888888888,
        ["dkHorz"] = 0xFFFF0000FFFF0000,
        ["dkVert"] = 0xCCCCCCCCCCCCCCCC,
        ["narHorz"] = 0xFF00FF00FF00FF00,
        ["narVert"] = 0x5555555555555555,
        ["dashHorz"] = 0xF00000000F000000,
        ["dashVert"] = 0x8080808008080808,
        ["cross"] = 0xFF80808080808080,
        ["lgGrid"] = 0xFF80808080808080,
        ["dnDiag"] = 0x8040201008040201,
        ["upDiag"] = 0x0102040810204080,
        ["ltDnDiag"] = 0x8844221188442211,
        ["ltUpDiag"] = 0x1122448811224488,
        ["dkDnDiag"] = 0xCC663399CC663399,
        ["dkUpDiag"] = 0x3366CC993366CC99,
        ["wdDnDiag"] = 0xC1E070381C0E0783,
        ["wdUpDiag"] = 0x83070E1C3870E0C1,
        ["dashDnDiag"] = 0x0000884422110000,
        ["dashUpDiag"] = 0x0000112244880000,
        ["diagCross"] = 0x8142241818244281,
        ["smCheck"] = 0x9966669999666699,
        ["lgCheck"] = 0xF0F0F0F00F0F0F0F,
        ["smGrid"] = 0xFF888888FF888888,
        ["dotGrid"] = 0xAA00800080008000,
        ["smConfetti"] = 0x8008400210012004,
        ["lgConfetti"] = 0xB130031BD8C00C8D,
        ["horzBrick"] = 0xFF808080FF080808,
        ["diagBrick"] = 0x0102040818244281,
        ["solidDmnd"] = 0x10387CFE7C381000,
        ["openDmnd"] = 0x8244281028448201,
        ["dotDmnd"] = 0x8000220008002200,
        ["plaid"] = 0xAA55AA55F0F0F0F0,
        ["sphere"] = 0x77898F8F7798F8F8,
        ["weave"] = 0x8854224588142251,
        ["divot"] = 0x0010081000800180,
        ["shingle"] = 0x038448300C020101,
        ["wave"] = 0x001825C0001825C0,
        ["trellis"] = 0xFF66FF99FF66FF99,
        ["zigZag"] = 0x8142241881422418,
    };

    private static ulong Dots(string? preset) => Patterns.GetValueOrDefault(preset ?? "pct50", Patterns["pct50"]);

    /// <summary>Nombre de una trama por sus puntos.</summary>
    public static string PatternName(ulong dots) => Patterns.FirstOrDefault(p => p.Value == dots).Key ?? "pct50";

    private static readonly Dictionary<string, BevelProfile> Profiles = new(StringComparer.Ordinal)
    {
        ["circle"] = BevelProfile.Circle,
        ["relaxedInset"] = BevelProfile.Relaxed,
        ["slope"] = BevelProfile.Slope,
        ["cross"] = BevelProfile.Cross,
        ["angle"] = BevelProfile.Angle,
        ["softRound"] = BevelProfile.Soft,
        ["convex"] = BevelProfile.Convex,
        ["coolSlant"] = BevelProfile.Cool,
        ["divot"] = BevelProfile.Divot,
        ["riblet"] = BevelProfile.Riblet,
        ["hardEdge"] = BevelProfile.Hard,
        ["artDeco"] = BevelProfile.Deco,
    };

    /// <summary>Nombre del perfil de un bisel.</summary>
    public static string ProfileName(BevelProfile profile) => Profiles.First(p => p.Value == profile).Key;
}
