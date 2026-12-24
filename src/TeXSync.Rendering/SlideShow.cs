using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>
/// La presentación como se proyecta: una página cada vez, tan grande como quepa sobre negro. Se avanza con clic, espacio,
/// Intro, las flechas o la rueda, y se sale con Esc; tras la última, una pantalla negra lo dice, como en PowerPoint.
/// Las diapositivas ocultas se saltan. No hay animaciones ni transiciones.
/// </summary>
public sealed class SlideShow : Control
{
    private readonly ImmutableArray<LaidOutPage> _pages;

    /// <summary>Páginas que se muestran, en su orden.</summary>
    private readonly ImmutableArray<int> _shown;

    private int _current;

    /// <param name="start">Página por la que empieza, desde 0. Si está oculta se muestra igual, como en PowerPoint.</param>
    public SlideShow(Document document, int start = 0)
    {
        ArgumentNullException.ThrowIfNull(document);
        _pages = PageLayout.Paginate(document);
        _shown = [.. Enumerable.Range(0, _pages.Length).Where(i => (i == start && i > 0) || !document.IsHidden(i))];
        if (_shown.IsEmpty)
        {
            _shown = [.. Enumerable.Range(0, _pages.Length)];
        }

        _current = Math.Max(_shown.IndexOf(Math.Clamp(start, 0, Math.Max(_pages.Length - 1, 0))), 0);
        Focusable = true;
        ClipToBounds = true;
    }

    /// <summary>Página que se ve, desde 0; tras la última, la última.</summary>
    public int Page => _shown.IsEmpty ? 0 : _shown[Math.Min(_current, _shown.Length - 1)];

    /// <summary>Se pasó de la última: la siguiente orden de avanzar termina.</summary>
    public bool AtEnd => _current >= _shown.Length;

    /// <summary>Se pide salir de la presentación.</summary>
    public event EventHandler? Ended;

    public void Next() => Go(_current + 1);

    public void Previous() => Go(_current - 1);

    private void Go(int position)
    {
        if (position > _shown.Length)
        {
            Ended?.Invoke(this, EventArgs.Empty);
            return;
        }

        _current = Math.Max(position, 0);
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Escape:
                Ended?.Invoke(this, EventArgs.Empty);
                break;
            case Key.Right or Key.Down or Key.PageDown or Key.Space or Key.Enter:
                Next();
                break;
            case Key.Left or Key.Up or Key.PageUp or Key.Back:
                Previous();
                break;
            case Key.Home:
                Go(0);
                break;
            case Key.End:
                Go(_shown.Length - 1);
                break;
            default:
                e.Handled = false;
                break;
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            e.Handled = true;
            Next();
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        e.Handled = true;
        if (e.Delta.Y < 0 && !AtEnd)
        {
            Next();
        }
        else if (e.Delta.Y > 0)
        {
            Previous();
        }
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        if (AtEnd)
        {
            var text = new FormattedText("Fin de la presentación. Haga clic para salir.", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 14, Brushes.White);
            context.DrawText(text, new Point((Bounds.Width - text.Width) / 2, 12));
            return;
        }

        var page = _pages[Page];
        var scale = Math.Min(Bounds.Width / page.Size.Width, Bounds.Height / page.Size.Height);
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation((Bounds.Width - (page.Size.Width * scale)) / 2, (Bounds.Height - (page.Size.Height * scale)) / 2)))
        using (context.PushClip(new Rect(page.Size)))
        {
            context.FillRectangle(Brushes.White, new Rect(page.Size));
            page.Draw(context);
        }
    }
}
