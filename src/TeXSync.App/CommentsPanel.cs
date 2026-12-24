using System.Collections.Immutable;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace TeXSync.App;

/// <summary>Un comentario como se enseña, venga del documento o de su proyecto.</summary>
/// <param name="Quote">El texto que comenta; vacío si no se sabe.</param>
internal sealed record CommentCard(string Id, string? Author, string? Date, string Quote, string Text, bool Done, ImmutableArray<CommentCard> Replies);

/// <summary>
/// El panel de comentarios: los abiertos y los resueltos, cada uno con su conversación. No sabe dónde se guardan: pide cada
/// cambio a la ventana y vuelve a enseñar lo que haya.
/// </summary>
internal sealed class CommentsPanel : UserControl
{
    private readonly StackPanel _list = new() { Margin = new Thickness(12, 4, 12, 16), Spacing = 10 };
    private readonly RadioButton _open = new() { Classes = { "option", "segment" }, GroupName = "comentarios", IsChecked = true };
    private readonly RadioButton _closed = new() { Classes = { "option", "segment" }, GroupName = "comentarios" };
    private ImmutableArray<CommentCard> _cards = [];

    /// <summary>El texto que se va a comentar; <c>null</c> si no se está escribiendo uno nuevo.</summary>
    private string? _draft;
    private string _draftText = string.Empty;
    private string? _editing;

    public CommentsPanel()
    {
        _open.IsCheckedChanged += (_, _) => Fill();
        var tabs = new Border { Classes = { "segments" }, Margin = new Thickness(12, 0, 12, 8), Child = new UniformGrid { Rows = 1, Children = { _open, _closed } } };
        var header = SidePieces.Header("Comentarios", SidePieces.Button("\ue266", "Nuevo", "Comentar lo seleccionado (Ctrl+Alt+M)", () => Create?.Invoke()), SidePieces.Button("\ue5cd", null, "Cerrar", () => Close?.Invoke()));
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(tabs, Dock.Top);
        Content = new DockPanel { Children = { header, tabs, new ScrollViewer { Content = _list, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } } };
    }

    public Action? Create { get; set; }

    public Action? Close { get; set; }

    /// <summary>Se eligió un comentario: para llevar a su sitio.</summary>
    public Action<string>? Chosen { get; set; }

    public Action<string>? Added { get; set; }

    public Action<string, string>? Replied { get; set; }

    public Action<string, string>? Changed { get; set; }

    public Action<string, bool>? Resolved { get; set; }

    public Action<string>? Removed { get; set; }

    /// <summary>El comentario elegido.</summary>
    public string? Current { get; private set; }

    /// <summary>Enseña los comentarios que hay ahora.</summary>
    public void Show(ImmutableArray<CommentCard> cards)
    {
        _cards = cards;
        Fill();
    }

    /// <summary>Elige un comentario y lo trae a la vista.</summary>
    public void Select(string id)
    {
        if (_cards.FirstOrDefault(c => c.Id == id || c.Replies.Any(r => r.Id == id)) is not { } card)
        {
            return;
        }

        Current = card.Id;
        (_draft, _editing) = (null, null);
        (card.Done ? _closed : _open).IsChecked = true;
        Fill();
        var shown = _list.Children.FirstOrDefault(c => Equals(c.Tag, card.Id));
        Dispatcher.UIThread.Post(() => shown?.BringIntoView(), DispatcherPriority.Loaded);
    }

    /// <summary>Empieza a escribir un comentario sobre un texto.</summary>
    public void StartDraft(string quote)
    {
        (_draft, _draftText, _editing, Current) = (quote, string.Empty, null, null);
        _open.IsChecked = true;
        Fill();
    }

    /// <summary>Mientras se escribe, lo comentado es lo que esté seleccionado.</summary>
    public void Retarget(string quote)
    {
        if (_draft is not null && _draft != quote && _list.Children.FirstOrDefault() is Border { Child: StackPanel card })
        {
            _draft = quote;
            card.Children[1] = Quoted(quote);
        }
    }

    private void Fill()
    {
        var open = _cards.Where(c => !c.Done).ToList();
        _open.Content = $"Abiertos ({open.Count})";
        _closed.Content = $"Resueltos ({_cards.Length - open.Count})";
        _list.Children.Clear();
        if (_draft is not null)
        {
            _list.Children.Add(Draft(_draft));
        }

        var shown = _open.IsChecked == true ? open : [.. _cards.Where(c => c.Done)];
        _list.Children.AddRange(shown.Select(Card));
        if (_list.Children.Count == 0)
        {
            _list.Children.Add(new TextBlock
            {
                Classes = { "detail" },
                Margin = new Thickness(4, 10),
                TextWrapping = TextWrapping.Wrap,
                Text = _open.IsChecked == true ? "Selecciona una parte del texto y elige «Nuevo» para comentarla." : "Aquí quedan los comentarios que resuelvas.",
            });
        }
    }

    private Border Draft(string quote)
    {
        var text = new TextBox { Classes = { "note" }, Text = _draftText, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 72, PlaceholderText = "Escribe tu comentario" };
        AutomationProperties.SetName(text, "Tu comentario");
        var add = new Button { Classes = { "primary", "short" }, Content = "Comentar", IsEnabled = _draftText.Trim().Length > 0 };
        text.TextChanged += (_, _) =>
        {
            _draftText = text.Text ?? string.Empty;
            add.IsEnabled = _draftText.Trim().Length > 0;
        };
        void Send()
        {
            if (_draftText.Trim() is { Length: > 0 } written)
            {
                _draft = null;
                Added?.Invoke(written);
            }
        }

        add.Click += (_, _) => Send();
        var cancel = new Button { Classes = { "side" }, Content = "Cancelar" };
        cancel.Click += (_, _) => Cancel();
        text.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control)
            {
                Send();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                Cancel();
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        text.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => text.Focus());
        return new Border
        {
            Classes = { "comment", "current" },
            Child = new StackPanel
            {
                Spacing = 8,
                Children = { Who(Settings.UserName, "Ahora"), Quoted(quote), text, new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 6, Children = { cancel, add } } },
            },
        };

        void Cancel()
        {
            _draft = null;
            Fill();
        }
    }

    private Border Card(CommentCard card)
    {
        var current = card.Id == Current;
        var body = new StackPanel { Spacing = 8, Children = { Who(card.Author, When(card.Date)) } };
        if (card.Quote.Length > 0)
        {
            body.Children.Add(Quoted(card.Quote));
        }

        body.Children.Add(current && _editing == card.Id ? Writer(card.Text, "Cambiar el comentario", text =>
        {
            _editing = null;
            Changed?.Invoke(card.Id, text);
        }, multiline: true) : Said(card.Text));
        foreach (var reply in card.Replies)
        {
            body.Children.Add(new Border { Classes = { "reply" }, Child = new StackPanel { Spacing = 6, Children = { Who(reply.Author, When(reply.Date)), Said(reply.Text) } } });
        }

        if (current)
        {
            if (!card.Done)
            {
                body.Children.Add(Writer(string.Empty, "Responder", text => Replied?.Invoke(card.Id, text)));
            }

            var resolve = SidePieces.Button(card.Done ? "\ue166" : "\ue5ca", card.Done ? "Volver a abrir" : "Resolver", card.Done ? "Ponerlo otra vez entre los abiertos" : "Darlo por cerrado; queda en Resueltos", () => Resolved?.Invoke(card.Id, !card.Done));
            var edit = SidePieces.Button("\ue3c9", null, "Cambiar el texto", () =>
            {
                _editing = _editing == card.Id ? null : card.Id;
                Fill();
            });
            var remove = SidePieces.Button("\ue872", null, "Eliminar el comentario y sus respuestas", () => Removed?.Invoke(card.Id));
            var right = new StackPanel { Orientation = Orientation.Horizontal, Children = { edit, remove } };
            DockPanel.SetDock(right, Dock.Right);
            body.Children.Add(new DockPanel { Margin = new Thickness(-6, 0), Children = { right, resolve } });
            resolve.HorizontalAlignment = HorizontalAlignment.Left;
        }

        var border = new Border { Classes = { "comment" }, Tag = card.Id, Child = body, Focusable = true };
        border.Classes.Set("current", current);
        AutomationProperties.SetName(border, $"Comentario de {card.Author ?? "alguien"}: {card.Text}");
        if (!current)
        {
            border.PointerPressed += (_, _) => Choose();
            border.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    Choose();
                    e.Handled = true;
                }
            };
        }

        return border;

        void Choose()
        {
            Select(card.Id);
            Chosen?.Invoke(card.Id);
        }
    }

    /// <summary>Un cuadro donde Intro envía lo escrito.</summary>
    private static TextBox Writer(string initial, string prompt, Action<string> send, bool multiline = false)
    {
        var box = new TextBox { Classes = { "note" }, Text = initial, PlaceholderText = prompt, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap };
        AutomationProperties.SetName(box, prompt);
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && box.Text?.Trim() is { Length: > 0 } text)
            {
                send(text);
                e.Handled = true;
            }
        };
        return box;
    }

    private static SelectableTextBlock Said(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 14 };

    private static Border Quoted(string quote) => new()
    {
        Classes = { "quote" },
        IsVisible = quote.Length > 0,
        Child = new TextBlock { Text = quote.Split('\n')[0], TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis },
    };

    private static Grid Who(string? author, string when)
    {
        var name = new TextBlock { Text = author ?? "Sin autor", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var date = new TextBlock { Classes = { "detail" }, Text = when, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(name, 1);
        Grid.SetColumn(date, 2);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 8, Children = { SidePieces.Avatar(author), name, date } };
    }

    private static string When(string? date) =>
        DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when) ? $"{SidePieces.Day(when, DateTimeOffset.Now)}, {SidePieces.Time(when)}" : string.Empty;
}
