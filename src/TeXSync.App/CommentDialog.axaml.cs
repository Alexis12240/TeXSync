using Avalonia.Controls;
using Avalonia.Input;

namespace TeXSync.App;

/// <summary>Lo elegido en el cuadro de un comentario; <see cref="Text"/> <c>null</c> lo elimina.</summary>
internal sealed record CommentChoice(string? Text);

/// <summary>
/// Cuadro para escribir un comentario nuevo o leer, cambiar y eliminar uno que ya existe. Ctrl+Intro acepta; Intro
/// solo, como en el globo de Word, empieza otra línea. Devuelve <c>null</c> si se cancela.
/// </summary>
public sealed partial class CommentDialog : Window
{
    public CommentDialog()
        : this("Comentario", string.Empty, existing: false)
    {
    }

    /// <param name="heading">Quién lo escribe o lo escribió, y cuándo.</param>
    /// <param name="existing">Se abre uno que ya existe: se puede eliminar.</param>
    internal CommentDialog(string heading, string text, bool existing)
    {
        InitializeComponent();
        Title = existing ? "Comentario" : "Nuevo comentario";
        Heading.Text = heading;
        Body.Text = text;
        RemoveButton.IsVisible = existing;
        RemoveButton.Click += (_, _) => Close(new CommentChoice(null));
        OkButton.Click += (_, _) => Accept();
        CancelButton.Click += (_, _) => Close(null);
        Body.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                e.Handled = true;
                Accept();
            }
        };
        Opened += (_, _) =>
        {
            Body.Focus();
            Body.CaretIndex = text.Length;
        };
    }

    private void Accept()
    {
        if (string.IsNullOrWhiteSpace(Body.Text))
        {
            Body.Focus();
            return;
        }

        Close(new CommentChoice(Body.Text.Trim()));
    }
}
