using System.Collections.Immutable;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>
/// Los comentarios, en su panel de la derecha. Los de un documento de Word van en él; el código de LaTeX y las presentaciones
/// no tienen dónde llevarlos, así que van en el proyecto o, si no lo es, con el historial del archivo.
/// </summary>
public sealed partial class MainWindow
{
    private readonly CommentsPanel _commentsPanel = new();

    /// <summary>Los comentarios que no van dentro del documento.</summary>
    private ImmutableArray<SideComment> _comments = [];

    /// <summary>Los comentarios de este documento se guardan aparte de él.</summary>
    private bool CommentsAside => IsLatex || Pages.HasSlides;

    private void BuildCommentControls()
    {
        NewCommentButton.Click += (_, _) => NewComment();
        PreviousCommentButton.Click += (_, _) => GoToComment(-1);
        NextCommentButton.Click += (_, _) => GoToComment(1);
        Pages.OpenComment = comment => OpenComment(comment.ParentId ?? comment.Id);
        _commentsPanel.Create = NewComment;
        _commentsPanel.Close = CloseSidePanel;
        _commentsPanel.Chosen = ShowCommentPlace;
        _commentsPanel.Added = AddComment;
        _commentsPanel.Replied = (id, text) => ChangeComments(id, c => Pages.ReplyToComment(c, text, Author, Initials(Author)), () => _comments.Add(Aside(text, string.Empty) with { ParentId = id }), pdf => pdf.ReplyToNote(id, text));
        _commentsPanel.Changed = (id, text) => ChangeComments(id, c => Pages.ChangeComment(c, text), () => [.. _comments.Select(c => c.Id == id ? c with { Text = text } : c)], pdf => pdf.ChangeNote(id, text));
        _commentsPanel.Resolved = (id, done) => ChangeComments(id, c => Pages.ResolveComment(c, done), () => [.. _comments.Select(c => c.Id == id ? c with { Done = done } : c)], pdf => pdf.ResolveNote(id, done));
        _commentsPanel.Removed = id => ChangeComments(id, Pages.RemoveComment, () => _comments.RemoveAll(c => c.Id == id || c.ParentId == id), pdf => pdf.RemoveNote(id));
        Pages.SelectionChanged += (_, _) => _commentsPanel.Retarget(TextToComment());
        _code.CaretMoved += (_, _) => _commentsPanel.Retarget(TextToComment());

        // El atajo de Word.
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.M, KeyModifiers.Control | KeyModifiers.Alt), Command = new Command(NewComment) });
    }

    /// <summary>Opciones de comentario del menú contextual.</summary>
    private IEnumerable<Control> CommentMenuItems()
    {
        if (!CommentsAside && Pages.CommentAtCaret is { } comment)
        {
            yield return Wire(Item("\ue0b9", "Ver el comentario", null, () => OpenComment(comment.ParentId ?? comment.Id)));
            yield return Wire(Item("\ue16f", "Eliminar comentario", null, () => Act(() => Pages.RemoveComment(comment))));
        }
        else
        {
            yield return Wire(Item("\ue0b9", "Nuevo comentario", null, NewComment));
        }
    }

    /// <summary>Autor de los comentarios nuevos y de las versiones.</summary>
    private static string Author => Settings.UserName;

    /// <summary>Iniciales de un nombre: la primera letra de cada palabra, como las pone Word.</summary>
    internal static string Initials(string name) =>
        string.Concat(name.Split([' ', '.', '_', '-'], StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpper(w[0], CultureInfo.CurrentCulture)));

    /// <summary>Las conversaciones del documento, estén donde estén, en su orden.</summary>
    private ImmutableArray<CommentCard> Comments()
    {
        if (_pdf is { } pdf)
        {
            return [.. pdf.Notes().Select(n => new CommentCard(n.Id, n.Author, n.Date?.ToString("O", CultureInfo.InvariantCulture), n.Quote.Length > 0 ? n.Quote : $"Página {n.Page}", n.Text, n.Done, []))];
        }

        if (Pages.Document is null)
        {
            return [];
        }

        if (CommentsAside)
        {
            return [.. _comments.Where(c => c.ParentId is null).OrderBy(c => c.Slide).ThenBy(c => c.Slide < 0 ? PlaceInCode(c) : 0)
                .Select(c => Card(c, [.. _comments.Where(r => r.ParentId == c.Id).Select(r => Card(r, []))]))];
        }

        return [.. Pages.Comments.Select(root => Shown(root, Pages.CommentedText(root), [.. Pages.CommentThread(root).Where(c => c.ParentId is not null).Select(r => Shown(r, string.Empty, []))]))];

        static CommentCard Card(SideComment c, ImmutableArray<CommentCard> replies) => new(c.Id, c.Author, c.Date, c.Quote, c.Text, c.Done, replies);
        static CommentCard Shown(Comment c, string quote, ImmutableArray<CommentCard> replies) => new(c.Id, c.Author, c.Date, quote, c.Text, c.Done, replies);
    }

    /// <summary>El texto que se comentaría ahora: lo seleccionado o, en el código y en las diapositivas, su línea o su título.</summary>
    private string TextToComment()
    {
        if (!IsLatex)
        {
            return Pages.SelectedText().Trim() is { Length: > 0 } text || !Pages.HasSlides ? Pages.SelectedText().Trim() : SlideText(Pages.CaretPage - 1).Split('\n')[0];
        }

        var selected = _inCode || !OnScreen(Pages) ? _code.Selected : Pages.SelectedText();
        return (selected.Trim() is { Length: > 0 } chosen ? chosen : _code.LineAt(_code.Caret)).Split('\n')[0].Trim();
    }

    private void NewComment()
    {
        if (_pdf is { } pdf)
        {
            pdf.AskNote();
            return;
        }

        if (Pages.Document is null || Pages.InNote || Pages.InHeaderFooter)
        {
            return;
        }

        FlushCode();
        var quote = TextToComment();
        OpenSidePanel(_commentsPanel);
        _commentsPanel.StartDraft(quote);
    }

    private void OpenComment(string id)
    {
        OpenSidePanel(_commentsPanel);
        _commentsPanel.Select(id);
        MarkComments();
    }

    private SideComment Aside(string text, string quote) =>
        new(Guid.NewGuid().ToString("N"), Author, DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture), quote, text, Slide: Pages.HasSlides && !IsLatex ? Pages.CaretPage - 1 : -1);

    private void AddComment(string text)
    {
        string? id;
        if (_pdf is { } pdf)
        {
            id = pdf.AddNote(text);
        }
        else if (CommentsAside)
        {
            var comment = Aside(text, TextToComment());
            id = comment.Id;
            SetComments(_comments.Add(comment));
        }
        else
        {
            id = Pages.AddComment(text, Author, Initials(Author))?.Id;
        }

        SyncSidePanel();
        if (id is not null)
        {
            _commentsPanel.Select(id);
        }
    }

    /// <summary>Cambia un comentario donde esté: en el documento o aparte.</summary>
    private void ChangeComments(string id, Action<Comment> inside, Func<ImmutableArray<SideComment>> aside, Action<PdfView> inPdf)
    {
        if (_pdf is { } pdf)
        {
            inPdf(pdf);
        }
        else if (CommentsAside)
        {
            SetComments(aside());
        }
        else if (Pages.Comments.FirstOrDefault(c => c.Id == id) is { } comment)
        {
            inside(comment);
        }

        SyncSidePanel();
    }

    /// <summary>Los comentarios de aparte se guardan al momento; sin archivo, con él.</summary>
    private async void SetComments(ImmutableArray<SideComment> comments)
    {
        _comments = comments;
        if (_file is not { } file)
        {
            _saved = null;
            ShowStatus();
            ScheduleAutoSave();
            return;
        }

        try
        {
            await Task.Run(() => file.SaveComments(comments));
        }
        catch (Exception exception) when (FileErrors.IsOpening(exception))
        {
            Status.Text = $"No se pudo guardar el comentario: {FileErrors.Explain(exception, file.Path)}";
        }
    }

    /// <summary>Lleva al texto de un comentario.</summary>
    private void ShowCommentPlace(string id)
    {
        if (_pdf is { } pdf)
        {
            pdf.GoToNote(id);
        }
        else if (!CommentsAside)
        {
            if (Pages.Comments.FirstOrDefault(c => c.Id == id) is { } comment)
            {
                Pages.GoToComment(comment);
            }
        }
        else if (_comments.FirstOrDefault(c => c.Id == id) is { } aside)
        {
            if (aside.Slide >= 0)
            {
                Pages.GoToSlide(SlideOf(aside));
            }
            else if (PlaceInCode(aside) is >= 0 and var at)
            {
                _code.Reveal(at);
            }
        }

        MarkComments();
    }

    private int PlaceInCode(SideComment comment) => comment.Quote.Length == 0 ? -1 : _code.Text.IndexOf(comment.Quote, StringComparison.Ordinal);

    /// <summary>Marca en el código lo que está comentado.</summary>
    private void MarkComments() => _code.Commented = !IsLatex ? [] :
    [
        .. _comments.Where(c => c.ParentId is null && !c.Done).Select(c => (Start: PlaceInCode(c), c.Quote.Length, Current: SideContent == _commentsPanel && _commentsPanel.Current == c.Id)).Where(m => m.Start >= 0),
    ];

    /// <summary>La diapositiva de un comentario: la más cercana a la suya que aún tenga su texto, por si se movió.</summary>
    private int SlideOf(SideComment comment)
    {
        var last = Math.Max(0, Pages.PageCount - 1);
        return Enumerable.Range(0, Pages.PageCount).OrderBy(i => Math.Abs(i - comment.Slide)).Cast<int?>().FirstOrDefault(i => SlideText(i!.Value).Contains(comment.Quote.Split('\n')[0], StringComparison.Ordinal))
            ?? Math.Min(comment.Slide, last);
    }

    private string SlideText(int slide) =>
        Pages.Document?.Blocks.OfType<Paragraph>().ElementAtOrDefault(slide) is { } paragraph
            ? string.Join('\n', paragraph.Inlines.Select(Slides.AsShape).OfType<Shape>().SelectMany(s => s.Leaves()).SelectMany(s => s.Blocks).Select(b => b.PlainText.Trim()).Where(t => t.Length > 0))
            : string.Empty;

    /// <summary>Lleva al comentario abierto anterior o siguiente, dando la vuelta al llegar al final.</summary>
    private void GoToComment(int direction)
    {
        var comments = Comments().Where(c => !c.Done).ToList();
        if (comments.Count == 0)
        {
            Status.Text = "No hay comentarios abiertos.";
            return;
        }

        var current = comments.FindIndex(c => c.Id == (_commentsPanel.Current ?? Pages.CommentAtCaret?.Id));
        var next = current < 0 ? (direction > 0 ? 0 : comments.Count - 1) : (current + direction + comments.Count) % comments.Count;
        OpenComment(comments[next].Id);
        ShowCommentPlace(comments[next].Id);
    }
}
