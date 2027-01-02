using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;

namespace TeXSync.App;

/// <summary>Qué se ve del documento: solo donde se escribe, también lo del otro lado, o solo el resultado.</summary>
internal enum ViewMode
{
    Edit,
    Split,
    Preview,
}

/// <summary>El selector de tres posiciones del centro de la barra: se toca, se arrastra o se mueve con las flechas.</summary>
internal sealed class ViewSwitch : Panel
{
    private static readonly (string Icon, string Name)[] Choices = [("\ue745", "Editar"), ("\uf675", "Dividida"), ("\ue8f4", "Vista previa")];

    private readonly Border _thumb = new() { Background = Brushes.White, CornerRadius = new CornerRadius(7), HorizontalAlignment = HorizontalAlignment.Left, BoxShadow = BoxShadows.Parse("0 1 4 0 #40000000") };
    private readonly Border _ground = new() { Background = new SolidColorBrush(Color.FromArgb(0x24, 255, 255, 255)), CornerRadius = new CornerRadius(9) };
    private readonly List<RadioButton> _buttons = [];
    private readonly Grid _row = new() { ColumnDefinitions = new ColumnDefinitions("*,*,*") };
    private double? _pressedAt;
    private bool _dragging;
    private double _last;

    public ViewSwitch()
    {
        Glide(true);
        for (var i = 0; i < Choices.Length; i++)
        {
            var (mode, (icon, name)) = ((ViewMode)i, Choices[i]);
            var button = new RadioButton
            {
                Classes = { "view" },
                GroupName = "vista",
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children = { new TextBlock { Classes = { "icon" }, FontSize = 18, Text = icon }, new TextBlock { Classes = { "wide" }, FontSize = 13, Text = name, VerticalAlignment = VerticalAlignment.Center } },
                },
            };
            AutomationProperties.SetName(button, name);
            ToolTip.SetTip(button, $"{name} (Ctrl+{i + 1})");
            button.IsCheckedChanged += (_, _) =>
            {
                if (button.IsChecked == true)
                {
                    Mode = mode;
                }
            };
            Grid.SetColumn(button, i);
            _row.Children.Add(button);
            _buttons.Add(button);
        }

        Children.AddRange([_ground, _thumb, _row]);
        AutomationProperties.SetName(this, "Qué se ve en la pantalla");
        AddHandler(PointerPressedEvent, (_, e) => _pressedAt = e.GetPosition(this).X, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnDrag, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, (_, _) => EndDrag(), RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        PointerCaptureLost += (_, _) => EndDrag();
        _buttons[0].IsChecked = true;
    }

    public event EventHandler? ModeChanged;

    /// <summary>Se arrastra por el medio: la parte de la pantalla, de 0 a 1, que le toca a donde se escribe; al soltarlo, <c>null</c>.</summary>
    public event Action<double?>? Sliding;

    public bool IsDragging => _dragging;

    public ViewMode Mode
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            _buttons[(int)value].IsChecked = true;
            if (!_dragging)
            {
                PlaceThumb((int)value);
            }

            ModeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var third = (finalSize.Width - 4) / 3;
        _ground.Arrange(new Rect(finalSize));
        _row.Arrange(new Rect(finalSize));
        _thumb.Width = third;
        _thumb.Height = finalSize.Height - 4;
        _thumb.Arrange(new Rect(2, 2, third, finalSize.Height - 4));
        if (!_dragging)
        {
            PlaceThumb((int)Mode);
        }

        return finalSize;
    }

    /// <summary>La pastilla llega a su sitio poco a poco, salvo mientras la lleva el puntero.</summary>
    private void Glide(bool on) =>
        _thumb.Transitions = on && Motion.Enabled ? [new TransformOperationsTransition { Property = RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(Motion.Panel), Easing = new CubicEaseOut() }] : null;

    /// <param name="at">De 0 a 2; entre medias, mientras se arrastra.</param>
    private void PlaceThumb(double at)
    {
        // Aún sin colocar, como al abrir un documento desde el inicio, no hay ancho: se pone al colocarse.
        if (double.IsFinite(_thumb.Width))
        {
            _thumb.RenderTransform = TransformOperations.Parse(FormattableString.Invariant($"translateX({_thumb.Width * at:0.##}px)"));
        }
    }

    /// <summary>Al arrastrar, la pantalla se va dividiendo a la vez que se mueve.</summary>
    private void OnDrag(object? sender, PointerEventArgs e)
    {
        var x = e.GetPosition(this).X;
        if (_pressedAt is not { } start || (!_dragging && Math.Abs(x - start) <= 4))
        {
            return;
        }

        if (!_dragging)
        {
            _dragging = true;
            Glide(false);
            e.Pointer.Capture(this); // El botón de debajo ya no cuenta esto como un clic.
        }

        var at = Math.Clamp((x / Bounds.Width * 3) - 0.5, 0, 2);
        PlaceThumb(at);
        Mode = at <= 0.12 ? ViewMode.Edit : at >= 1.88 ? ViewMode.Preview : ViewMode.Split;
        if (Mode == ViewMode.Split)
        {
            Sliding?.Invoke(1 - (at / 2));
        }

        _last = at;
    }

    /// <summary>Al soltarlo queda en la posición más cercana.</summary>
    private void EndDrag()
    {
        _pressedAt = null;
        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        Glide(true);
        Mode = (ViewMode)Math.Round(_last);
        PlaceThumb((int)Mode);
        Sliding?.Invoke(null);
    }
}
