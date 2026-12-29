using Avalonia;
using Avalonia.Media.Imaging;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Una imagen que se recorta, como se ve en la página sin su giro.</summary>
/// <param name="Whole">Dónde queda la imagen entera.</param>
/// <param name="Seen">La parte que se conserva.</param>
internal readonly record struct CropFrame(Rect Whole, Rect Seen);

/// <summary>
/// Recortar una imagen, como en Word: se arrastran los bordes de lo que se conserva, o la imagen por detrás de ellos. Cada
/// arrastre es un paso del historial y la imagen original no cambia, así que el recorte se puede cambiar o quitar después.
/// </summary>
internal sealed partial class DocumentEditor
{
    /// <summary>Lo menos que se deja de un lado.</summary>
    private const double SmallestCrop = 8;

    /// <summary>La imagen que se está recortando; deja de estarlo en cuanto se elige otra cosa.</summary>
    private ImageSelection? _cropping;

    private (int Page, Point From, ImageHandle Handle, CropFrame Start, CropFrame Now)? _cropDrag;

    /// <summary>
    /// ¿Se puede recortar lo elegido? Una sola imagen, suelta. En una diapositiva también la que lleva giro, contorno o efectos,
    /// que ahí es una forma con esa imagen.
    /// </summary>
    public bool CanCrop => !ReadOnly && SelectedDrawings.Count == 1 && CurrentDrawing is { } drawing && PictureOf(drawing) is not null;

    /// <summary>La imagen elegida tiene un recorte.</summary>
    public bool IsCropped => CanCrop && PictureOf(CurrentDrawing!)!.Crop is not null;

    /// <summary>Se está recortando la imagen elegida.</summary>
    public bool IsCropping => _cropping is not null && _cropping == SelectedImage && CanCrop;

    /// <summary>Empieza a recortar la imagen elegida o, si ya se estaba, termina.</summary>
    public void ToggleCrop()
    {
        _cropping = IsCropping || !CanCrop ? null : SelectedImage;
        _cropDrag = null;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Termina de recortar; la imagen sigue elegida. Devuelve si se estaba recortando.</summary>
    public bool EndCrop()
    {
        if (!IsCropping)
        {
            return false;
        }

        ToggleCrop();
        return true;
    }

    /// <summary>Vuelve a mostrar la imagen entera, a la misma escala.</summary>
    public void ResetCrop()
    {
        if (IsCropped && Placed(SelectedImage!) is ({ } page, { }) && FrameOn(page) is { } frame)
        {
            Recrop(page, frame with { Seen = frame.Whole });
        }
    }

    /// <summary>
    /// Recorta la imagen elegida a una proporción (ancho entre alto): lo más grande que cabe en ella, alrededor de lo que se
    /// veía. Queda recortándose, para mover la imagen dentro.
    /// </summary>
    public void CropTo(double ratio)
    {
        if (!CanCrop || Placed(SelectedImage!) is not (var page, { }) || FrameOn(page) is not { } frame)
        {
            return;
        }

        var whole = frame.Whole;
        var width = Math.Min(whole.Width, whole.Height * ratio);
        var size = new Size(width, width / ratio);
        var center = frame.Seen.Center;
        _cropping = SelectedImage;
        Recrop(page, frame with
        {
            Seen = new Rect(new Point(
                Math.Clamp(center.X - (size.Width / 2), whole.Left, Math.Max(whole.Right - size.Width, whole.Left)),
                Math.Clamp(center.Y - (size.Height / 2), whole.Top, Math.Max(whole.Bottom - size.Height, whole.Top))), size),
        });
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Lo que se está recortando en una página, con lo que se lleva arrastrado; <c>null</c> si no es en ella.</summary>
    internal (CropFrame Frame, Rect Box, double Angle, Bitmap? Picture, bool FlipHorizontal, bool FlipVertical)? CropOn(int page)
    {
        if (!IsCropping || SelectedDrawing(page) is not { } drawn || FrameOn(page) is not { } frame)
        {
            return null;
        }

        var shape = PictureOf(CurrentDrawing!)!;
        var picture = ((drawn as ImagePrimitive)?.Framed ?? drawn as ShapePrimitive)?.Items.OfType<ImagePrimitive>().FirstOrDefault() ?? drawn as ImagePrimitive;
        return (_cropDrag is { } drag && drag.Page == page ? drag.Now : frame, drawn.Box, shape.Rotation, picture?.Bitmap, shape.FlipHorizontal, shape.FlipVertical);
    }

    /// <summary>Las asas de recortar: las esquinas y el medio de cada lado de lo que se conserva.</summary>
    internal static IEnumerable<(ImageHandle Handle, Point At)> CropHandles(Rect seen) =>
    [
        (ImageHandle.TopLeft, seen.TopLeft), (ImageHandle.TopRight, seen.TopRight), (ImageHandle.BottomLeft, seen.BottomLeft), (ImageHandle.BottomRight, seen.BottomRight),
        (ImageHandle.Left, new Point(seen.Left, seen.Center.Y)), (ImageHandle.Right, new Point(seen.Right, seen.Center.Y)),
        (ImageHandle.Top, new Point(seen.Center.X, seen.Top)), (ImageHandle.Bottom, new Point(seen.Center.X, seen.Bottom)),
    ];

    /// <summary>
    /// La imagen de un objeto como forma, con su recorte y su giro; <c>null</c> si no es una imagen que se pueda recortar. Un
    /// dibujo hecho con código de LaTeX no se recorta: al guardarlo quedaría una foto en lugar de su código.
    /// </summary>
    private Shape? PictureOf(Inline drawing) => drawing switch
    {
        Image image when Document.Resources.Find(image.ResourceId)?.Drawing is null => image.AsShape(),
        PreservedInline { Shape: { Picture.Length: > 0, Children.IsEmpty: true } shape } when Document.ArePlaced() => shape,
        _ => null,
    };

    private CropFrame? FrameOn(int page)
    {
        if (SelectedDrawing(page) is not { Box: { Width: > 0, Height: > 0 } box } || PictureOf(CurrentDrawing!) is not { } shape)
        {
            return null;
        }

        var crop = Turned(shape.Crop ?? default, shape);
        var (width, height) = (1 - crop.Left - crop.Right, 1 - crop.Top - crop.Bottom);
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        (width, height) = (box.Width / width, box.Height / height);
        return new CropFrame(new Rect(box.X - (crop.Left * width), box.Y - (crop.Top * height), width, height), box);
    }

    /// <summary>De los lados del archivo de la imagen a los que se ven, y al revés: si está volteada, se cambian.</summary>
    private static ImageCrop Turned(ImageCrop crop, Shape shape)
    {
        crop = shape.FlipHorizontal ? crop with { Left = crop.Right, Right = crop.Left } : crop;
        return shape.FlipVertical ? crop with { Top = crop.Bottom, Bottom = crop.Top } : crop;
    }

    private ImageHandle? CropHandleAt(int page, Point point)
    {
        if (CropOn(page) is not var (frame, box, angle, _, _, _))
        {
            return null;
        }

        point = box.Center + Rotated(point - box.Center, -angle);
        const double reach = HandleSize;
        foreach (var (handle, at) in CropHandles(frame.Seen))
        {
            if (Math.Abs(point.X - at.X) <= reach && Math.Abs(point.Y - at.Y) <= reach)
            {
                return handle;
            }
        }

        return frame.Whole.Union(frame.Seen).Contains(point) ? ImageHandle.Body : null;
    }

    private static Vector Rotated(Vector vector, double degrees)
    {
        var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
        return new Vector((vector.X * cos) - (vector.Y * sin), (vector.X * sin) + (vector.Y * cos));
    }

    /// <summary>Clic mientras se recorta: empieza a arrastrar un borde o la imagen; fuera de ella, termina y es un clic normal.</summary>
    private ImageHandle? PressCrop(int page, Point point)
    {
        if (CropHandleAt(page, point) is { } handle && FrameOn(page) is { } frame)
        {
            _cropDrag = (page, point, handle, frame, frame);
            return handle;
        }

        EndCrop();
        return null;
    }

    /// <param name="even">Con Ctrl, el lado de enfrente se recorta lo mismo.</param>
    /// <param name="proportional">Con Mayús, una esquina conserva la proporción de lo que se ve.</param>
    private void DragCrop(int page, Point point, bool even, bool proportional)
    {
        if (_cropDrag is not { } drag || drag.Page != page)
        {
            return;
        }

        var by = Rotated(point - drag.From, -(CropOn(page)?.Angle ?? 0));
        var now = drag.Handle == ImageHandle.Body ? Slid(drag.Start, by) : Cut(drag.Start, drag.Handle, by, even, proportional);
        if (now != drag.Now)
        {
            _cropDrag = drag with { Now = now };
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>La imagen movida por detrás de lo que se ve, sin que deje de llenarlo.</summary>
    private static CropFrame Slid(CropFrame frame, Vector by)
    {
        var (whole, seen) = frame;
        double Slide(double at, double length, double from, double to, double move) => to - length < from ? Math.Clamp(at + move, to - length, from) : at;
        return frame with { Whole = whole.WithX(Slide(whole.X, whole.Width, seen.Left, seen.Right, by.X)).WithY(Slide(whole.Y, whole.Height, seen.Top, seen.Bottom, by.Y)) };
    }

    private static CropFrame Cut(CropFrame frame, ImageHandle handle, Vector by, bool even, bool proportional)
    {
        var seen = frame.Seen;
        // Hasta el borde de la imagen; si el archivo ya traía margen de más, hasta él.
        var limit = frame.Whole.Union(seen);
        var x = handle is ImageHandle.Left or ImageHandle.TopLeft or ImageHandle.BottomLeft ? -1 : handle is ImageHandle.Right or ImageHandle.TopRight or ImageHandle.BottomRight ? 1 : 0;
        var y = handle is ImageHandle.Top or ImageHandle.TopLeft or ImageHandle.TopRight ? -1 : handle is ImageHandle.Bottom or ImageHandle.BottomLeft or ImageHandle.BottomRight ? 1 : 0;
        var (growX, growY) = (x * by.X, y * by.Y);

        // Cuánto puede crecer o encoger cada lado que se arrastra.
        static (double Least, double Most) Room(int side, double from, double to, double low, double high, bool even)
        {
            var (before, after) = (from - low, high - to);
            var smallest = Math.Min(SmallestCrop, to - from);
            return (-(to - from - smallest) / (even ? 2 : 1), even ? Math.Min(before, after) : side < 0 ? before : after);
        }

        var roomX = Room(x, seen.Left, seen.Right, limit.Left, limit.Right, even);
        var roomY = Room(y, seen.Top, seen.Bottom, limit.Top, limit.Bottom, even);
        if (proportional && x != 0 && y != 0)
        {
            var ratio = seen.Height / seen.Width;
            growX = Math.Abs(growX * ratio) > Math.Abs(growY) ? growX : growY / ratio;
            growX = Math.Clamp(growX, Math.Max(roomX.Least, roomY.Least / ratio), Math.Min(roomX.Most, roomY.Most / ratio));
            growY = growX * ratio;
        }
        else
        {
            (growX, growY) = (x == 0 ? 0 : Math.Clamp(growX, roomX.Least, roomX.Most), y == 0 ? 0 : Math.Clamp(growY, roomY.Least, roomY.Most));
        }

        return frame with
        {
            Seen = new Rect(
                new Point(seen.Left - (x < 0 || (even && x != 0) ? growX : 0), seen.Top - (y < 0 || (even && y != 0) ? growY : 0)),
                new Point(seen.Right + (x > 0 || (even && x != 0) ? growX : 0), seen.Bottom + (y > 0 || (even && y != 0) ? growY : 0))),
        };
    }

    private void ReleaseCrop()
    {
        if (_cropDrag is not { } drag)
        {
            return;
        }

        _cropDrag = null;
        if (drag.Now != drag.Start && IsCropping)
        {
            Recrop(drag.Page, drag.Now);
        }
    }

    /// <summary>Pone el recorte: lo que se conserva sigue donde estaba, a la misma escala.</summary>
    private void Recrop(int page, CropFrame frame)
    {
        if (SelectedImage is not { } selected || CurrentDrawing is not { } drawing || PictureOf(drawing) is not { } shape || SelectedDrawing(page) is not { Box: var box })
        {
            return;
        }

        // Con la precisión de los archivos de Office, para que al abrirlo sea el mismo.
        static double Part(double from, double to, double length) => Math.Round((to - from) / length, 5);
        var (whole, seen) = frame;
        var crop = Turned(new ImageCrop(Part(whole.Left, seen.Left, whole.Width), Part(whole.Top, seen.Top, whole.Height), Part(seen.Right, whole.Right, whole.Width), Part(seen.Bottom, whole.Bottom, whole.Height)), shape);
        ImageCrop? cut = crop == default ? null : crop;
        static Length Scaled(Length length, double by) => new((long)Math.Round(length.Emu * by));
        var edited = Sizing(drawing, Scaled(shape.Width, seen.Width / box.Width), Scaled(shape.Height, seen.Height / box.Height));
        edited = edited switch
        {
            Image image => image with { Crop = cut },
            PreservedInline { Shape: { } own } preserved => preserved with { Shape = own with { Crop = cut } },
            _ => edited,
        };

        // Girada, lo que gira es el centro: se mueve en la dirección de sus lados.
        var center = box.Center + Rotated(seen.Center - box.Center, shape.Rotation);
        var moved = center - new Vector(seen.Width / 2, seen.Height / 2) - box.Position;
        if (PageLayout.PlacementOf(drawing) is { } floating)
        {
            edited = Placing(edited, floating with
            {
                OffsetX = floating.OffsetX is { } x ? new Length(x.Emu + ToLength(moved.X).Emu) : null,
                OffsetY = floating.OffsetY is { } y ? new Length(y.Emu + ToLength(moved.Y).Emu) : null,
            });
        }

        if (edited.Fingerprint != drawing.Fingerprint)
        {
            var paragraph = Document.ParagraphAt(selected.Paragraph);
            Commit(null, Document.ReplaceAt(selected.Paragraph, paragraph.ReplaceInline(selected.Inline, edited)), Caret, Anchor, selected);
        }
    }
}
