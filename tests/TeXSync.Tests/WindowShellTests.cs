using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TeXSync.App;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Pptx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>La barra del título, el panel Archivo y los colores de la ventana.</summary>
public sealed class WindowShellTests
{
    private static readonly string[] Grounds = ["CanvasBrush", "CardBrush", "SoftBrush"];
    private static readonly string[] Texts = ["InkBrush", "SubBrush", "BlueBrush"];
    private static readonly string[] Formats = ["WordBrush", "LatexBrush", "SlidesBrush", "PdfBrush"];

    private static MainWindow Open(Document document, string name)
    {
        // Sin ruta: con ella, el archivo quedaría en los recientes del usuario.
        var window = new MainWindow();
        window.Show();
        window.Show(document, null, name);
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    [Fact]
    public void A_setting_with_a_long_option_keeps_room_for_its_name() => Headless.Run(() =>
    {
        var row = SettingsControls.Row("LaTeX para tus documentos", "Con cuál se compila", SettingsView.Choice("LaTeX", [("Automático: MiKTeX 25.4 de este equipo, instalado para todos los usuarios", string.Empty)], string.Empty, _ => { }));
        var window = new Window { Width = 380, Height = 300, Content = row };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.True(row.Children[0].Bounds.Width > 140, $"{row.Children[0].Bounds.Width}");
        window.Close();
    });

    [Fact]
    public void A_document_without_a_file_is_never_shown_as_saved() => Headless.Run(() =>
    {
        var window = Open(DocxFile.New(PageSetup.Default, "es-ES"), "Informe.docx");
        Assert.Equal("Informe", window.DocumentTitleName.Text);
        Assert.Equal(".docx", window.DocumentTitleExtension.Text);
        Assert.Equal("Sin guardar", window.SaveStateText.Text);
        window.OpenFilePanel();
        Assert.Equal("Todavía no tiene archivo", window.FileFolderText.Text);
        Assert.Equal("Sin guardar", window.FileStateText.Text);
        window.Close();
    });

    /// <summary>A 1024 de ancho, Exportar tapaba Minimizar y Maximizar.</summary>
    [Fact]
    public void Nothing_reaches_the_window_buttons_at_any_width() => Headless.Run(() =>
    {
        var window = Open(DocxFile.New(PageSetup.Default, "es-ES"), "Informe.docx");
        foreach (var width in (ReadOnlySpan<double>)[720, 819, 820, 900, 999, 1000, 1024, 1100, 1259, 1260, 1280, 1920])
        {
            window.Width = width;
            Dispatcher.UIThread.RunJobs();
            var export = Left(window.ExportButton) + window.ExportButton.Bounds.Width;
            Assert.True(export <= Left(window.MinimizeButton) && Left(window.Views) + window.Views.Bounds.Width <= Left((Control)window.ExportButton.Parent!), $"{width}: {export}, {Left(window.MinimizeButton)}, {Left((Control)window.ExportButton.Parent!)}");
        }

        window.Close();

        double Left(Control control) => control.TranslatePoint(default, window)!.Value.X;
    });

    /// <summary>A 720 de ancho y con un documento abierto, Configuración quedaba debajo de los botones de la ventana.</summary>
    [Fact]
    public void The_home_buttons_leave_room_for_the_window_buttons() => Headless.Run(() =>
    {
        var window = Open(DocxFile.New(PageSetup.Default, "es-ES"), "Un documento con un nombre bastante largo.docx");
        window.ShowHome();
        foreach (var width in (ReadOnlySpan<double>)[720, 800, 900, 1080, 1280, 1920])
        {
            window.Width = width;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var end = Left(window.Home.SettingsButton) + window.Home.SettingsButton.Bounds.Width;
            Assert.True(end <= Left(window.MinimizeButton), $"{width}: {end}, {Left(window.MinimizeButton)}");
            Assert.True(Left(window.Home.ReturnButton) >= Left(window.Home.Mark) + window.Home.Mark.Bounds.Width, $"{width}");
        }

        window.Close();

        double Left(Control control) => control.TranslatePoint(default, window)!.Value.X;
    });

    /// <summary>Con poco sitio se va el texto «Guardado», que su icono ya dice, antes que una parte del nombre.</summary>
    [Fact]
    public void The_saved_text_gives_its_room_to_the_name() => Headless.Run(() =>
    {
        var window = Open(DocxFile.New(PageSetup.Default, "es-ES"), "Practica de laboratorio numero dos.docx");
        window.Width = 1000;
        Dispatcher.UIThread.RunJobs();
        Assert.False(window.SaveStateText.IsVisible);
        window.Width = 1900;
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.SaveStateText.IsVisible);
        window.Close();
    });

    /// <summary>La barra de buscar, abierta antes de dividir, tapaba los botones del otro lado.</summary>
    [Fact]
    public void The_search_bar_moves_down_when_the_view_is_split() => Headless.Run(() =>
    {
        var window = Open(DocxFile.New(PageSetup.Default, "es-ES"), "Informe.docx");
        window.FindRailButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var before = window.FindIsland.Margin.Top;
        window.Views.Mode = ViewMode.Split;
        Assert.True(window.FindIsland.Margin.Top > before);
        window.Views.Mode = ViewMode.Edit;
        Assert.Equal(before, window.FindIsland.Margin.Top);
        window.Close();
    });

    /// <summary>El de Ecuación se quedó fuera del diseño común: fondo negro puro y botones grises.</summary>
    [Fact]
    public void Every_dialog_has_the_common_look() => Headless.Run(() =>
    {
        AppTheme.All[0].Apply(Application.Current!);
        foreach (var type in typeof(MainWindow).Assembly.GetTypes().Where(t => t.Name.EndsWith("Dialog", StringComparison.Ordinal) && t.IsSubclassOf(typeof(Window)) && t.GetConstructor(Type.EmptyTypes) is not null))
        {
            var dialog = (Window)Activator.CreateInstance(type)!;
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True((dialog.Background as ISolidColorBrush)?.Color == AppTheme.All[0].Canvas, type.Name);
            dialog.Close();
        }
    });

    /// <summary>
    /// Windows se queda con los clics de la franja de arriba, para arrastrar la ventana, salvo en lo que dice que es un control.
    /// En Linux no pasa: los botones de vista, sin decirlo, solo fallaban en Windows.
    /// </summary>
    [Fact]
    public void Every_control_at_the_top_takes_its_own_clicks() => Headless.Run(() =>
    {
        var window = Open(PptxFile.New("es-ES"), "Clase.pptx");
        Check(window.Main, 8);
        window.OpenFilePanel();
        Check(window.FilePanel, 0);
        window.ShowHome();
        Check(window.Home, 2);
        window.OpenSettings();
        Check(window.SettingsPane, 0);
        window.Close();

        void Check(Control screen, int least)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(); // Se busca bajo el puntero en lo último que se dibujó.
            Dispatcher.UIThread.RunJobs();
            var seen = 0;
            foreach (var control in screen.GetVisualDescendants().OfType<Control>().Where(c => c is Button or TextBox && c.IsEffectivelyVisible && c.IsEffectivelyEnabled))
            {
                if (control.TranslatePoint(control.Bounds.WithX(0).WithY(0).Center, window) is { Y: < 46 } at && window.InputHitTest(at) is Visual hit && (hit == control || control.IsVisualAncestorOf(hit)))
                {
                    var role = hit.GetSelfAndVisualAncestors().Select(WindowDecorationProperties.GetElementRole).First(r => r != WindowDecorationsElementRole.None);
                    Assert.True(role == WindowDecorationsElementRole.User, $"{control.GetType().Name} {control.Name}: {role}");
                    seen++;
                }
            }

            Assert.True(seen >= least, $"{screen.Name}: {seen}");
        }
    });

    /// <summary>Cambiar el nombre mueve el archivo; con el autoguardado, cerrar no pregunta y deja lo escrito en él.</summary>
    [Fact]
    public void The_name_in_the_bar_is_the_name_of_the_file()
    {
        var folder = Directory.CreateTempSubdirectory("texsync").FullName;
        try
        {
            var (first, second) = (Path.Combine(folder, "Uno.tex"), Path.Combine(folder, "Dos.tex"));
            File.WriteAllText(first, "\\documentclass{article}\n\\begin{document}\nHola.\n\\end{document}\n");
            File.WriteAllText(Path.Combine(folder, "Tres.tex"), "x");
            Headless.Run(() =>
            {
                var window = new MainWindow();
                window.Show();
                window.Show(DocumentFile.Load(first), first);
                window.Rename("Tres");
                Assert.True(File.Exists(first));
                window.Rename("Dos");
                Assert.Equal("Dos", window.DocumentTitleName.Text);
                Assert.True(File.Exists(second) && !File.Exists(first));
                window.Pages.TypeText("Digo: ");
                window.Close();
                Dispatcher.UIThread.RunJobs();
            });
            Assert.Contains("Digo: Hola.", File.ReadAllText(second), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>El gestor sale pegado a su botón, y la diapositiva se encoge para seguir entera en lo que queda.</summary>
    [Fact]
    public void The_files_open_next_to_their_button_and_the_slide_still_fits() => Headless.Run(() =>
    {
        var before = Settings.Files;
        Settings.Files = false;
        var window = Open(PptxFile.New("es-ES"), "Clase.pptx");
        Dispatcher.UIThread.RunJobs();
        var whole = window.Pages.Zoom;
        window.FilesButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.FilesBar.IsVisible);
        var button = window.FilesButton.TranslatePoint(default, window)!.Value.X;
        Assert.InRange(button - window.FilesBar.TranslatePoint(new Point(window.FilesBar.Bounds.Width, 0), window)!.Value.X, 0, 12);
        Assert.True(window.Pages.Zoom < whole, $"{window.Pages.Zoom} y antes {whole}");

        window.IndexRailButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal((true, false), (window.NavigationPane.IsVisible, window.FilesBar.IsVisible));
        window.Close();
        Settings.Files = before;
    });

    [Fact]
    public void The_file_panel_replaces_the_document_until_escape() => Headless.Run(() =>
    {
        var window = Open(PptxFile.New("es-ES"), "Clase.pptx");
        window.FileButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(window.FilePanel.IsVisible);

        // El documento sigue debajo hasta que el panel termina de entrar.
        Assert.True(SpinWait.SpinUntil(
            () =>
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                return !window.Main.IsVisible;
            },
            TimeSpan.FromSeconds(10)));
        Assert.Equal("Convertir en artículo", window.ConvertKindLabel.Text);
        Assert.Contains("slides", window.FileSheet.Classes);

        window.FilePanel.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Assert.False(window.FilePanel.IsVisible);
        Assert.True(window.Main.IsVisible);
        Assert.True(window.Pages.IsFocused);
        window.Close();
    });

    /// <summary>El clic derecho ofrece lo que sirve para lo que hay bajo el cursor, y nada de lo demás.</summary>
    [Fact]
    public void The_context_menu_fits_what_is_under_the_cursor() => Headless.Run(() =>
    {
        var window = Open(DocxFile.New(PageSetup.Default, "es-ES"), "Informe.docx");
        var pages = window.Pages;
        Assert.Contains("Poner un vínculo...", Options());
        Assert.DoesNotContain("Fila arriba", Options());

        pages.SetLink("curso", "https://example.com");
        Assert.Contains("Quitar el vínculo", Options());

        pages.InsertTable(2, 2);
        Assert.Contains("Fila arriba", Options());
        Choose("Fila arriba");
        Assert.Equal(3, pages.Document!.Blocks.OfType<Table>().Single().Rows.Length);

        pages.SelectAll();
        pages.DeleteSelected();
        pages.InsertShape(Editing.NewChart(ChartKind.Column));
        Assert.Contains("Editar los datos...", Options());
        Assert.DoesNotContain("Fuente...", Options());
        Choose("Partes de un todo y puntos: circular");
        Assert.Equal(ChartKind.Pie, pages.CurrentChart!.Kind);
        window.Close();

        List<Button> Buttons()
        {
            pages.ContextFlyout!.ShowAt(pages);
            return [.. ((Control)((Flyout)pages.ContextFlyout).Content!).GetLogicalDescendants().OfType<Button>()];
        }

        List<string> Options()
        {
            var names = Buttons().ConvertAll(b => Avalonia.Automation.AutomationProperties.GetName(b)!);
            pages.ContextFlyout!.Hide();
            return names;
        }

        void Choose(string name) => Buttons().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    });

    /// <summary>
    /// El clic derecho actúa sobre lo que hay bajo el puntero aunque caiga en el borde de una celda, que con el otro botón se arrastra.
    /// </summary>
    [Fact]
    public void A_right_click_acts_on_the_table_under_the_pointer_and_not_on_the_selected_chart() => Headless.Run(() =>
    {
        var window = Open(DocxFile.New(PageSetup.Default, "es-ES"), "Informe.docx");
        var pages = window.Pages;
        pages.InsertTable(2, 2);
        pages.Editor!.MoveToDocumentEdge(end: true, extend: false);
        pages.InsertShape(Editing.NewChart(ChartKind.Column));
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var sheet = pages.GetVisualDescendants().OfType<Control>().First(c => c.GetType().Name == "PageView");
        var cell = pages.Editor.Pages[0].Items.OfType<CellPrimitive>().First().Box;
        foreach (var at in new[] { cell.Center, new Point(cell.Right, cell.Center.Y) })
        {
            pages.Editor.Press(0, pages.Editor.Pages[0].Items.OfType<ShapePrimitive>().First().Box.Center, extend: false);
            pages.Editor.Release();
            Assert.NotNull(pages.CurrentChart);
            var point = sheet.TranslatePoint(at, window)!.Value;
            window.MouseDown(point, Avalonia.Input.MouseButton.Right);
            window.MouseUp(point, Avalonia.Input.MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(pages.CurrentDrawing);
            Assert.True(pages.InTable);
            pages.ContextFlyout!.Hide();
        }

        window.Close();
    });

    /// <summary>Un estilo se prueba con el menú abierto, que no tapa la forma ni se sale de la ventana.</summary>
    [Fact]
    public void A_shape_is_painted_with_its_menu_open_beside_it() => Headless.Run(() =>
    {
        var window = Open(DocxFile.New(PageSetup.Default, "es-ES"), "Informe.docx");
        var pages = window.Pages;
        pages.InsertShape(Editing.NewShape(ShapeGeometry.Rectangle));
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var shape = pages.SelectedRectangle()!.Value;
        var point = pages.TranslatePoint(shape.Center, window)!.Value;
        window.MouseDown(point, Avalonia.Input.MouseButton.Right);
        window.MouseUp(point, Avalonia.Input.MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var menu = (Control)((Flyout)pages.ContextFlyout!).Content!;
        var box = new Rect(menu.TranslatePoint(default, window)!.Value, menu.Bounds.Size);
        Assert.True(new Rect(window.ClientSize).Contains(box), box.ToString());
        Assert.False(box.Intersects(new Rect(pages.TranslatePoint(shape.TopLeft, window)!.Value, shape.Size)), box.ToString());

        Button Named(string name) => menu.GetLogicalDescendants().OfType<Button>().First(b => Avalonia.Automation.AutomationProperties.GetName(b)?.StartsWith(name, StringComparison.Ordinal) == true);
        Named("Relleno").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Named("Sin relleno").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Null(pages.CurrentPaint!.Fill);
        Assert.True(pages.ContextFlyout!.IsOpen);
        Named("Volver").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Named("Contorno");
        pages.ContextFlyout.Hide();
        window.Close();
    });

    /// <summary>El vínculo sale de la clase elegida: un correo no necesita que se escriba «mailto:».</summary>
    [Fact]
    public void The_link_dialog_builds_its_target_from_the_chosen_kind() => Headless.Run(() =>
    {
        var dialog = new LinkDialog("Escríbeme", string.Empty, true, ["Resultados"], false);
        Assert.Null(dialog.Target);
        dialog.Address.Text = "ana@example.com";
        dialog.Kind.SelectedIndex = 1;
        Assert.Equal("mailto:ana@example.com", dialog.Target);
        dialog.Kind.SelectedIndex = 2;
        Assert.Null(dialog.Target);
        dialog.Places.SelectedIndex = 0;
        Assert.Equal("#Resultados", dialog.Target);
    });

    /// <summary>Las galerías de la cinta se dibujan al abrirse, también la segunda vez, y cada opción dice su nombre.</summary>
    [Fact]
    public void Every_ribbon_gallery_opens_with_named_options() => Headless.Run(() =>
    {
        var window = Open(DocxFile.New(PageSetup.Default, "es-ES"), "Informe.docx");
        var galleries = window.GetLogicalDescendants().OfType<Button>().Where(b => b.Flyout is GalleryFlyout).ToList();
        Assert.NotEmpty(galleries);
        foreach (var owner in galleries)
        {
            for (var time = 0; time < 2; time++)
            {
                owner.Flyout!.ShowAt(owner);
                var options = ((Control)((Flyout)owner.Flyout).Content!).GetLogicalDescendants().OfType<Button>().Where(b => b.Classes.Contains("pick")).ToList();
                Assert.True(options.Count > 0, owner.Name);
                Assert.All(options, o => Assert.False(string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetName(o)), owner.Name));
                owner.Flyout.Hide();
            }
        }

        window.Close();
    });

    /// <summary>De un tema claro a otro claro también cambia todo, de una vez; lo que no está a la vista, al volver.</summary>
    [Fact]
    public void What_follows_the_theme_changes_once_with_each_theme() => Headless.Run(() =>
    {
        var application = Avalonia.Application.Current!;
        var light = AppTheme.All.Where(t => !t.IsDark).Take(2).ToArray();
        light[0].Apply(application);
        var (follower, updates) = (new Avalonia.Controls.Border(), 0);
        AppTheme.Follow(follower, () => updates++);
        var window = new Window { Content = follower };
        window.Show();
        light[1].Apply(application);
        Assert.Equal(1, updates);

        window.Content = null;
        light[0].Apply(application);
        Assert.Equal(1, updates);
        window.Content = follower;
        Assert.Equal(2, updates);
        window.Close();
        AppTheme.All[0].Apply(application);
    });

    /// <summary>En todos los temas, el texto se lee sobre cada fondo (4,5 a 1, el mínimo de WCAG AA).</summary>
    [Fact]
    public void Every_theme_has_enough_contrast() => Headless.Run(() =>
    {
        List<string> low = [];
        var application = Avalonia.Application.Current!;
        foreach (var theme in AppTheme.All)
        {
            theme.Apply(application);
            foreach (var ground in Grounds)
            {
                foreach (var text in Texts)
                {
                    Check(theme.Name, text, ground);
                }
            }

            // Lo apagado no tiene que llegar a tanto, pero se tiene que poder leer.
            Check(theme.Name, "ButtonForegroundDisabled", "CardBrush", 2.9);

            // El color del formato solo se usa en las pestañas.
            foreach (var format in Formats)
            {
                Check(theme.Name, format, "CanvasBrush");
            }
        }

        AppTheme.All[0].Apply(application);
        Assert.True(low.Count == 0, string.Join('\n', low));

        void Check(string theme, string text, string ground, double least = 4.5)
        {
            double a = Light(text), b = Light(ground), ratio = (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
            if (ratio < least)
            {
                low.Add($"{theme}: {text} sobre {ground}, {ratio:0.00}");
            }
        }

        double Light(string key)
        {
            var color = ((SolidColorBrush)application.FindResource(key)!).Color;
            return (0.2126 * Linear(color.R)) + (0.7152 * Linear(color.G)) + (0.0722 * Linear(color.B));
        }

        static double Linear(byte value) => value / 255d is var c && c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    });
}
