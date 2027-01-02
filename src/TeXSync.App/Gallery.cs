using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;

namespace TeXSync.App;

/// <summary>Algo que se elige en un menú de la cinta, con su miniatura.</summary>
/// <param name="Picture">Cómo queda; <c>null</c> si basta el nombre.</param>
internal sealed record Choice(string Name, Control? Picture, Action Choose)
{
    /// <summary>Para qué sirve o cuánto mide, debajo del nombre.</summary>
    public string? Detail { get; init; }

    /// <summary>Es lo que hay ahora.</summary>
    public bool Chosen { get; init; }

    public bool Enabled { get; init; } = true;

    public KeyGesture? Keys { get; init; }

    /// <summary>En vez de hacer algo, lleva a esta otra página del menú.</summary>
    public Action<Gallery>? Page { get; init; }
}

/// <summary>
/// Un menú de la cinta que enseña lo que hace: miniaturas en cuadrícula o en filas, por secciones, y órdenes sueltas al
/// final. Se llena cada vez que se abre, así que muestra lo que hay en ese momento.
/// </summary>
internal sealed class GalleryFlyout : SoftFlyout
{
    private readonly Action<Action> _run;
    private readonly Action<Action> _keep;
    private readonly Action<Gallery> _fill;

    /// <param name="run">Hace lo elegido y devuelve el foco a donde estaba.</param>
    /// <param name="keep">Hace lo elegido con el menú abierto, sin llevarse el foco.</param>
    public GalleryFlyout(Action<Action> run, Action<Gallery> fill, Action<Action>? keep = null)
    {
        (_run, _fill, _keep) = (run, fill, keep ?? (action => action()));
        Placement = PlacementMode.BottomEdgeAlignedLeft;
        FlyoutPresenterClasses.Add("gallery");
    }

    /// <summary>Lo que el menú no debe tapar, en coordenadas de donde se abre: se pone a su lado. <c>null</c>, donde siempre.</summary>
    public Func<Rect?>? Beside { get; init; }

    protected override bool ShowAtCore(Control placementTarget, bool showAtPointer = false)
    {
        var gallery = new Gallery(action =>
        {
            Hide();
            _run(action);
        }, _keep);
        gallery.Fill(_fill);
        Content = gallery.Content;
        var byMouse = showAtPointer;
        if (showAtPointer && Beside?.Invoke() is { } beside)
        {
            Placement = PlacementMode.Custom;
            CustomPopupPlacementCallback = place => PlaceBeside(place, beside);
            showAtPointer = false;
        }

        if (Popup.Child is { } before)
        {
            before.Focusable = false; // De la vez anterior: con el teclado, se entra directo en la primera orden.
        }

        var shown = base.ShowAtCore(placementTarget, showAtPointer);
        if (shown && byMouse && Popup.Child is { } card)
        {
            HoldKeyboard(card);
        }

        return shown;
    }

    /// <summary>
    /// Abierto con el ratón, el teclado lo tiene el menú y no su primera orden: con «Cortar» ya elegido, Espacio o Intro se
    /// llevaban la imagen. Las flechas y el tabulador entran en él.
    /// </summary>
    private static void HoldKeyboard(Control card)
    {
        card.KeyDown -= EnterMenu;
        card.KeyDown += EnterMenu;
        card.Focusable = true;
        card.Focus();
    }

    private static void EnterMenu(object? sender, KeyEventArgs e)
    {
        if (sender is not Control { IsFocused: true } card)
        {
            return;
        }

        // Lo que está detrás no recibe estas teclas: escribirían sobre lo seleccionado.
        e.Handled = e.Key is Key.Space or Key.Enter or Key.Down or Key.Up;
        if (e.Key is Key.Down or Key.Up)
        {
            var orders = card.GetLogicalDescendants().OfType<Button>().Where(b => b.IsEffectivelyEnabled);
            (e.Key == Key.Down ? orders.FirstOrDefault() : orders.LastOrDefault())?.Focus(NavigationMethod.Directional);
        }
    }

    /// <summary>A la derecha si cabe en la ventana; si no, a la izquierda, debajo, encima o, sin sitio, donde menos tape.</summary>
    private static void PlaceBeside(CustomPopupPlacement place, Rect beside)
    {
        const double gap = 12;
        if (TopLevel.GetTopLevel(place.Target) is not { } window || place.Target.TranslatePoint(default, window) is not { } origin)
        {
            return;
        }

        var (menu, room, near) = (place.PopupSize, window.ClientSize, beside.Translate(origin));
        double Within(double at, double length, double whole) => Math.Max(Math.Min(at, whole - length - gap), gap);
        var at = near.Right + gap + menu.Width <= room.Width ? new Point(near.Right + gap, Within(near.Top, menu.Height, room.Height))
            : near.Left - gap - menu.Width >= 0 ? new Point(near.Left - gap - menu.Width, Within(near.Top, menu.Height, room.Height))
            : near.Bottom + gap + menu.Height <= room.Height ? new Point(Within(near.Left, menu.Width, room.Width), near.Bottom + gap)
            : near.Top - gap - menu.Height >= 0 ? new Point(Within(near.Left, menu.Width, room.Width), near.Top - gap - menu.Height)
            : new Point(near.Left > room.Width - near.Right ? gap : Within(room.Width, menu.Width, room.Width), Within(near.Top, menu.Height, room.Height));
        place.AnchorRectangle = new Rect(at, new Size(1, 1));
        place.Anchor = PopupAnchor.TopLeft;
        place.Gravity = PopupGravity.BottomRight;
        place.ConstraintAdjustment = PopupPositionerConstraintAdjustment.SlideX | PopupPositionerConstraintAdjustment.SlideY;
    }
}

/// <summary>Lo que va dentro de un <see cref="GalleryFlyout"/>, de arriba abajo.</summary>
internal sealed class Gallery
{
    private readonly Action<Action> _run;
    private readonly Action<Action> _keep;

    /// <summary>La página que se ve y las que hay detrás de ella, para volver.</summary>
    private readonly Stack<(string Name, Action<Gallery> Fill)> _pages = [];
    private readonly StackPanel _panel = new() { Classes = { "gallery" } };

    public Gallery(Action<Action> run, Action<Action> keep)
    {
        (_run, _keep) = (run, keep);
        const double tallest = 620;
        Content = new ScrollViewer { MaxHeight = tallest, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _panel };

        // La barra de desplazamiento va encima: si hace falta, se le deja sitio.
        _panel.SizeChanged += (_, e) => _panel.Margin = new Thickness(8, 8, e.NewSize.Height + 16 > tallest ? 18 : 8, 8);
        XYFocus.SetNavigationModes(_panel, XYFocusNavigationModes.Enabled);
    }

    public Control Content { get; }

    /// <summary>
    /// Lo que se elige en esta página se aplica sin cerrar el menú, que se pone al día: para ir probando cómo queda. Las órdenes
    /// sueltas lo cierran siempre.
    /// </summary>
    public bool Stays { get; set; }

    /// <summary>Pone la primera página.</summary>
    public void Fill(Action<Gallery> fill)
    {
        _pages.Push((string.Empty, fill));
        Draw();
    }

    private void Draw()
    {
        var (name, fill) = _pages.Peek();
        Stays = false;
        _panel.Children.Clear();
        if (_pages.Count > 1)
        {
            var back = CommandButton(new Choice(name, null, () => { }), "\ue5c4", more: false);
            AutomationProperties.SetName(back, "Volver");
            back.FontWeight = FontWeight.SemiBold;
            back.Click += (_, _) =>
            {
                _pages.Pop();
                Draw();
                Focus(name);
            };
            _panel.Children.Add(back);
        }

        fill(this);
    }

    private const string ChosenMark = ", elegido";

    private void Focus(string name) => _panel.GetLogicalDescendants().OfType<Button>()
        .FirstOrDefault(b => AutomationProperties.GetName(b) is { } own && (own == name || own == name + ChosenMark))?.Focus();

    private void Choose(string name, Action action, bool stays)
    {
        if (!stays)
        {
            _run(action);
            return;
        }

        _keep(action);
        Draw();
        Focus(name);
    }

    /// <summary>Cierra el menú y hace algo.</summary>
    public void Run(Action action) => _run(action);

    public void Title(string text) => _panel.Children.Add(new TextBlock { Classes = { "galleryTitle" }, Text = text });

    public void Rule() => _panel.Children.Add(new Border { Classes = { "galleryRule" } });

    public void Add(Control control) => _panel.Children.Add(control);

    /// <summary>Miniaturas en cuadrícula, con su nombre debajo.</summary>
    /// <param name="named">Sin el nombre, solo se dice al pasar por encima: para las que se entienden solas.</param>
    public void Tiles(int columns, IEnumerable<Choice> choices, bool named = true)
    {
        var grid = new UniformGrid { Columns = columns, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var choice in choices)
        {
            var content = new StackPanel { Spacing = 5, Children = { choice.Picture! } };
            if (named)
            {
                content.Children.Add(new TextBlock { Classes = { "tileName" }, Text = choice.Name });
            }

            grid.Children.Add(Button(choice, "tile", content, named ? choice.Detail : choice.Name));
        }

        _panel.Children.Add(grid);
    }

    /// <summary>Una debajo de otra: la miniatura, el nombre y lo que hace falta explicar.</summary>
    public void Rows(IEnumerable<Choice> choices)
    {
        foreach (var choice in choices)
        {
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1, Children = { new TextBlock { Classes = { "rowName" }, Text = choice.Name } } };
            if (choice.Detail is { } detail)
            {
                text.Children.Add(new TextBlock { Classes = { "detail" }, Text = detail, FontSize = 12, MaxWidth = 260, HorizontalAlignment = HorizontalAlignment.Left });
            }

            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12 };
            if (choice.Picture is { } picture)
            {
                row.Children.Add(picture);
            }

            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            if (choice.Keys is { } keys)
            {
                var hint = new TextBlock { Classes = { "detail" }, FontSize = 12, Text = Keys(keys), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(hint, 2);
                row.Children.Add(hint);
            }

            _panel.Children.Add(Button(choice, "choice", row, null));
        }
    }

    /// <summary>Una fila de botones con solo su icono, que se nombran al pasar: lo que se usa a cada rato.</summary>
    /// <param name="choices"><c>null</c> separa dos grupos.</param>
    public void Bar(IEnumerable<Choice?> choices)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1 };
        foreach (var choice in choices)
        {
            row.Children.Add(choice is null ? new Border { Classes = { "quickRule" } } : Button(choice, "quick", choice.Picture!, choice.Name));
        }

        _panel.Children.Add(row);
    }

    /// <summary>Lo que casi seguro se busca, en negrita y sin icono: una sugerencia ortográfica, un arreglo.</summary>
    public void Word(string text, Action action) =>
        _panel.Children.Add(Button(new Choice(text, null, action), "command", new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeight.SemiBold, Margin = new Thickness(2, 0), MaxWidth = 320, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Left }, null));

    /// <summary>Lleva a otra página del mismo menú, con más opciones; arriba lleva cómo volver.</summary>
    public void More(string icon, string name, Action<Gallery> fill, bool enabled = true)
    {
        var button = CommandButton(new Choice(name, null, () => { }) { Enabled = enabled }, icon, more: true);
        Lead(button, name, fill);
        _panel.Children.Add(button);
    }

    private void Lead(Button button, string name, Action<Gallery> fill) =>
        button.Click += (_, _) =>
        {
            _pages.Push((name, fill));
            Draw();
            Focus("Volver");
            _ = Motion.EnterAsync(_panel, Motion.Near, 0, Motion.Menu);
        };

    /// <summary>Una orden sin miniatura, con su icono: abrir un cuadro con más opciones, quitar algo...</summary>
    public void Command(string icon, string name, Action action, bool enabled = true, bool chosen = false)
    {
        var button = CommandButton(new Choice(name, null, action) { Enabled = enabled, Chosen = chosen }, icon, more: false);
        button.Click += (_, _) => _run(action);
        _panel.Children.Add(button);
    }

    private static Button CommandButton(Choice choice, string icon, bool more)
    {
        var content = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 10,
            Children = { new TextBlock { Classes = { "icon" }, Text = icon, FontSize = 18, Width = 20 }, new TextBlock { Text = choice.Name, VerticalAlignment = VerticalAlignment.Center } },
        };
        Grid.SetColumn(content.Children[1], 1);
        if (more)
        {
            var arrow = new TextBlock { Classes = { "icon" }, Text = "\ue5cc", FontSize = 18, Opacity = 0.7 };
            Grid.SetColumn(arrow, 2);
            content.Children.Add(arrow);
        }

        return Plain(choice, "command", content, null);
    }

    private Button Button(Choice choice, string kind, Control content, string? tip)
    {
        var button = Plain(choice, kind, content, tip);
        if (choice.Page is { } page)
        {
            Lead(button, choice.Name, page);
        }
        else
        {
            var stays = Stays;
            button.Click += (_, _) => Choose(choice.Name, choice.Choose, stays);
        }

        return button;
    }

    private static Button Plain(Choice choice, string kind, Control content, string? tip)
    {
        var button = new Button { Classes = { "pick", kind }, Content = content, IsEnabled = choice.Enabled };
        button.Classes.Set("chosen", choice.Chosen);
        AutomationProperties.SetName(button, choice.Chosen ? choice.Name + ChosenMark : choice.Name);
        ToolTip.SetTip(button, tip);
        return button;
    }

    private static string Keys(KeyGesture keys) =>
        (keys.KeyModifiers.HasFlag(KeyModifiers.Control) ? "Ctrl+" : string.Empty) + (keys.KeyModifiers.HasFlag(KeyModifiers.Shift) ? "Mayús+" : string.Empty) + (keys.Key == Key.Space ? "Espacio" : keys.Key.ToString());

    /// <summary>Una rejilla de colores con su nombre arriba: al pasar por uno, un texto de muestra se pinta con él.</summary>
    /// <param name="sample">Pinta la muestra con el color; <c>null</c> es sin él.</param>
    /// <param name="none">Cómo se llama no tener color.</param>
    public void Colors(int columns, IEnumerable<(string Name, string Rgb)> colors, string none, string? current, Action<string?> choose, Func<string?, Control> sample)
    {
        var shown = new ContentControl { Content = sample(current) };
        var name = new TextBlock { Classes = { "rowName" }, VerticalAlignment = VerticalAlignment.Center };
        var list = colors.ToList();
        var chosen = list.Find(c => c.Rgb == current).Name ?? (current is null ? none : "#" + current);
        name.Text = chosen;
        _panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(4, 2, 4, 8), Children = { shown, name } });

        void Over(Control control, string title, string? rgb)
        {
            control.PointerEntered += (_, _) => (name.Text, shown.Content) = (title, sample(rgb));
            control.GotFocus += (_, _) => (name.Text, shown.Content) = (title, sample(rgb));
            control.PointerExited += (_, _) => (name.Text, shown.Content) = (chosen, sample(current));
        }

        var clear = Button(new Choice(none, null, () => choose(null)) { Chosen = current is null }, "command", new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children = { Sketches.NoColor(), new TextBlock { Text = none, VerticalAlignment = VerticalAlignment.Center } },
        }, null);
        Over(clear, none, null);
        _panel.Children.Add(clear);
        for (var from = 0; from < list.Count; from += columns)
        {
            // Los tonos de un mismo color van pegados, en columna; el tono base y los estándar, separados.
            var row = new UniformGrid { Columns = columns, Margin = new Thickness(0, from == columns || from == list.Count - columns ? 5 : 0, 0, 0) };
            foreach (var (title, rgb) in list.Skip(from).Take(columns))
            {
                var swatch = Button(new Choice(title, null, () => choose(rgb)) { Chosen = rgb == current }, "swatch", new Border { Classes = { "swatch" }, Background = new SolidColorBrush(Color.Parse("#" + rgb)) }, title);
                Over(swatch, title, rgb);
                row.Children.Add(swatch);
            }

            _panel.Children.Add(row);
        }
    }
}
