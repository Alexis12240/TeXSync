using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>Un marco para una imagen o para la página de otro documento: su línea y, si acaso, la sombra de una hoja suelta.</summary>
/// <param name="Name">Cómo se llama en los menús.</param>
/// <param name="Line">Color de la línea; <c>null</c> si no lleva.</param>
/// <param name="Width">Grosor de la línea, en puntos.</param>
/// <param name="HasShadow">Echa sombra, como una hoja sobre la página.</param>
public sealed record PictureFrame(string Name, string? Line, double Width = 0.75, bool HasShadow = false)
{
    public static PictureFrame None { get; } = new("Sin marco", null);

    /// <summary>Los que se ofrecen. Sus colores tienen nombre en LaTeX.</summary>
    public static ImmutableArray<PictureFrame> All { get; } =
        [new("Línea gris", "808080"), new("Línea negra", "000000"), new("Línea gruesa", "404040", 2.25), new("Hoja con sombra", "BFBFBF", 0.75, HasShadow: true), None];

    /// <summary>El marco que lleva un dibujo; <see cref="None"/> si no lleva o si no es una imagen.</summary>
    public static PictureFrame Of(Inline? drawing)
    {
        var shape = drawing is Image image ? image.Frame : (drawing as PreservedInline)?.Shape;
        var shadow = shape?.Effects?.Shadow is not null;
        return shape is null || (shape.Line is null && !shadow) ? None
            : All.FirstOrDefault(f => f.Line == shape.Line && Math.Abs(f.Width - shape.LineWidth) < 0.05 && f.HasShadow == shadow) ?? new("Otro", shape.Line, shape.LineWidth, shadow);
    }

    /// <summary>La forma de una imagen con este marco; lo demás de su aspecto se queda.</summary>
    internal Shape Around(Shape shape)
    {
        var effects = (shape.Effects ?? new ShapeEffects()) with { Shadow = HasShadow ? new ShapeShadow("000000", 0.35, 5, 2.5, 45) : null };
        return shape with
        {
            Line = Line,
            LineWidth = Width,
            LineOpacity = 1,
            LineGradient = null,
            LineBands = [],
            Dash = LineDash.Solid,
            Effects = effects == new ShapeEffects() ? null : effects,
        };
    }
}

public static partial class Editing
{
    /// <summary>¿Es una imagen? Suelta, o en su forma, como las de una presentación con contorno o giro.</summary>
    public static bool IsPicture(this Inline inline) => inline is Image or PreservedInline { Shape: { Picture.Length: > 0, Children.IsEmpty: true, IsDrawnWhole: false } };

    /// <summary>El recorte de una imagen; el de una entera no quita nada.</summary>
    public static ImageCrop CropOf(this Inline picture) => (picture is Image image ? image.Crop : (picture as PreservedInline)?.Shape?.Crop) ?? default;

    /// <summary>La imagen con otro recorte y el tamaño que le deja.</summary>
    public static Inline WithCrop(this Inline picture, ImageCrop crop, Length width, Length height)
    {
        ArgumentNullException.ThrowIfNull(picture);
        ImageCrop? kept = crop == default ? null : crop;
        return picture switch
        {
            Image image => image with { Crop = kept, Width = width, Height = height },
            PreservedInline { Shape: { } shape } drawing => drawing with { Shape = shape with { Crop = kept, Width = width, Height = height } },
            _ => picture,
        };
    }

    /// <summary>La imagen con otro marco.</summary>
    public static Inline WithFrame(this Inline picture, PictureFrame frame)
    {
        ArgumentNullException.ThrowIfNull(picture);
        ArgumentNullException.ThrowIfNull(frame);
        switch (picture)
        {
            case Image image:
                var shape = frame.Around(image.AsShape());
                // En línea, su renglón hace sitio a la línea y a la sombra, como Word.
                var line = Length.FromPoints(frame.Line is null ? 0 : frame.Width);
                var shade = frame.HasShadow ? Length.FromPoints(5) : line;
                return image with { Frame = shape.IsPlainPicture ? null : shape, Room = new WrapMargins(line, line, shade, shade) };
            case PreservedInline { Shape: { } drawn } drawing:
                return drawing with { Shape = frame.Around(drawn) };
            default:
                return picture;
        }
    }

    /// <summary>
    /// Pone páginas de otro documento en el cursor: cada una en su párrafo centrado y, debajo, de dónde sale. La página y su
    /// leyenda van siempre juntas. El cursor queda detrás.
    /// </summary>
    /// <param name="pages">Cada página, con su leyenda o <c>null</c>.</param>
    public static (Document Document, TextPosition After) InsertPages(this Document document, TextPosition at, IReadOnlyList<(Image Picture, string? Caption)> pages)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(pages);
        // Un párrafo vacío a cada lado se une al texto que haya, para que la página no se mezcle con él.
        var blocks = new List<Block>();
        if (at.Offset > 0)
        {
            blocks.Add(new Paragraph(null, []));
        }

        foreach (var (picture, caption) in pages)
        {
            blocks.Add(new Paragraph(null, [picture]) { Alignment = ParagraphAlignment.Center, Format = new ParagraphFormat(FirstLineIndent: 0) { KeepWithNext = caption is not null } });
            if (caption is not null)
            {
                blocks.Add(new Paragraph("Caption", [new TextRun(caption)]) { Alignment = ParagraphAlignment.Center });
            }
        }

        blocks.Add(new Paragraph(null, []));
        return document.Paste(at, new Clipping([.. blocks]) { Styles = document.Styles });
    }
}
