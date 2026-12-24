using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Skia;
using SkiaSharp;

namespace TeXSync.App;

/// <summary>
/// Algo que se mueve solo. Se dibuja en el hilo de composición, no en el de la interfaz: abrir un documento o maquetar una
/// página no le quita cuadros.
/// </summary>
internal abstract class LiveVisual : Control
{
    private CompositionCustomVisual? _visual;

    protected LiveVisual() => IsHitTestVisible = false;

    protected abstract LivePainter CreatePainter();

    /// <summary>Le dice al dibujante cómo está todo: al entrar en la ventana empieza de cero.</summary>
    protected abstract void Describe();

    protected void Send(object message) => _visual?.SendHandlerMessage(message);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (ElementComposition.GetElementVisual(this) is not { } own)
        {
            return;
        }

        _visual = own.Compositor.CreateCustomVisual(CreatePainter());
        _visual.Size = new Vector(Bounds.Width, Bounds.Height);
        ElementComposition.SetElementChildVisual(this, _visual);
        Describe();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        ElementComposition.SetElementChildVisual(this, null);
        _visual = null;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty && _visual is not null)
        {
            _visual.Size = new Vector(Bounds.Width, Bounds.Height);
        }
    }
}

/// <summary>Dibuja un <see cref="LiveVisual"/>. Oculto no trabaja: cada cuadro se pide al terminar el anterior.</summary>
internal abstract class LivePainter : CompositionCustomVisualHandler
{
    /// <summary>Un cuadro que tardó, como los primeros de la app, cuenta poco: se espera en vez de saltarse un trozo.</summary>
    private const double Longest = 50;

    private TimeSpan _last;

    /// <summary>Milisegundos entre cuadros: 0, todos los de la pantalla; <c>null</c>, está quieto.</summary>
    protected abstract double? Pace { get; }

    /// <summary>Sin tarjeta gráfica se dibuja con el procesador: conviene gastar menos.</summary>
    protected bool Slow { get; private set; }

    /// <summary>Pasa el tiempo, en milisegundos.</summary>
    protected abstract void Advance(double elapsed);

    protected abstract void Take(object message);

    protected abstract void Draw(SKCanvas canvas, double width, double height);

    /// <summary>La parte que ocupa, para no volver a dibujar el resto de la ventana.</summary>
    protected virtual Rect Area => new(0, 0, EffectiveSize.X, EffectiveSize.Y);

    public sealed override void OnMessage(object message)
    {
        var before = Area;
        Take(message);
        _last = CompositionNow;
        Invalidate(before.Union(Area));
        RegisterForNextAnimationFrameUpdate();
    }

    public sealed override void OnAnimationFrameUpdate()
    {
        if (Pace is not { } pace)
        {
            return;
        }

        var elapsed = (CompositionNow - _last).TotalMilliseconds;
        if (elapsed < pace - 4)
        {
            RegisterForNextAnimationFrameUpdate();
            return;
        }

        _last = CompositionNow;
        var before = Area;
        Advance(Math.Min(elapsed, Math.Max(Longest, pace)));
        Invalidate(before.Union(Area));
    }

    public sealed override void OnRender(ImmediateDrawingContext drawingContext)
    {
        if (drawingContext.TryGetFeature<ISkiaSharpApiLeaseFeature>() is { } feature && EffectiveSize is { X: >= 1, Y: >= 1 } size)
        {
            using var lease = feature.Lease();
            Slow = lease.GrContext is null;
            Draw(lease.SkCanvas, size.X, size.Y);
        }

        if (Pace is not null)
        {
            RegisterForNextAnimationFrameUpdate();
        }
    }

    /// <summary>
    /// Llena un rectángulo con un sombreador. Con tarjeta gráfica, a tamaño completo; sin ella se calcula más chico y se
    /// estira, que en un degradado casi no se nota.
    /// </summary>
    protected void Fill(SKCanvas canvas, SKShader shader, double width, double height, double coarse)
    {
        using var paint = new SKPaint { Shader = shader, IsDither = true };
        if (!Slow)
        {
            canvas.DrawRect(0, 0, (float)width, (float)height, paint);
            return;
        }

        var (w, h) = ((int)Math.Ceiling(width / coarse), (int)Math.Ceiling(height / coarse));
        using var small = SKSurface.Create(new SKImageInfo(w, h, SKImageInfo.PlatformColorType, SKAlphaType.Premul));
        small.Canvas.Scale((float)(1 / coarse));
        small.Canvas.DrawRect(0, 0, (float)(w * coarse), (float)(h * coarse), paint);
        using var image = small.Snapshot();
        canvas.DrawImage(image, new SKRect(0, 0, (float)(w * coarse), (float)(h * coarse)), new SKSamplingOptions(SKFilterMode.Linear));
    }

    protected static SKRuntimeEffect Compile(string code) =>
        SKRuntimeEffect.CreateShader(code, out var errors) ?? throw new InvalidOperationException(errors);
}
