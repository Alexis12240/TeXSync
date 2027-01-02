using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>Las piezas de la configuración, iguales en el menú rápido y en la ventana completa. Cada una cambia su ajuste al tocarla.</summary>
internal static class SettingsControls
{
    /// <summary>Las formas de la cinta, con el nombre corto del selector.</summary>
    private static readonly (string Name, RibbonMode Mode)[] Ribbons = [("Completa", RibbonMode.Full), ("Una línea", RibbonMode.Line), ("Pestañas", RibbonMode.Tabs), ("Oculta", RibbonMode.Hidden)];

    /// <summary>Los temas, con una ventana en pequeño de cada uno.</summary>
    public static Control Themes(bool large)
    {
        var grid = new UniformGrid { Columns = 4, ColumnSpacing = large ? 20 : 9, RowSpacing = large ? 18 : 10 };
        var group = Guid.NewGuid().ToString();
        foreach (var name in new[] { AppTheme.System }.Concat(AppTheme.All.Select(t => t.Name)))
        {
            var window = new Border { Classes = { "themeTile" }, Child = Thumbnail(name, large ? 96 : 42) };
            var label = new TextBlock { Text = name, FontSize = large ? 13 : 12, HorizontalAlignment = HorizontalAlignment.Center };
            grid.Children.Add(Option(new StackPanel { Spacing = 5, Children = { window, label } }, "tile", group, name, Settings.Theme == name, () => Settings.Theme = name));
        }

        return grid;
    }

    private static Panel Thumbnail(string name, double height)
    {
        var light = AppTheme.Named(name, systemIsDark: false);
        var dark = AppTheme.Named(name, systemIsDark: true);
        var panel = new Panel { Height = height };
        panel.Children.Add(Window(light));
        if (light != dark)
        {
            // El del sistema enseña los dos, uno a cada lado.
            var other = Window(dark);
            other.Clip = null;
            other.OpacityMask = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0.2, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0.8, RelativeUnit.Relative),
                GradientStops = [new(Colors.Transparent, 0.499), new(Colors.Black, 0.501)],
            };
            panel.Children.Add(other);
        }

        return panel;

        static DockPanel Window(AppTheme theme)
        {
            var title = new Border { Height = 7, [!Border.BackgroundProperty] = new DynamicResourceExtension("TitleBarBrush") };
            var ribbon = new Border { Height = 8, Background = new SolidColorBrush(theme.Card), Child = new Border { Width = 14, Height = 2, Margin = new Thickness(5, 0), Background = new SolidColorBrush(theme.Sub), HorizontalAlignment = HorizontalAlignment.Left } };
            var lines = new StackPanel { Margin = new Thickness(6, 6), Spacing = 3 };
            for (var i = 0; i < 9; i++)
            {
                var line = new Border { Height = i == 0 ? 2 : 1, Background = new SolidColorBrush(Color.Parse("#B9BFCE")), Margin = new Thickness(0, 0, i is 0 or 8 ? 14 : 0, 0) };
                if (i == 0)
                {
                    line[!Border.BackgroundProperty] = new DynamicResourceExtension("BrandBrush");
                }

                lines.Children.Add(line);
            }

            var sheet = new Border { Background = Brushes.White, Width = 44, Margin = new Thickness(0, 5, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, ClipToBounds = true, Child = lines };
            DockPanel.SetDock(title, Dock.Top);
            DockPanel.SetDock(ribbon, Dock.Top);
            return new DockPanel { Background = new SolidColorBrush(theme.Canvas), ClipToBounds = true, Children = { title, ribbon, sheet } };
        }
    }

    /// <summary>Los colores de la app, y el nombre del elegido.</summary>
    public static Control Accents()
    {
        var name = new TextBlock { Classes = { "detail" }, Text = Settings.Accent, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        var group = Guid.NewGuid().ToString();
        foreach (var accent in AppAccent.All)
        {
            var dot = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(14),
                Background = new LinearGradientBrush { StartPoint = RelativePoint.TopLeft, EndPoint = RelativePoint.BottomRight, GradientStops = [new(accent.Stops[1], 0), new(accent.Stops[2], 1)] },
            };
            var option = Option(dot, "dot", group, accent.Name, Settings.Accent == accent.Name, () =>
            {
                Settings.Accent = accent.Name;
                name.Text = accent.Name;
            });
            ToolTip.SetTip(option, accent.Name);
            row.Children.Add(option);
        }

        return new Grid { Children = { row, name } };
    }

    /// <summary>Unas pocas opciones en fila, con la elegida resaltada.</summary>
    public static Control Segments<T>(IReadOnlyList<(string Name, T Value)> options, T current, Action<T> choose, string title)
    {
        var row = new UniformGrid { Rows = 1 };
        var group = Guid.NewGuid().ToString();
        foreach (var (name, value) in options)
        {
            row.Children.Add(Option(new TextBlock { Text = name, FontSize = 13 }, "segment", group, $"{title}: {name}", EqualityComparer<T>.Default.Equals(value, current), () => choose(value)));
        }

        return new Border { Classes = { "segments" }, Child = row };
    }

    public static Control RibbonShape() => Segments([.. Ribbons], Settings.Ribbon, v => Settings.Ribbon = v, "Cinta");

    public static Control Density() => Segments([("Cómodo", false), ("Compacto", true)], Settings.Compact, v => Settings.Compact = v, "Tamaño de los botones");

    /// <summary>Un interruptor de sí o no.</summary>
    public static ToggleSwitch Switch(bool on, Action<bool> change, string title)
    {
        var button = new ToggleSwitch { IsChecked = on, OnContent = null, OffContent = null, MinWidth = 0, MinHeight = 0, Padding = default };
        AutomationProperties.SetName(button, title);
        button.IsCheckedChanged += (_, _) => change(button.IsChecked == true);
        return button;
    }

    /// <summary>Una fila: qué es, para qué sirve y su control a la derecha.</summary>
    public static Grid Row(string title, string? detail, Control control)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2, Margin = new Thickness(0, 0, 24, 0), Children = { new TextBlock { Text = title, FontSize = 14.5, TextWrapping = TextWrapping.Wrap } } };
        if (detail is not null)
        {
            text.Children.Add(new TextBlock { Classes = { "detail" }, Text = detail, TextWrapping = TextWrapping.Wrap });
        }

        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { text, control } };
        if (control is ComboBox)
        {
            // Una opción de nombre largo no deja sin sitio a lo que se elige.
            row.SizeChanged += (_, e) => control.MaxWidth = Math.Max(control.MinWidth, e.NewSize.Width * 0.55);
        }

        return row;
    }

    /// <summary>Un botón de ancho completo, con su icono y su atajo.</summary>
    public static Button Command(string icon, string text, string? keys, Action action)
    {
        var content = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            Children = { new TextBlock { Classes = { "icon" }, Text = icon, Margin = new Thickness(0, 0, 10, 0) }, At(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center }, 1), At(new TextBlock { Classes = { "detail" }, Text = keys, VerticalAlignment = VerticalAlignment.Center }, 2) },
        };
        var button = new Button { Classes = { "line" }, Content = content };
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => action();
        return button;

        static Control At(Control control, int column)
        {
            Grid.SetColumn(control, column);
            return control;
        }
    }

    private static RadioButton Option(Control content, string kind, string group, string name, bool on, Action choose)
    {
        var button = new RadioButton { Classes = { "option", kind }, GroupName = group, Content = content, IsChecked = on };
        AutomationProperties.SetName(button, name);
        button.IsCheckedChanged += (_, _) =>
        {
            if (button.IsChecked == true)
            {
                choose();
            }
        };
        return button;
    }

    private static readonly string[] Swatches =
    [
        "#C42B2B", "#D9480F", "#B45309", "#7A6A00", "#4D7C0F", "#15803D", "#0F766E", "#0E7490", "#1D5FD1", "#1E40AF", "#4527A0", "#7E22CE",
        "#A21CAF", "#A3265B", "#86204C", "#7C4A2D", "#475569", "#1F2937", "#FF8F8F", "#FFB45C", "#F2DB5E", "#7FE09A", "#86B6FF", "#D3A1FF",
    ];

    /// <summary>Uno de los colores del código: al tocarlo se elige otro de la muestra o se escribe el suyo.</summary>
    public static Button CodeColor(int index, Action changed)
    {
        var part = index - CodeColors.Levels;
        var name = part < 0 ? $"Nivel {index + 1}" : CodeColors.Parts[part];
        var color = part < 0 ? CodeColors.Level(index) : CodeColors.Part(part);
        var dot = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10) };
        dot.Background = new SolidColorBrush(color);

        var button = new Button { Classes = { "line" }, Padding = new Thickness(5), Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { dot, new TextBlock { Text = name, FontSize = 13, VerticalAlignment = VerticalAlignment.Center } } } };
        AutomationProperties.SetName(button, $"Color de {name}");
        button.Flyout = new LiveFlyout { Fill = Picker, Placement = PlacementMode.Bottom };
        return button;

        StackPanel Picker()
        {
            var grid = new UniformGrid { Columns = 6, ColumnSpacing = 6, RowSpacing = 6 };
            foreach (var swatch in Swatches)
            {
                var option = new Button { Width = 30, Height = 30, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.Parse(swatch)), Classes = { "swatch" } };
                AutomationProperties.SetName(option, swatch);
                option.Click += (_, _) => Choose(Color.Parse(swatch));
                grid.Children.Add(option);
            }

            var box = new TextBox { PlaceholderText = "#1E40AF", MaxLength = 7, CornerRadius = new CornerRadius(8) };
            AutomationProperties.SetName(box, "Otro color, en hexadecimal");
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Avalonia.Input.Key.Enter && box.Text is { } text && Color.TryParse(text.StartsWith('#') ? text : "#" + text, out var written))
                {
                    Choose(written);
                    e.Handled = true;
                }
            };
            return new StackPanel { Spacing = 10, Children = { grid, new TextBlock { Classes = { "detail" }, Text = "Otro color (Entrar para usarlo)" }, box } };
        }

        void Choose(Color color)
        {
            button.Flyout!.Hide();
            CodeColors.Set(index, color);
            changed();
        }
    }

    /// <summary>Los juegos de colores del código, cada uno con un trozo de código y un cambio pintados con él.</summary>
    public static Control CodeThemes(Action changed)
    {
        var grid = new UniformGrid { Columns = 4, ColumnSpacing = 16, RowSpacing = 16 };
        var group = Guid.NewGuid().ToString();
        foreach (var name in new[] { CodeColors.Automatic }.Concat(CodeColors.All.Select(t => t.Name)))
        {
            var label = new TextBlock { Text = name, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            grid.Children.Add(Option(new StackPanel { Spacing = 5, Children = { new Border { Classes = { "themeTile" }, Child = Sample(CodeColors.Named(name)) }, label } }, "tile", group, name, Settings.CodePalette == name, () =>
            {
                Settings.CodePalette = name;
                Settings.CodeOwnColors = string.Empty;
                changed();
            }));
        }

        grid.SizeChanged += (_, e) => grid.Columns = e.NewSize.Width >= 540 ? 4 : 2;
        return grid;

        static Border Sample(CodeTheme theme)
        {
            (string Text, Color Color)[][] lines =
            [
                [("\\section", CodeColors.Level(0, theme)), ("{Nivel}", CodeColors.Level(0, theme))],
                [("\\textbf", CodeColors.Part(0, theme)), ("{42 s}", theme.Ink), (" $h_0$", CodeColors.Part(1, theme))],
                [("- PI ", theme.Ink), ("% antes", CodeColors.Part(2, theme))],
                [("+ PID ", theme.Ink), ("% ahora", CodeColors.Part(2, theme))],
            ];
            var stack = new StackPanel { Margin = new Thickness(0, 6) };
            for (var i = 0; i < lines.Length; i++)
            {
                var text = new TextBlock { FontSize = 10.5, Padding = new Thickness(8, 1), Background = i switch { 2 => new SolidColorBrush(theme.Removed), 3 => new SolidColorBrush(theme.Added), _ => null } };
                text[!TextBlock.FontFamilyProperty] = new DynamicResourceExtension("Code");
                text.Inlines!.AddRange(lines[i].Select(p => new Avalonia.Controls.Documents.Run(p.Text) { Foreground = new SolidColorBrush(p.Color) }));
                stack.Children.Add(text);
            }

            return new Border { Background = new SolidColorBrush(theme.Ground), Child = stack };
        }
    }

    private static readonly string[] MonoFonts = ["Consolas", "Cascadia Code", "Cascadia Mono", "JetBrains Mono", "Courier New"];

    /// <summary>Letras de ancho fijo que hay en este equipo, con la de TeXSync la primera.</summary>
    public static IReadOnlyList<string> CodeFonts() =>
        ["OpenMono", .. MonoFonts.Where(OfficeFonts.IsInstalled)];
}

/// <summary>Un cuadro flotante que se prepara cada vez que se abre, con los ajustes de ese momento.</summary>
internal sealed class LiveFlyout : SoftFlyout
{
    public required Func<Control> Fill { get; init; }

    protected override bool ShowAtCore(Control placementTarget, bool showAtPointer = false)
    {
        var content = Fill();

        // Lo que flota no cuelga de la ventana y no se entera de que cambiaron los colores del tema: hay que decírselo.
        // Cada aviso lleva su número: con el mismo dos veces, el segundo no se atiende.
        AppTheme.Follow(content, () => ((ILogical)Popup).NotifyResourcesChanged(ResourcesChangedEventArgs.Create()));
        Content = content;
        return base.ShowAtCore(placementTarget, showAtPointer);
    }
}
