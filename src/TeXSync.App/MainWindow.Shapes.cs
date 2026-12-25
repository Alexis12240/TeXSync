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
        ShapesButton.Flyout = Gallery(menu =>
        {
            if (RecentShapes.Count > 0)
            {
                menu.Title("Usadas hace poco");
                menu.Tiles(8, RecentShapes.Select(Shape), named: false);
            }

            foreach (var (group, shapes) in ShapeChoices)
            {
                menu.Title(group);
                menu.Tiles(8, shapes.Select(Shape), named: false);
            }
        });
        TextBoxButton.Flyout = Gallery(menu =>
        {
            menu.Title("Elige uno y arrastra en la página donde va");
            menu.Tiles(3, Editing.TextBoxStyles.Select(style => new Choice(style.Name, TextBoxPicture(style), () => DrawShape(style.Shape, "el cuadro de texto")) { Detail = style.Use }));
        });
        WordArtButton.Flyout = Gallery(FillWordArt);
        DropCapButton.Flyout = Gallery(menu => menu.Tiles(3, new (string Name, DropCap? Drop)[] { ("Ninguna", null), ("En el texto", new DropCap(3)), ("En el margen", new DropCap(3, InMargin: true)) }
            .Select(o => new Choice(o.Name, Sketches.DropCap(o.Drop), () => Pages.SetDropCap(o.Drop)))));

        Choice Shape((ShapeGeometry Geometry, string Name) choice) => new(choice.Name, Sketches.Shape(choice.Geometry), () =>
        {
            RecentShapes.Remove(choice);
            RecentShapes.Insert(0, choice);
            if (RecentShapes.Count > 8)
            {
                RecentShapes.RemoveAt(8);
            }

            DrawShape(Editing.NewShape(choice.Geometry), choice.Name);
        });
    }

    /// <summary>Las formas dibujadas hace poco, de la última a la primera (compartidas entre ventanas).</summary>
    private static readonly List<(ShapeGeometry Geometry, string Name)> RecentShapes = [];

    /// <summary>El cuadro con un texto de muestra, todos en un hueco igual.</summary>
    private static Panel TextBoxPicture(TextBoxStyle style)
    {
        var (width, height) = (style.Shape.Width.Inches, style.Shape.Height.Inches);
        var shape = style.Shape with { Width = Length.FromInches(Math.Clamp(width, 0.5, 1.7)), Height = Length.FromInches(Math.Clamp(height, 0.8, 1.35)) };
        var text = width < 1 ? "Capítulo 1" : style.Name == "Cita" ? "«Medir es saber.»" : "El texto que escribas aquí queda así.";
        return new Panel { Width = 124, Height = 92, Children = { Sketches.Real((style with { Shape = shape }).With(text), Math.Min(124, 92 * (shape.Width.Inches + 0.24) / (shape.Height.Inches + 0.24))) } };
    }

    /// <summary>
    /// WordArt: los estilos de la galería insertan un WordArt nuevo con el texto seleccionado; Contorno, Degradado,
    /// Iluminado, Efectos y Transformar cambian el WordArt seleccionado (o el texto seleccionado, todos menos el último).
    /// </summary>
    private void FillWordArt(Gallery menu)
    {
        var text = Pages.SelectedText() is { Length: > 0 } selected ? selected : "Escriba aquí su texto";
        menu.Title("Poner uno nuevo");
        menu.Tiles(3, Editing.WordArtStyles.Select(style => new Choice(style.Name, Letters(style.Format), () => Pages.InsertShape(Editing.NewWordArt(text, style.Format)))));
        menu.Title("Cambiar la forma del seleccionado");
        menu.Tiles(3, new (string Name, TextWarp Warp)[]
        {
            ("Recto", TextWarp.None), ("Arco hacia arriba", TextWarp.ArchUp), ("Arco hacia abajo", TextWarp.ArchDown),
            ("Onda", TextWarp.Wave), ("Subiendo", TextWarp.SlantUp), ("Bajando", TextWarp.SlantDown),
        }.Select(w => new Choice(w.Name, Letters(Editing.WordArtStyles[0].Format, w.Warp), () => Pages.SetTextWarp(w.Warp))));
        menu.Title("Cambiar sus letras");
        var plain = Editing.WordArtStyles[0].Format;
        foreach (var (name, choices) in new (string Name, (string Name, RunFormat Format, Action Choose)[] Choices)[]
        {
            ("Contorno", [("Sin contorno", plain, () => Pages.SetTextOutline(null)), .. new[] { ("Azul", Editing.ShapeLine), ("Negro", "000000"), ("Gris", "A5A5A5"), ("Rojo", "C00000"), ("Naranja", "ED7D31"), ("Verde", "70AD47") }.Select(c => ("Contorno " + c.Item1.ToLowerInvariant(), plain with { Color = "FFFFFF", Outline = c.Item2 }, (Action)(() => Pages.SetTextOutline(c.Item2))))]),
            ("Degradado", [("Sin degradado", plain, () => Pages.SetTextGradient(null)), .. new[] { ("celeste", "9DC3E6"), ("amarillo", "FFD966"), ("blanco", "FFFFFF"), ("gris", "A5A5A5") }.Select(c => ("Degradado hacia " + c.Item1, plain with { Gradient = c.Item2 }, (Action)(() => Pages.SetTextGradient(c.Item2))))]),
            ("Iluminado", [("Sin iluminado", plain, () => Pages.SetTextGlow(null)), .. new[] { ("dorado", "FFC000"), ("azul", "5B9BD5"), ("verde", "70AD47"), ("naranja", "ED7D31"), ("gris", "A5A5A5") }.Select(c => ("Iluminado " + c.Item1, plain with { Glow = c.Item2 }, (Action)(() => Pages.SetTextGlow(c.Item2))))]),
        })
        {
            menu.Add(new TextBlock { Classes = { "detail" }, Text = name, FontSize = 12, Margin = new Avalonia.Thickness(7, 3, 0, 0) });
            menu.Tiles(7, choices.Select(c => new Choice(c.Name, Letters(c.Format, small: true), c.Choose)), named: false);
        }

        menu.Add(new TextBlock { Classes = { "detail" }, Text = "Efectos", FontSize = 12, Margin = new Avalonia.Thickness(7, 3, 0, 0) });
        foreach (var on in new[] { true, false })
        {
            menu.Tiles(3, new (string Name, TextEffects Effect)[] { ("sombra", TextEffects.Shadow), ("reflejo", TextEffects.Reflection), ("bisel", TextEffects.Bevel) }
                .Select(e => new Choice((on ? "Poner " : "Quitar ") + e.Name, Letters(plain with { Effects = on ? e.Effect : default }), () => Pages.SetTextEffect(e.Effect, on))));
        }
    }

    /// <summary>Unas letras con este aspecto, dibujadas como en la página.</summary>
    private static Control Letters(RunFormat format, TextWarp warp = TextWarp.None, bool small = false) =>
        Sketches.Real(Editing.NewWordArt(small ? "Aa" : "TeXSync", format with { Size = small ? 40 : 30 }) with { Warp = warp, Width = Length.FromInches(small ? 0.95 : 2), Height = Length.FromInches(small || warp == TextWarp.None ? 0.75 : 1.1) }, small ? 50 : 124, small || warp == TextWarp.None ? 0.05 : 0.3);

    // ---- Relleno y contorno ----

    /// <summary>Pares de relleno y contorno que van bien juntos, con una letra oscura o clara encima.</summary>
    private static readonly (string Name, string? Fill, string? Line)[] ShapeStyles =
    [
        ("Solo contorno", null, "44546A"), ("Azul claro", "DEEAF6", "5B9BD5"), ("Verde claro", "E2EFD9", "70AD47"),
        ("Amarillo claro", "FFF2CC", "FFC000"), ("Naranja claro", "FBE5D5", "ED7D31"), ("Gris claro", "EDEDED", "A5A5A5"),
        ("Blanco", "FFFFFF", "000000"), ("Azul", "5B9BD5", Editing.ShapeLine), ("Verde", "70AD47", "507E32"),
        ("Amarillo", "FFC000", "BC8C00"), ("Naranja", "ED7D31", "AE5A21"), ("Gris azulado", "44546A", "2F3A4A"),
    ];

    /// <summary>La forma como se enseña en los menús: con su figura, y pintada como <paramref name="change"/> la dejaría.</summary>
    private static Control Painted(Shape paint, Func<Shape, Shape> change) => Sketches.Painted(change(paint));

    /// <summary>La forma que se enseña en los menús: la elegida, o una nueva si no hay ninguna.</summary>
    private Shape ShownPaint => Pages.CurrentPaint ?? Editing.NewShape(ShapeGeometry.Rectangle);

    private void FillShapeStyles(Gallery menu)
    {
        var paint = ShownPaint;
        menu.Tiles(6, ShapeStyles.Select(style =>
        {
            Shape Apply(Shape shape) => ShapePaint.Line(ShapePaint.CanFill(shape) ? ShapePaint.Fill(shape, style.Fill) : shape, style.Line);
            return new Choice(style.Name, Painted(paint, Apply), () => Pages.PaintShapes(Apply)) { Chosen = paint.Fill == style.Fill && paint.Line == style.Line && paint is { Gradient: null, Pattern: null, FillPicture: null } };
        }), named: false);
    }

    private void FillShapeFill(Gallery menu)
    {
        var paint = ShownPaint;
        menu.Colors(10, PaletteColors, "Sin relleno", paint.Fill, color => Pages.PaintShapes(s => ShapePaint.Fill(s, color)), color => Painted(paint, s => ShapePaint.Fill(s, color)));
        menu.Title("Degradado");
        menu.Tiles(6, new[] { ("Azul", "5B9BD5"), ("Verde", "70AD47"), ("Amarillo", "FFC000"), ("Naranja", "ED7D31"), ("Gris", "A5A5A5"), ("Gris azulado", "44546A") }.Select(c =>
            new Choice("Degradado " + c.Item1.ToLowerInvariant(), Painted(paint, s => ShapePaint.Fill(s, c.Item2, fade: true)), () => Pages.PaintShapes(s => ShapePaint.Fill(s, c.Item2, fade: true)))), named: false);
    }

    private void FillShapeLine(Gallery menu)
    {
        var paint = ShownPaint;
        menu.Colors(10, PaletteColors, "Sin contorno", paint.Line, color => Pages.PaintShapes(s => ShapePaint.Line(s, color)), color => Painted(paint, s => ShapePaint.Line(s, color)));

        // Sin relleno, para que se vea la línea.
        var bare = ShapePaint.Fill(paint, null);
        menu.Title("Grosor");
        menu.Tiles(6, new[] { 0.5, 1, 1.5, 2.25, 3, 6 }.Select(points => new Choice($"{points:0.##} pt", Painted(bare, s => ShapePaint.LineWidth(s, points)), () => Pages.PaintShapes(s => ShapePaint.LineWidth(s, points))) { Chosen = paint.Line is not null && Math.Abs(paint.LineWidth - points) < 0.01 }));
        menu.Title("Trazo");
        menu.Tiles(6, new[] { ("Continuo", LineDash.Solid), ("Puntos", LineDash.Dot), ("Rayas", LineDash.Dash), ("Raya y punto", LineDash.DashDot) }.Select(d =>
            new Choice(d.Item1, Painted(bare, s => ShapePaint.Dash(ShapePaint.LineWidth(s, Math.Max(1.5, s.LineWidth)), d.Item2)), () => Pages.PaintShapes(s => ShapePaint.Dash(s, d.Item2))) { Chosen = paint.Line is not null && paint.Dash == d.Item2 }));
    }

    private void DrawShape(Shape shape, string name)
    {
        Pages.ShapeToDraw = shape;
        Status.Text = $"Arrastre en la página para dibujar {(name.StartsWith("el ", StringComparison.Ordinal) ? name : $"«{name}»")}; Esc cancela.";
        FocusText();
    }
}
