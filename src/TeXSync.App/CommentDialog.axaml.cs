using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace TeXSync.App;

/// <summary>
/// Lo elegido en el cuadro de un comentario: su texto (<c>null</c> lo elimina con sus respuestas), una respuesta nueva y
/// si la conversación queda resuelta.
/// </summary>
internal sealed record CommentChoice(string? Text, string? Reply = null, bool? Done = null);

/// <summary>Una respuesta ya escrita, para mostrarla en el cuadro.</summary>
internal sealed record CommentReplyView(string Heading, string Text);

/// <summary>
/// Cuadro para escribir un comentario nuevo o leer la conversación de uno que ya existe: cambiar su texto, responder,
/// resolverla o eliminarla. Ctrl+Intro acepta; Intro solo, como en el globo de Word, empieza otra línea. Devuelve
/// <c>null</c> si se cancela.
/// </summary>
public sealed partial class CommentDialog : Window
{
    private bool? _done;

    public CommentDialog()
        : this("Comentario", string.Empty, existing: false)
    {
    }

    /// <param name="heading">Quién lo escribe o lo escribió, y cuándo.</param>
    /// <param name="existing">Se abre uno que ya existe: se puede responder, resolver y eliminar.</param>
    /// <param name="replies">Las respuestas que ya tiene.</param>
    /// <param name="done">Si la conversación está resuelta.</param>
    internal CommentDialog(string heading, string text, bool existing, IReadOnlyList<CommentReplyView>? replies = null, bool done = false)
    {
        InitializeComponent();
        Title = existing ? "Comentario" : "Nuevo comentario";
        Heading.Text = heading + (done ? " · Resuelto" : string.Empty);
        Body.Text = text;
        RemoveButton.IsVisible = existing;
        ResolveButton.IsVisible = existing;
        ReplyBox.IsVisible = existing && !done;
        ResolveButton.Content = done ? "Volver a abrir" : "Resolver";
        foreach (var reply in replies ?? [])
        {
            Replies.Children.Add(new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    new TextBlock { Text = reply.Heading, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = reply.Text, TextWrapping = TextWrapping.Wrap },
                },
            });
        }

        RepliesView.IsVisible = Replies.Children.Count > 0;
        RemoveButton.Click += (_, _) => Close(new CommentChoice(null));
        ResolveButton.Click += (_, _) =>
        {
            _done = !done;
            Accept();
        };
        OkButton.Click += (_, _) => Accept();
        CancelButton.Click += (_, _) => Close(null);
        foreach (var box in new[] { Body, ReplyBox })
        {
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control))
                {
                    e.Handled = true;
                    Accept();
                }
            };
        }

        Opened += (_, _) =>
        {
            var focus = existing && !done ? ReplyBox : Body;
            focus.Focus();
            focus.CaretIndex = focus.Text?.Length ?? 0;
        };
    }

    private void Accept()
    {
        if (string.IsNullOrWhiteSpace(Body.Text))
        {
            Body.Focus();
            return;
        }

        var reply = string.IsNullOrWhiteSpace(ReplyBox.Text) ? null : ReplyBox.Text.Trim();
        Close(new CommentChoice(Body.Text.Trim(), reply, _done));
    }
}
