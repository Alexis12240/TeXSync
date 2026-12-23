using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;

namespace TeXSync.App;

/// <summary>
/// Los grupos de una pestaña de la cinta cuando no caben en la ventana: una flecha en el borde lleva a los que quedan
/// fuera, como en Office; la rueda del ratón también. Si caben, no se ve ninguna.
/// </summary>
internal sealed class RibbonScroller : Panel
{
    private const double Step = 160;

    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly RepeatButton _left;
    private readonly RepeatButton _right;

    private RibbonScroller(Control groups)
    {
        _scroll.Content = groups;
        _left = Arrow("\ue5cb", "Ver los grupos de la izquierda", HorizontalAlignment.Left, -Step);
        _right = Arrow("\ue5cc", "Ver los grupos de la derecha", HorizontalAlignment.Right, Step);
        Children.AddRange([_scroll, _left, _right]);
        _scroll.ScrollChanged += (_, _) => ShowArrows();
        _scroll.SizeChanged += (_, _) => ShowArrows();
        _scroll.PointerWheelChanged += OnWheel;
    }

    /// <summary>Pone los grupos de <paramref name="panel"/>, el de una pestaña, dentro de uno que se desplaza.</summary>
    public static void Wrap(Border panel)
    {
        if (panel.Child is { } groups and not RibbonScroller)
        {
            panel.Child = null;
            panel.Child = new RibbonScroller(groups);
        }
    }

    private double Hidden => _scroll.Extent.Width - _scroll.Viewport.Width;

    private RepeatButton Arrow(string icon, string tip, HorizontalAlignment side, double step)
    {
        var button = new RepeatButton
        {
            Content = new TextBlock { Classes = { "icon" }, Text = icon },
            Classes = { "ribbonArrow" },
            HorizontalAlignment = side,
            VerticalAlignment = VerticalAlignment.Stretch,
            Focusable = false,
            IsVisible = false,
        };
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => Move(step);
        return button;
    }

    private void Move(double step) =>
        _scroll.Offset = new Vector(Math.Clamp(_scroll.Offset.X + step, 0, Math.Max(0, Hidden)), 0);

    private void ShowArrows()
    {
        _left.IsVisible = _scroll.Offset.X > 0.5;
        _right.IsVisible = _scroll.Offset.X < Hidden - 0.5;
    }

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (Hidden > 0.5 && !e.Handled)
        {
            Move(-(e.Delta.Y + e.Delta.X) * Step / 2);
            e.Handled = true;
        }
    }
}
