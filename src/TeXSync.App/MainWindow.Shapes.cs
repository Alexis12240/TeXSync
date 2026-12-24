using Avalonia.Controls;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>Insertar › Formas, Cuadro de texto, WordArt y Letra capital.</summary>
public sealed partial class MainWindow
{
    /// <summary>La galería de Insertar › Formas, por grupos como la de Word.</summary>
    private static readonly (string Group, (ShapeGeometry Geometry, string Name)[] Shapes)[] ShapeChoices =
    [
        ("Líneas", [(ShapeGeometry.Line, "Línea")]),
        ("Rectángulos", [(ShapeGeometry.Rectangle, "Rectángulo"), (ShapeGeometry.RoundedRectangle, "Rectángulo redondeado")]),
        ("Formas básicas",
        [
            (ShapeGeometry.Ellipse, "Elipse"), (ShapeGeometry.Triangle, "Triángulo"), (ShapeGeometry.RightTriangle, "Triángulo rectángulo"),
            (ShapeGeometry.Diamond, "Rombo"), (ShapeGeometry.Parallelogram, "Paralelogramo"), (ShapeGeometry.Trapezoid, "Trapecio"),
            (ShapeGeometry.Pentagon, "Pentágono"), (ShapeGeometry.Hexagon, "Hexágono"), (ShapeGeometry.Octagon, "Octágono"),
            (ShapeGeometry.Plus, "Cruz"), (ShapeGeometry.Heart, "Corazón"),
        ]),
        ("Flechas", [(ShapeGeometry.RightArrow, "Flecha a la derecha"), (ShapeGeometry.LeftArrow, "Flecha a la izquierda"), (ShapeGeometry.UpArrow, "Flecha arriba"), (ShapeGeometry.DownArrow, "Flecha abajo")]),
        ("Diagrama de flujo",
        [
            (ShapeGeometry.Rectangle, "Proceso"), (ShapeGeometry.RoundedRectangle, "Proceso alternativo"), (ShapeGeometry.Diamond, "Decisión"),
            (ShapeGeometry.FlowchartData, "Datos"), (ShapeGeometry.FlowchartPredefinedProcess, "Proceso predefinido"), (ShapeGeometry.FlowchartDocument, "Documento"),
            (ShapeGeometry.FlowchartTerminator, "Terminador"), (ShapeGeometry.FlowchartManualInput, "Entrada manual"), (ShapeGeometry.Ellipse, "Conector"),
        ]),
        ("Estrellas", [(ShapeGeometry.Star4, "Estrella de 4 puntas"), (ShapeGeometry.Star5, "Estrella de 5 puntas"), (ShapeGeometry.Star6, "Estrella de 6 puntas")]),
        ("Llamadas", [(ShapeGeometry.RectangularCallout, "Llamada rectangular"), (ShapeGeometry.RoundedCallout, "Llamada rectangular redondeada"), (ShapeGeometry.OvalCallout, "Llamada ovalada")]),
    ];

    /// <summary>
    /// Insertar › Formas y Cuadro de texto: se elige la forma y se dibuja arrastrando sobre la página (un clic la pone
    /// con su tamaño de siempre); Esc cancela.
    /// </summary>
    private void BuildShapeControls()
    {
        var shapes = new MenuFlyout();
        foreach (var (group, choices) in ShapeChoices)
        {
            var submenu = new MenuItem { Header = group };
            foreach (var (geometry, name) in choices)
            {
                var item = new MenuItem { Header = name };
                item.Click += (_, _) => DrawShape(Editing.NewShape(geometry), name);
                submenu.Items.Add(item);
            }

            shapes.Items.Add(submenu);
        }

        ShapesButton.Flyout = shapes;
        TextBoxButton.Click += (_, _) => DrawShape(Editing.NewTextBox(), "el cuadro de texto");
        WordArtButton.Flyout = WordArtMenu();

        var drops = new MenuFlyout();
        foreach (var (header, drop) in new (string, DropCap?)[] { ("Ninguna", null), ("En texto", new DropCap(3)), ("En margen", new DropCap(3, InMargin: true)) })
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => Act(() => Pages.SetDropCap(drop));
            drops.Items.Add(item);
        }

        DropCapButton.Flyout = drops;
    }

    /// <summary>
    /// WordArt: los estilos de la galería insertan un WordArt nuevo con el texto seleccionado; Contorno, Degradado,
    /// Iluminado, Efectos y Transformar cambian el WordArt seleccionado (o el texto seleccionado, todos menos el último).
    /// </summary>
    private MenuFlyout WordArtMenu()
    {
        var menu = new MenuFlyout();
        foreach (var (name, format) in Editing.WordArtStyles)
        {
            var item = new MenuItem { Header = name };
            item.Click += (_, _) => Act(() => Pages.InsertShape(Editing.NewWordArt(Pages.SelectedText() is { Length: > 0 } selected ? selected : "Escriba aquí su texto", format)));
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());
        (string Name, string? Color)[] colors = [("Azul", Editing.ShapeLine), ("Negro", "000000"), ("Gris", "A5A5A5"), ("Rojo", "C00000"), ("Naranja", "ED7D31"), ("Verde", "70AD47"), ("Blanco", "FFFFFF")];
        MenuItem Submenu(string header, string none, Action<string?> apply, IEnumerable<(string Name, string? Color)> choices)
        {
            var submenu = new MenuItem { Header = header };
            foreach (var (name, color) in choices.Prepend((none, null)))
            {
                var item = new MenuItem { Header = name };
                item.Click += (_, _) => Act(() => apply(color));
                submenu.Items.Add(item);
            }

            return submenu;
        }

        menu.Items.Add(Submenu("Contorno del texto", "Sin contorno", Pages.SetTextOutline, colors));
        menu.Items.Add(Submenu("Degradado", "Sin degradado", Pages.SetTextGradient, [("Hacia celeste", "9DC3E6"), ("Hacia amarillo", "FFD966"), ("Hacia blanco", "FFFFFF"), ("Hacia gris", "A5A5A5")]));
        menu.Items.Add(Submenu("Iluminado", "Sin iluminado", Pages.SetTextGlow, [("Dorado", "FFC000"), ("Azul", "5B9BD5"), ("Verde", "70AD47"), ("Naranja", "ED7D31"), ("Gris", "A5A5A5")]));
        var effects = new MenuItem { Header = "Efectos" };
        foreach (var (name, effect) in new (string, TextEffects)[] { ("Sombra", TextEffects.Shadow), ("Reflejo", TextEffects.Reflection), ("Bisel", TextEffects.Bevel) })
        {
            var on = new MenuItem { Header = name };
            on.Click += (_, _) => Act(() => Pages.SetTextEffect(effect, true));
            var off = new MenuItem { Header = "Sin " + name.ToLowerInvariant() };
            off.Click += (_, _) => Act(() => Pages.SetTextEffect(effect, false));
            effects.Items.Add(on);
            effects.Items.Add(off);
        }

        menu.Items.Add(effects);
        var warps = new MenuItem { Header = "Transformar" };
        foreach (var (name, warp) in new (string, TextWarp)[]
        {
            ("Sin transformación", TextWarp.None), ("Arco hacia arriba", TextWarp.ArchUp), ("Arco hacia abajo", TextWarp.ArchDown),
            ("Onda", TextWarp.Wave), ("Inclinación hacia arriba", TextWarp.SlantUp), ("Inclinación hacia abajo", TextWarp.SlantDown),
        })
        {
            var item = new MenuItem { Header = name };
            item.Click += (_, _) => Act(() => Pages.SetTextWarp(warp));
            warps.Items.Add(item);
        }

        menu.Items.Add(warps);
        return menu;
    }

    private void DrawShape(Shape shape, string name)
    {
        Pages.ShapeToDraw = shape;
        Status.Text = $"Arrastre en la página para dibujar {(name.StartsWith("el ", StringComparison.Ordinal) ? name : $"«{name}»")}; Esc cancela.";
        Pages.Focus();
    }
}
