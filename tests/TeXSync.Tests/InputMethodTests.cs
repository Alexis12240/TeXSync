using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Interactivity;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Entrada con métodos de entrada (IME): composición sin confirmar y texto confirmado.</summary>
public sealed class InputMethodTests
{
    public InputMethodTests() => Headless.Start();

    [Fact]
    public void Composition_is_shown_without_editing_and_the_committed_text_is_typed()
    {
        Headless.Run(() =>
        {
            var view = new DocumentView { Document = new Document([new Paragraph(null, [new TextRun("ab")])]) };
            var request = new TextInputMethodClientRequestedEventArgs { RoutedEvent = InputElement.TextInputMethodClientRequestedEvent };
            view.RaiseEvent(request);
            var client = Assert.IsType<DocumentInputClient>(request.Client);
            Assert.True(client.SupportsPreedit);

            client.SetPreeditText("にほん", 3);
            Assert.Equal("にほん", view.Preedit);
            Assert.Equal("ab", view.Document!.Blocks[0].PlainText);

            // Mientras compone, las flechas y el borrado son del método de entrada, no del documento.
            view.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Back });
            Assert.Equal("ab", view.Document!.Blocks[0].PlainText);

            view.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = "日本" });
            Assert.Equal(string.Empty, view.Preedit);
            Assert.Equal("日本ab", view.Document!.Blocks[0].PlainText);
        });
    }
}
