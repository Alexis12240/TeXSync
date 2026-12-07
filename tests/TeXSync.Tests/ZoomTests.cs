using Avalonia;
using Avalonia.Input;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Zoom de la vista: se limita como en Word y responde a Ctrl + rueda en pasos de 10 %.</summary>
public sealed class ZoomTests
{
    public ZoomTests() => Headless.Start();

    [Fact]
    public void Zoom_is_clamped_like_word()
    {
        Headless.Run(() =>
        {
            var view = View();
            var changes = 0;
            view.ZoomChanged += (_, _) => changes++;

            view.Zoom = 2;
            Assert.Equal(2, view.Zoom);
            view.Zoom = 50;
            Assert.Equal(DocumentView.MaxZoom, view.Zoom);
            view.Zoom = 0;
            Assert.Equal(DocumentView.MinZoom, view.Zoom);
            view.Zoom = DocumentView.MinZoom;
            Assert.Equal(3, changes);
        });
    }

    [Fact]
    public void Control_wheel_zooms_in_steps_of_ten_percent()
    {
        Headless.Run(() =>
        {
            var view = View();
            Wheel(view, 1, KeyModifiers.Control);
            Assert.Equal(1.1, view.Zoom, 6);

            Wheel(view, -1, KeyModifiers.Control);
            Wheel(view, -1, KeyModifiers.Control);
            Assert.Equal(0.9, view.Zoom, 6);

            // Sin Ctrl la rueda desplaza, no cambia el zoom.
            Wheel(view, 1, KeyModifiers.None);
            Assert.Equal(0.9, view.Zoom, 6);
        });
    }

    private static DocumentView View() => new() { Document = new Document([new Paragraph(null, [new TextRun("hola")])]) };

    private static void Wheel(DocumentView view, double delta, KeyModifiers modifiers) =>
        view.RaiseEvent(new PointerWheelEventArgs(view, new Pointer(1, PointerType.Mouse, true), view, new Point(100, 100), 0,
            new PointerPointProperties(), modifiers, new Vector(0, delta)) { RoutedEvent = InputElement.PointerWheelChangedEvent });
}
