using Avalonia;
using TeXSync.Model;
using TeXSync.Pdfium;

namespace TeXSync.Rendering;

/// <summary>Por dónde se agarra el recorte: una esquina, un borde o la imagen, que se mueve por debajo.</summary>
[Flags]
internal enum CropSide
{
    Picture = 0,
    Left = 1,
    Top = 2,
    Right = 4,
    Bottom = 8,
}

/// <summary>La imagen que se recorta, como se ve en su página: entera, y la parte que queda.</summary>
/// <param name="Full">Donde iría la imagen entera.</param>
/// <param name="Kept">La parte que se conserva.</param>
/// <param name="Around">Centro alrededor del que gira.</param>
/// <param name="Angle">Su giro, en grados.</param>
internal sealed record CropView(ImagePrimitive Picture, Rect Full, Rect Kept, Point Around, double Angle, bool FlipHorizontal, bool FlipVertical)
{
    /// <summary>De la imagen sin girar a la página.</summary>
    public Matrix Turn => TurnBy(Angle);

    /// <summary>Un punto de la página, donde caería sin el giro.</summary>
    public Point Unturned(Point point) => Angle == 0 ? point : point.Transform(TurnBy(-Angle));

    private Matrix TurnBy(double angle) => Matrix.CreateTranslation(-Around.X, -Around.Y) * Matrix.CreateRotation(angle * Math.PI / 180) * Matrix.CreateTranslation(Around.X, Around.Y);
}

/// <summary>Recortar una imagen arrastrando sus bordes, ponerle marco y traer páginas de un PDF.</summary>
internal sealed partial class DocumentEditor
{
    /// <summary>Lo menos que puede quedar de una imagen al recortarla, en cada sentido.</summary>
    private const double LeastCrop = 8;

    /// <summary>Largo de las marcas de recorte.</summary>
    internal const double CropMark = 18;

    /// <summary>A qué distancia de un borde se agarra, en la página: menos cuanto más de cerca se ve.</summary>
    internal double CropReach { get; set; } = 9;

    private (CropView Start, int Page, CropSide Side, Point From, CropView Now)? _cropDrag;

    /// <summary>¿Hay una sola imagen elegida?</summary>
    public bool CanFrame => !ReadOnly && SelectedDrawings.Count == 1 && CurrentDrawing?.IsPicture() == true;

    /// <summary>
    /// ¿Se puede recortar? Un dibujo hecho con código de LaTeX, no: en el <c>.tex</c> quedaría una foto en lugar de su código. Si ya
    /// venía recortado, se puede mostrar entero.
    /// </summary>
    public bool CanCrop => CanFrame && Document.Resources.Find(CurrentDrawing is Image image ? image.ResourceId : ((PreservedInline)CurrentDrawing!).Shape!.Picture!)?.Drawing is null;

    /// <summary>¿Se está recortando la imagen elegida? Acaba al elegir otra cosa, con <see cref="EndCrop"/> o con un clic fuera.</summary>
    public bool IsCropping { get; private set; }

    /// <summary>¿La imagen elegida tiene partes recortadas?</summary>
    public bool IsCropped => CurrentDrawing is { } picture && picture.IsPicture() && picture.CropOf() != default;

    /// <summary>Empieza a recortar la imagen elegida.</summary>
    public void StartCrop()
    {
        if (CanCrop && !IsCropping)
        {
            IsCropping = true;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Deja de recortar; devuelve si se estaba recortando. Lo recortado se queda.</summary>
    public bool EndCrop()
    {
        if (!IsCropping)
        {
            return false;
        }

        (IsCropping, _cropDrag) = (false, null);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Vuelve a mostrar entera la imagen elegida, sin cambiar su escala.</summary>
    public void ClearCrop()
    {
        if (CanFrame && IsCropped && SelectedImage is { } selected && Placed(selected) is (_, { } placed) && ViewOf(placed) is { } view)
        {
            Keep(view, view with { Kept = view.Full });
        }
    }

    /// <summary>La imagen que se recorta en una página, con el arrastre en curso; <c>null</c> si no es en ella.</summary>
    internal CropView? CropOn(int page) => !IsCropping ? null : _cropDrag is { } drag ? drag.Page == page ? drag.Now : null
        : page < Pages.Length && SelectedDrawing(page) is { } drawn ? ViewOf(drawn) : null;

    /// <summary>Qué se agarraría del recorte en un punto; <c>null</c> fuera de la imagen.</summary>
    internal CropSide? CropSideAt(int page, Point point)
    {
        if (CropOn(page) is not { } view)
        {
            return null;
        }

        var (at, kept) = (view.Unturned(point), view.Kept);
        // En una imagen pequeña las marcas no se tapan entre sí: siempre queda centro por donde moverla.
        var reach = Math.Min(CropReach, Math.Min(kept.Width, kept.Height) / 4);
        if (!kept.Inflate(CropReach).Contains(at))
        {
            return view.Full.Contains(at) ? CropSide.Picture : null;
        }

        var side = CropSide.Picture;
        side |= at.X <= kept.Left + reach ? CropSide.Left : at.X >= kept.Right - reach ? CropSide.Right : 0;
        side |= at.Y <= kept.Top + reach ? CropSide.Top : at.Y >= kept.Bottom - reach ? CropSide.Bottom : 0;
        return side;
    }

    /// <summary>Un clic mientras se recorta: agarra un borde o la imagen, o fuera de ella acaba. Devuelve si el clic era para esto.</summary>
    private bool PressCrop(int page, Point point)
    {
        if (!IsCropping)
        {
            return false;
        }

        if (CropSideAt(page, point) is { } side && CropOn(page) is { } view)
        {
            _cropDrag = (view, page, side, point, view);
            return true;
        }

        EndCrop();
        return false;
    }

    /// <summary>El arrastre: se ve cómo queda, y el documento cambia al soltar.</summary>
    private bool DragCrop(int page, Point point)
    {
        if (_cropDrag is not { } drag)
        {
            return false;
        }

        if (page == drag.Page)
        {
            _cropDrag = drag with { Now = Dragged(drag.Start, drag.Side, drag.Start.Unturned(point) - drag.Start.Unturned(drag.From)) };
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }

        return true;
    }

    private bool ReleaseCrop()
    {
        if (_cropDrag is not { } drag)
        {
            return false;
        }

        _cropDrag = null;
        Keep(drag.Start, drag.Now);
        return true;
    }

    private static CropView Dragged(CropView start, CropSide side, Vector by)
    {
        // De un recorte que deja margen vacío (los hay en Word) se parte de lo que ya había.
        var (full, kept, whole) = (start.Full, start.Kept, start.Full.Union(start.Kept));
        if (side == CropSide.Picture)
        {
            static double Within(double value, double low, double high) => low > high ? 0 : Math.Clamp(value, low, high);
            return start with { Full = full.Translate(new Vector(Within(by.X, kept.Right - full.Right, kept.Left - full.Left), Within(by.Y, kept.Bottom - full.Bottom, kept.Top - full.Top))) };
        }

        var (left, top, right, bottom) = (kept.Left, kept.Top, kept.Right, kept.Bottom);
        if (side.HasFlag(CropSide.Left))
        {
            left = Math.Clamp(left + by.X, whole.Left, Math.Max(right - LeastCrop, whole.Left));
        }
        else if (side.HasFlag(CropSide.Right))
        {
            right = Math.Clamp(right + by.X, Math.Min(left + LeastCrop, whole.Right), whole.Right);
        }

        if (side.HasFlag(CropSide.Top))
        {
            top = Math.Clamp(top + by.Y, whole.Top, Math.Max(bottom - LeastCrop, whole.Top));
        }
        else if (side.HasFlag(CropSide.Bottom))
        {
            bottom = Math.Clamp(bottom + by.Y, Math.Min(top + LeastCrop, whole.Bottom), whole.Bottom);
        }

        return start with { Kept = new Rect(new Point(left, top), new Point(right, bottom)) };
    }

    /// <summary>Guarda un recorte como un paso del historial. Lo que queda de una imagen que flota no se mueve de su sitio.</summary>
    private void Keep(CropView before, CropView after)
    {
        if ((before.Full == after.Full && before.Kept == after.Kept) || SelectedImage is not { } selected || CurrentDrawing is not { } drawing || Placed(selected) is not (_, { } placed))
        {
            return;
        }

        var (full, kept) = (after.Full, after.Kept);

        // Office guarda cada lado en cienmilésimas: con eso se lee igual que se escribió.
        static double Part(double cut, double length) => Math.Round(cut / length, 5) is var part && part == 0 ? 0 : part;
        var (left, top, right, bottom) = (Part(kept.Left - full.Left, full.Width), Part(kept.Top - full.Top, full.Height), Part(full.Right - kept.Right, full.Width), Part(full.Bottom - kept.Bottom, full.Height));
        (left, right) = after.FlipHorizontal ? (right, left) : (left, right);
        (top, bottom) = after.FlipVertical ? (bottom, top) : (top, bottom);
        var (width, height) = drawing is Image image ? (image.Width, image.Height) : (((PreservedInline)drawing).Shape!.Width, ((PreservedInline)drawing).Shape!.Height);
        width = Math.Abs(kept.Width - before.Kept.Width) < 0.001 ? width : ToLength(kept.Width);
        height = Math.Abs(kept.Height - before.Kept.Height) < 0.001 ? height : ToLength(kept.Height);
        var changed = drawing.WithCrop(new ImageCrop(left, top, right, bottom), width, height);
        if (PageLayout.PlacementOf(drawing) is { } floating && kept != before.Kept)
        {
            // Gira alrededor de su centro, que es ahora el de lo que queda.
            var center = kept.Center.Transform(after.Turn);
            changed = Placing(changed, floating with
            {
                OffsetX = ToLength(center.X - (kept.Width / 2) - placed.Frame.X),
                AlignX = PositionAlignment.None,
                OffsetY = ToLength(center.Y - (kept.Height / 2) - placed.Frame.Y),
                AlignY = PositionAlignment.None,
            });
        }

        var paragraph = Document.ParagraphAt(selected.Paragraph);
        Commit(null, Document.ReplaceAt(selected.Paragraph, paragraph.ReplaceInline(selected.Inline, changed)), Caret, Anchor, selected);
    }

    private static CropView? ViewOf(IDrawn drawn)
    {
        var shape = drawn as ShapePrimitive ?? (drawn as ImagePrimitive)?.Framed;
        if ((shape?.Items.OfType<ImagePrimitive>().FirstOrDefault() ?? drawn as ImagePrimitive) is not { } picture)
        {
            return null;
        }

        var (box, crop) = (drawn.Box, picture.Source.Crop ?? default);
        var (flipX, flipY) = (shape?.FlipHorizontal ?? false, shape?.FlipVertical ?? false);
        var (left, right) = flipX ? (crop.Right, crop.Left) : (crop.Left, crop.Right);
        var (top, bottom) = flipY ? (crop.Bottom, crop.Top) : (crop.Top, crop.Bottom);
        var (width, height) = (box.Width / Math.Max(1 - left - right, 0.001), box.Height / Math.Max(1 - top - bottom, 0.001));
        return new CropView(picture, new Rect(box.X - (left * width), box.Y - (top * height), width, height), box, box.Center, shape?.Angle ?? 0, flipX, flipY);
    }

    // ---- Marco ----

    /// <summary>El marco de la imagen elegida.</summary>
    public PictureFrame CurrentFrame => PictureFrame.Of(CurrentDrawing);

    /// <summary>Pone o quita el marco de las imágenes elegidas, que lo siguen estando.</summary>
    public void SetFrame(PictureFrame frame) => ChangeSelected(drawing => drawing.IsPicture() ? drawing.WithFrame(frame) : drawing);

    // ---- Páginas de un PDF ----

    /// <summary>
    /// Pone en el cursor páginas de un PDF, cada una con su marco y su leyenda, sin que pasen del ancho ni del alto de la hoja. En una
    /// presentación van una al lado de otra en la diapositiva. Devuelve <c>false</c> si alguna no se puede leer.
    /// </summary>
    /// <param name="pages">Cada página en un PDF suyo, con su leyenda o <c>null</c>.</param>
    public bool InsertPages(IReadOnlyList<(byte[] Pdf, string? Caption)> pages, PictureFrame frame)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(frame);
        if (Caret is null || pages.Count == 0)
        {
            return false;
        }

        var slides = HasSlides && _story is null;
        var page = slides ? Document.PageOf(CurrentSlide) : CurrentPage;
        var gap = slides ? page.Width.Points * 0.04 : 0;
        // Un poco menos que el texto, para que se vea que es una hoja dentro de otra y quepa su leyenda.
        var room = slides
            ? new Size(((page.Width.Points * 0.9) - (gap * (pages.Count - 1))) / pages.Count, page.Height.Points * 0.78)
            : new Size(ColumnWidth(page) * 0.8, (Pages[0].Content.Height / Units.DipPerInch * 72) * 0.8);
        var resources = Document.Resources;
        var ready = new List<(Image Picture, string? Caption)>();
        foreach (var (pdf, caption) in pages)
        {
            if (Pictures.PageSize(pdf) is not { } size || Pictures.WithPixels(new Resource("application/pdf", pdf), onPaper: true) is not { Vector: not null } resource)
            {
                return false;
            }

            (resources, var id) = resources.Add(resource, "png");
            var scale = Math.Min(slides ? double.MaxValue : 1, Math.Min(room.Width / size.Width, room.Height / size.Height));
            ready.Add(((Image)new Image(id, Length.FromPoints(size.Width * scale), Length.FromPoints(size.Height * scale)).WithFrame(frame), caption));
        }

        if (!slides)
        {
            Edit(null, (document, at) => (document with { Resources = resources }).InsertPages(at, ready));
            return true;
        }

        var (changed, slide) = (Document with { Resources = resources }, CurrentSlide);
        var left = (page.Width.Points - ready.Sum(r => r.Picture.Width.Points) - (gap * (ready.Count - 1))) / 2;
        var last = 0;
        foreach (var (picture, caption) in ready)
        {
            var (width, height) = (picture.Width.Points, picture.Height.Points);
            var top = (page.Height.Points - height - (caption is null ? 0 : 28)) / 2;
            if (caption is not null)
            {
                var text = new Paragraph(null, [new TextRun(caption, new RunFormat(Size: 12))]) { Alignment = ParagraphAlignment.Center };
                var wide = Math.Max(width, (page.Width.Points * 0.9 / ready.Count) - gap);
                (changed, _) = changed.AddObject(slide, Editing.NewTextBox() with
                {
                    Fill = null,
                    Line = null,
                    Blocks = [text],
                    Width = Length.FromPoints(wide),
                    Height = Length.FromPoints(24),
                    Floating = Slides.At(Length.FromPoints(left + ((width - wide) / 2)), Length.FromPoints(top + height + 4), 0),
                });
            }

            (changed, last) = changed.AddObject(slide, picture.AsShape() with { Floating = Slides.At(Length.FromPoints(left), Length.FromPoints(top), 0) });
            left += width + gap;
        }

        Commit(null, changed, new TextPosition(BlockPath.Top(slide), 0), null, new ImageSelection(BlockPath.Top(slide), last));
        return true;
    }

    /// <summary>Ancho de la columna de texto de una hoja, en puntos.</summary>
    private static double ColumnWidth(PageSetup page)
    {
        var text = page.TextWidth().Points;
        return page.Columns is { Count: > 1 } columns ? (text - (columns.Spacing.Points * (columns.Count - 1))) / columns.Count : text;
    }
}
