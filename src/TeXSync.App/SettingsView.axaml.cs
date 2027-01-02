using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using TeXSync.Tex;

namespace TeXSync.App;

/// <summary>Toda la configuración, por secciones. Cada cambio se aplica y se guarda al momento: no hay botón de aceptar.</summary>
internal sealed partial class SettingsView : UserControl
{
    private static readonly (string Title, (string Name, string Keys)[] Keys)[] Shortcuts =
    [
        ("Documento", [("Buscar una orden", "Ctrl+Mayús+P"), ("Guardar", "Ctrl+S"), ("Cambiar el nombre", "F2"), ("Presentar", "F5"), ("Configuración", "Ctrl+,")]),
        ("Escribir", [("Deshacer", "Ctrl+Z"), ("Negrita", "Ctrl+B"), ("Cursiva", "Ctrl+I"), ("Buscar", "Ctrl+F"), ("Reemplazar", "Ctrl+H"), ("Completar en el código", "Ctrl+Espacio"), ("Nuevo comentario", "Ctrl+Alt+M")]),
        ("Vistas", [("Editar, dividida o vista previa", "Ctrl+1, 2, 3"), ("Acercar o alejar", "Ctrl+rueda"), ("Zoom al 100 %", "Ctrl+0"), ("Recoger o mostrar la cinta", "Ctrl+F1")]),
    ];

    public const string UpdatesName = "Actualizaciones";

    private readonly (string Icon, string Name, Action<StackPanel> Fill)[] _sections;

    public IEnumerable<string> SectionNames => _sections.Select(s => s.Name);

    public SettingsView()
    {
        InitializeComponent();
        _sections =
        [
            ("\ue40a", "Apariencia", Appearance), ("\ue262", "Escritura", Writing), ("\uf675", "Editor y vistas", Views),
            ("\ue86f", "LaTeX", Latex), ("\ue243", "Código", Code), ("\ueaf3", "Exportar", Exporting), ("\uea21", "Colaboración", People), ("\ue923", UpdatesName, Releases), ("\ue312", "Atajos", Keyboard),
            .. FaultReports.AreSetUp ? [("\ue868", "Reportes", Reports)] : Array.Empty<(string, string, Action<StackPanel>)>(),
        ];
        foreach (var (section, i) in _sections.Select((s, i) => (s, i)))
        {
            var button = new RadioButton
            {
                Classes = { "option", "section" },
                GroupName = "secciones",
                Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { new TextBlock { Classes = { "icon" }, Text = section.Icon }, new TextBlock { Text = section.Name, FontSize = 14, VerticalAlignment = VerticalAlignment.Center } } },
            };
            AutomationProperties.SetName(button, section.Name);
            button.IsCheckedChanged += (_, _) =>
            {
                if (button.IsChecked == true)
                {
                    ShowSection(i);
                    _ = Motion.EnterAsync(Rows, 0, Motion.Near, Motion.Menu);
                }
            };
            Sections.Children.Add(button);
        }

        CloseButton.Click += (_, _) => Close();
        Veil.PointerPressed += (_, e) =>
        {
            if (ReferenceEquals(e.Source, Veil))
            {
                Close();
            }
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        }, RoutingStrategies.Bubble);
        SizeChanged += (_, e) =>
        {
            // En una ventana pequeña, el aire se quita de los bordes y no de los ajustes.
            var tight = e.NewSize.Width < 900;
            Side.Width = tight ? 196 : 250;
            Side.Padding = tight ? new Thickness(8, 18, 4, 12) : new Thickness(14, 22);
            Page.Margin = tight ? new Thickness(20, 16, 6, 0) : new Thickness(36, 22, 16, 0);
        };
    }

    /// <summary>Se cerró: el teclado vuelve a donde estaba.</summary>
    internal Action? Closed { get; set; }

    /// <summary>Se abre por una sección, por su nombre.</summary>
    public void Open(string section = "Apariencia")
    {
        IsVisible = true;
        _ = Motion.EnterAsync(this, 0, 0, Motion.Menu);
        _ = Motion.CarryAsync(Dialog, new Vector(0, Motion.Far), 1, Motion.Screen);
        var index = Math.Max(0, Array.FindIndex(_sections, s => s.Name == section));
        var button = (RadioButton)Sections.Children[index];
        button.IsChecked = true;
        ShowSection(index);
        button.Focus();
    }

    public void Close()
    {
        Motion.Vanish(this);
        Closed?.Invoke();
    }

    private void ShowSection(int index)
    {
        Title.Text = _sections[index].Name;
        Rows.Children.Clear();
        _sections[index].Fill(Rows);
        Scroll.Offset = default;
    }

    /// <summary>Los paquetes de un LaTeX, en el lugar de los ajustes.</summary>
    internal void ShowPackages(TexDistribution tex)
    {
        Title.Text = "Paquetes de LaTeX";
        Rows.Children.Clear();
        FillPackages(Rows, tex, () => Open("LaTeX"));
        Scroll.Offset = default;
    }

    /// <summary>Los ajustes que van juntos, en su recuadro y con su título.</summary>
    /// <returns>Donde se añaden con <see cref="Add"/>.</returns>
    private static StackPanel Group(StackPanel rows, string? title)
    {
        var group = new StackPanel();
        var whole = new StackPanel { Spacing = 10, Margin = new Thickness(0, rows.Children.Count == 0 ? 0 : 26, 0, 0) };
        if (title is not null)
        {
            var heading = new TextBlock { Text = title, FontSize = 15.5, FontWeight = FontWeight.SemiBold };
            AutomationProperties.SetHeadingLevel(heading, 2);
            whole.Children.Add(heading);
        }

        whole.Children.Add(new Border { Classes = { "group" }, Child = group });
        rows.Children.Add(whole);
        return group;
    }

    /// <summary>Cada ajuste, separado del anterior por una raya.</summary>
    private static void Add(StackPanel group, Control control) =>
        group.Children.Add(new Border { Classes = { group.Children.Count == 0 ? "first" : "setting" }, Padding = new Thickness(20, 16), Child = control });

    private static StackPanel Block(string title, Control control) => new() { Spacing = 14, Children = { new TextBlock { Text = title, FontSize = 14.5 }, control } };

    private static void Toggle(StackPanel rows, string title, string? detail, bool on, Action<bool> change) =>
        Add(rows, SettingsControls.Row(title, detail, SettingsControls.Switch(on, change, title)));

    internal static ComboBox Choice(string title, IReadOnlyList<(string Name, string Value)> options, string current, Action<string> choose)
    {
        var box = new ComboBox { MinWidth = 180, CornerRadius = new CornerRadius(8), ItemsSource = options.Select(o => o.Name).ToList(), ItemTemplate = new FuncDataTemplate<string>((name, _) => new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis }), SelectedIndex = Math.Max(0, options.ToList().FindIndex(o => o.Value == current)) };
        AutomationProperties.SetName(box, title);
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex >= 0)
            {
                choose(options[box.SelectedIndex].Value);
            }
        };
        return box;
    }

    private static void Appearance(StackPanel rows)
    {
        var colors = Group(rows, "Tema y color");
        Add(colors, SettingsControls.Themes(large: true));
        Add(colors, Block("Color de la app", SettingsControls.Accents()));
        Add(colors, SettingsControls.Row("Hoja en los temas oscuros", "El archivo se imprime y se exporta igual", SettingsControls.Segments([("Blanca", false), ("Oscura", true)], Settings.DarkPage, v => Settings.DarkPage = v, "Hoja en los temas oscuros")));

        var window = Group(rows, "Ventana y movimiento");
        Add(window, SettingsControls.Row("Tamaño de los botones", null, SettingsControls.Density()));
        Add(window, SettingsControls.Row("Animación al abrir", "Un clic la salta", SettingsControls.Segments([("Completa", IntroLength.Full), ("Breve", IntroLength.Short), ("Ninguna", IntroLength.None)], Settings.Intro, v => Settings.Intro = v, "Animación al abrir")));
        Add(window, SettingsControls.Row("Movimiento del fondo", "La curva del inicio y la barra de arriba. Quieto gasta menos batería", SettingsControls.Segments([("En movimiento", true), ("Quieto", false)], Settings.MovingCurve, v => Settings.MovingCurve = v, "Movimiento del fondo")));
    }

    private static void Writing(StackPanel rows)
    {
        var language = Group(rows, "Idioma y ortografía");
        Add(language, SettingsControls.Row("Idioma", "Para los documentos nuevos", Choice("Idioma de los documentos nuevos", [("El de este equipo", string.Empty), ("Español (México)", "es-MX"), ("Español (España)", "es-ES"), ("English (US)", "en-US")], Settings.Language, v => Settings.Language = v)));
        Toggle(language, "Marcar faltas de ortografía", "Subraya mientras escribes, sin internet", Settings.Spelling, v => Settings.Spelling = v);
        Toggle(Group(rows, "Al seleccionar"), "Barra al seleccionar texto", "Negrita, resaltar y comentar junto a la selección", Settings.SelectionBar, v => Settings.SelectionBar = v);
    }

    private static readonly int[] CodeSizes = [13, 14, 16, 18];

    private static void Views(StackPanel rows)
    {
        (string, bool)[] ways = [("Editor", false), ("Dividida", true)];
        var opening = Group(rows, "Al abrir un documento");
        Add(opening, SettingsControls.Row("Word o PowerPoint", null, SettingsControls.Segments(ways, Settings.SplitPages, v => Settings.SplitPages = v, "Al abrir Word o PowerPoint")));
        Add(opening, SettingsControls.Row("LaTeX", null, SettingsControls.Segments(ways, Settings.SplitCode, v => Settings.SplitCode = v, "Al abrir LaTeX")));

        var working = Group(rows, "Mientras trabajas");
        Toggle(working, "Guardar solo", "Guarda cada cambio en este equipo", Settings.AutoSave, v => Settings.AutoSave = v);
        Toggle(working, "Mover los dos lados juntos", "La vista previa sigue lo que lees", Settings.LinkSides, v => Settings.LinkSides = v);
        Add(working, SettingsControls.Row("Cinta", null, SettingsControls.RibbonShape()));
    }

    private void Latex(StackPanel rows)
    {
        Add(Group(rows, "Con qué se hace"), LatexEngine());

        var writing = Group(rows, "Mientras escribes");
        Toggle(writing, "Compilar mientras escribes", "La página se actualiza sola", Settings.Compile, v => Settings.Compile = v);
        Toggle(writing, "Completar lo que escribes", "Ofrece órdenes, etiquetas, fuentes y archivos. Ctrl+Espacio las pide", Settings.Complete, v => Settings.Complete = v);
        Toggle(writing, "Revisar el código", "Señala llaves, entornos, referencias y paquetes que faltan", Settings.Check, v => Settings.Check = v);
        Toggle(writing, "Comprobar también con LaTeX", "Al dejar de escribir compila el documento y señala lo que falle. No ejecuta otros programas", Settings.CheckWithTex, v => Settings.CheckWithTex = v);
        Toggle(writing, "Mostrar también sugerencias", "Comillas, puntos suspensivos y detalles que no detienen la compilación", Settings.CheckSuggestions, v => Settings.CheckSuggestions = v);
    }

    /// <summary>Cómo se ve el código: su letra, sus ayudas y sus colores.</summary>
    private static void Code(StackPanel rows)
    {
        var letters = Group(rows, "Letra y ayudas");
        Add(letters, SettingsControls.Row("Letra del código", null, Choice("Letra del código", [.. SettingsControls.CodeFonts().Select(f => (f, f))], Settings.CodeFont, v => Settings.CodeFont = v)));
        Add(letters, SettingsControls.Row("Tamaño del código", null, SettingsControls.Segments([.. CodeSizes.Select(s => (s.ToString(CultureInfo.CurrentCulture), s))], Settings.CodeSize, v => Settings.CodeSize = v, "Tamaño del código")));
        Toggle(letters, "Colores por nivel", "Cada sección y cada entorno, del color de su nivel", Settings.CodeLevels, v => Settings.CodeLevels = v);
        Toggle(letters, "Guías de sangría", "Una raya fina por cada entorno, y la del cursor más visible", Settings.CodeGuides, v => Settings.CodeGuides = v);

        var sample = new CodeEditor { ReadOnly = true, Height = 252, IsHitTestVisible = false, Focusable = false };
        sample.Show("\\section{Resultados}\nEl nivel llega a $h_0$. % medido dos veces\n\\subsection{Prueba}\n\\begin{itemize}\n  \\item Subida: 42 s\n  \\begin{equation}\n    u = K_p e\n  \\end{equation}\n\\end{itemize}\n\\subsection{Error}\nDe 0.3 cm.", fresh: true);
        var changes = new CodeEditor { ReadOnly = true, Height = 132, IsHitTestVisible = false, Focusable = false };
        changes.ShowChanges("El nivel llega en 51 segundos.\nEl error es de 0.3 cm.\n% falta la gráfica", "El nivel llega en 42 segundos.\nEl error es de 0.3 cm.\n\\includegraphics{respuesta}");
        var colors = new StackPanel { Spacing = 18 };
        FillColors();
        AppTheme.Follow(colors, FillColors); // El juego «Como la app» toma los suyos del tema.
        Add(Group(rows, "Colores"), colors);

        void FillColors()
        {
            colors.Children.Clear();
            colors.Children.Add(SettingsControls.CodeThemes(FillColors));
            var dots = new WrapPanel { ItemSpacing = 14, LineSpacing = 8 };
            for (var i = 0; i < CodeColors.Levels + CodeColors.Parts.Length; i++)
            {
                dots.Children.Add(SettingsControls.CodeColor(i, FillColors));
            }

            colors.Children.Add(sample);
            colors.Children.Add(changes);
            colors.Children.Add(Block("Cambiar un color", dots));
            sample.Recolor();
            changes.Recolor();
            if (CodeColors.AnyOwn)
            {
                var reset = new Button { Classes = { "quiet" }, Content = "Volver a los colores del preset", HorizontalAlignment = HorizontalAlignment.Left };
                reset.Click += (_, _) =>
                {
                    Settings.CodeOwnColors = string.Empty;
                    FillColors();
                };
                colors.Children.Add(reset);
            }
        }
    }

    private static void Exporting(StackPanel rows) =>
        Add(Group(rows, "PDF"), SettingsControls.Row("Original dentro del PDF", "Para volver a editarlo completo", SettingsControls.Segments([("Preguntar", PdfOriginalChoice.Ask), ("Siempre", PdfOriginalChoice.Always), ("Nunca", PdfOriginalChoice.Never)], Settings.PdfOriginal, v => Settings.PdfOriginal = v, "Original dentro del PDF")));

    private static void People(StackPanel rows)
    {
        var people = Group(rows, null);
        Add(people, new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children = { new Border { Classes = { "soon" }, Child = new TextBlock { Text = "Próximamente", FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Color.Parse("#5C4000")) } }, new TextBlock { Text = "Todavía no se puede editar en equipo.", VerticalAlignment = VerticalAlignment.Center } },
        });
        var name = new TextBox { Text = Settings.UserName, MaxLength = 40, Width = 210, CornerRadius = new CornerRadius(8) };
        AutomationProperties.SetName(name, "Tu nombre");
        name.LostFocus += (_, _) =>
        {
            Settings.UserName = name.Text is { } text && text.Trim() is { Length: > 0 } trimmed ? trimmed : Environment.UserName;
            name.Text = Settings.UserName;
        };
        Add(people, SettingsControls.Row("Tu nombre", "Aparece en los comentarios", name));
    }

    private static void Keyboard(StackPanel rows)
    {
        foreach (var (title, shortcuts) in Shortcuts)
        {
            var group = Group(rows, title);
            foreach (var (name, keys) in shortcuts)
            {
                Add(group, SettingsControls.Row(name, null, new TextBlock { Classes = { "detail" }, Text = keys }));
            }
        }
    }
}
