using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Threading;

namespace TeXSync.App;

/// <summary>
/// Los grupos de una pestaña de la cinta. Cuando no caben en la ventana, los de la derecha se recogen en un botón con su
/// nombre que los abre debajo, como en Office; si ni así caben, una flecha en el borde lleva a los que quedan fuera, y la
/// rueda del ratón también. En la cinta de una línea, los que no caben en su alto van siempre en su botón.
/// </summary>
internal sealed class RibbonGroups : Panel
{
    private const double Step = 160;

    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly RepeatButton _left;
    private readonly RepeatButton _right;
    private readonly StackPanel _groups;

    /// <summary>Los grupos recogidos y el botón que ocupa su sitio.</summary>
    private readonly Dictionary<DockPanel, Button> _folded = [];

    /// <summary>Lo que ocupa cada grupo abierto en la cinta, medido la última vez que lo estuvo.</summary>
    private readonly Dictionary<Control, double> _widths = [];

    private bool _fitting;

    private RibbonGroups(StackPanel groups)
    {
        _groups = groups;
        _scroll.Content = groups;
        _left = Arrow("\ue5cb", "Ver los grupos de la izquierda", HorizontalAlignment.Left, -Step);
        _right = Arrow("\ue5cc", "Ver los grupos de la derecha", HorizontalAlignment.Right, Step);
        Children.AddRange([_scroll, _left, _right]);
        _scroll.ScrollChanged += (_, _) => ShowArrows();
        _scroll.SizeChanged += (_, _) => ShowArrows();
        _scroll.PointerWheelChanged += OnWheel;
        SizeChanged += (_, _) => Fit();
        _groups.SizeChanged += (_, _) => Dispatcher.UIThread.Post(Fit, DispatcherPriority.Loaded);
    }

    /// <summary>Los botones de cada grupo van en una sola fila, sin su nombre.</summary>
    public bool OneLine
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                Unfold();
                foreach (var group in _groups.Children.OfType<DockPanel>())
                {
                    group.Classes.Set("flat", value);
                }

                _widths.Clear();
                Dispatcher.UIThread.Post(Fit, DispatcherPriority.Loaded);
            }
        }
    }

    /// <summary>Lo que ocuparían, abiertos, todos los grupos menos <paramref name="group"/>.</summary>
    public double WidthWithout(DockPanel group) =>
        _groups.Children.Where(c => c.IsVisible).Select(c => c is Button { Tag: DockPanel folded } ? folded : c).Where(c => c != group).Sum(WidthOf);

    /// <summary>El contenido de <paramref name="group"/> cambió: si estaba recogido se abre, para ver si ahora cabe.</summary>
    public void Reopen(DockPanel group)
    {
        if (_folded.ContainsKey(group))
        {
            Open(group);
        }
    }

    /// <summary>Los grupos de una pestaña, por uno de ellos, aunque esté recogido.</summary>
    public static RibbonGroups? Of(TabItem tab) => (tab.Content as Border)?.Child as RibbonGroups;

    private double WidthOf(Control child)
    {
        if (child is not DockPanel group || !_folded.ContainsKey(group))
        {
            _widths[child] = child.DesiredSize.Width;
        }

        return _widths.GetValueOrDefault(child);
    }

    /// <summary>No cabe en una fila. Se mide suelto: en la cinta de una línea, su sitio ya recorta la altura.</summary>
    private static bool IsTall(DockPanel group)
    {
        group.Measure(Size.Infinity);
        var tall = group.DesiredSize.Height > 38;
        group.InvalidateMeasure();
        return tall;
    }

    /// <summary>Recoge los grupos que no caben, empezando por la derecha, y vuelve a abrir los que ya caben.</summary>
    private void Fit()
    {
        if (_fitting || Bounds.Width < 1 || !IsEffectivelyVisible)
        {
            return;
        }

        _fitting = true;
        try
        {
            const double folded = 84;
            var shown = _groups.Children.Where(c => c.IsVisible).Select(c => c is Button { Tag: DockPanel g } ? g : c).ToList();
            var total = shown.Sum(WidthOf);
            var fold = new HashSet<DockPanel>();
            foreach (var group in shown.OfType<DockPanel>().Where(g => OneLine && !_folded.ContainsKey(g) && IsTall(g) || (OneLine && _folded.TryGetValue(g, out var button) && button.Classes.Contains("tall"))))
            {
                fold.Add(group);
                total += folded - WidthOf(group);
            }

            var tall = fold.ToHashSet();
            foreach (var group in shown.OfType<DockPanel>().Reverse().Where(g => WidthOf(g) > folded + 12))
            {
                if (total <= Bounds.Width + 0.5)
                {
                    break;
                }

                if (fold.Add(group))
                {
                    total += folded - WidthOf(group);
                }
            }

            foreach (var group in _folded.Keys.Where(g => !fold.Contains(g)).ToList())
            {
                Open(group);
            }

            foreach (var group in fold.Where(g => !_folded.ContainsKey(g)))
            {
                Fold(group, tall.Contains(group));
            }
        }
        finally
        {
            _fitting = false;
        }
    }

    private void Unfold()
    {
        foreach (var group in _folded.Keys.ToList())
        {
            Open(group);
        }
    }

    private void Fold(DockPanel group, bool tall)
    {
        var place = _groups.Children.IndexOf(group);
        var texts = group.GetLogicalDescendants().OfType<TextBlock>().ToList();
        var name = texts.FirstOrDefault(t => t.Classes.Contains("groupName"))?.Text;

        // El suyo, que va en su Tag, o el de su primer botón.
        var icon = group.Tag as string ?? texts.FirstOrDefault(t => t.Classes.Contains("bigIcon") || (t.Classes.Contains("icon") && t.FindLogicalAncestorOfType<Button>()?.Classes.Contains("launcher") != true))?.Text;
        _groups.Children.RemoveAt(place);
        group.Classes.Set("flat", false);
        var flyout = new SoftFlyout { Content = new Border { Height = 100, Child = group }, Placement = PlacementMode.Bottom };
        var button = new Button
        {
            Classes = { "ribbon", "large", "folded" },
            Tag = group,
            Flyout = flyout,
            Content = RibbonPieces.Face(icon, name ?? string.Empty, arrow: true),
        };
        button.Classes.Set("tall", tall);
        button.Classes.Set("flat", OneLine);
        ToolTip.SetTip(button, name);
        AutomationProperties.SetName(button, name);

        // El grupo puede ocultarse (el de diapositivas, en Word) mientras está recogido.
        button.IsVisible = group.IsVisible;
        _groups.Children.Insert(place, button);
        _folded[group] = button;
    }

    private void Open(DockPanel group)
    {
        var button = _folded[group];
        _folded.Remove(group);
        ((SoftFlyout)button.Flyout!).HideNow();
        ((Border)((Flyout)button.Flyout).Content!).Child = null;
        var place = _groups.Children.IndexOf(button);
        _groups.Children[place] = group;
        group.Classes.Set("flat", OneLine);
    }

    /// <summary>Pone los grupos de <paramref name="panel"/>, el de una pestaña, dentro de uno que se desplaza.</summary>
    public static void Wrap(Border panel)
    {
        if (panel.Child is StackPanel groups)
        {
            panel.Child = null;
            panel.Child = new RibbonGroups(groups);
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
