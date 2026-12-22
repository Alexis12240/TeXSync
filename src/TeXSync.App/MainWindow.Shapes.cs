using Avalonia.Controls;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>Insertar › Formas, Cuadro de texto, WordArt y Letra capital.</summary>
public sealed partial class MainWindow
{
    private static readonly (ShapeGeometry Geometry, string Name)[] ShapeChoices =
    [
        (ShapeGeometry.Rectangle, "Rectángulo"), (ShapeGeometry.RoundedRectangle, "Rectángulo redondeado"), (ShapeGeometry.Ellipse, "Elipse"),
        (ShapeGeometry.Triangle, "Triángulo"), (ShapeGeometry.RightTriangle, "Triángulo rectángulo"), (ShapeGeometry.Diamond, "Rombo"),
        (ShapeGeometry.RightArrow, "Flecha a la derecha"), (ShapeGeometry.LeftArrow, "Flecha a la izquierda"), (ShapeGeometry.UpArrow, "Flecha arriba"),
        (ShapeGeometry.DownArrow, "Flecha abajo"), (ShapeGeometry.Line, "Línea"),
    ];

    private void BuildShapeControls()
    {
        var shapes = new MenuFlyout();
        foreach (var (geometry, name) in ShapeChoices)
        {
            var item = new MenuItem { Header = name };
            item.Click += (_, _) => Act(() => Pages.InsertShape(Editing.NewShape(geometry)));
            shapes.Items.Add(item);
        }

        ShapesButton.Flyout = shapes;
        TextBoxButton.Click += (_, _) => Act(() => Pages.InsertShape(Editing.NewTextBox()));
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
}
