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
        WordArtButton.Click += (_, _) => Act(() => Pages.InsertShape(Editing.NewWordArt(Pages.SelectedText() is { Length: > 0 } selected ? selected : "Escriba aquí su texto")));

        var drops = new MenuFlyout();
        foreach (var (header, drop) in new (string, DropCap?)[] { ("Ninguna", null), ("En texto", new DropCap(3)), ("En margen", new DropCap(3, InMargin: true)) })
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => Act(() => Pages.SetDropCap(drop));
            drops.Items.Add(item);
        }

        DropCapButton.Flyout = drops;
    }

    private void DrawShape(Shape shape, string name)
    {
        Pages.ShapeToDraw = shape;
        Status.Text = $"Arrastre en la página para dibujar {(name.StartsWith("el ", StringComparison.Ordinal) ? name : $"«{name}»")}; Esc cancela.";
        Pages.Focus();
    }
}
