using System.Collections.Immutable;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Diapositivas: el cursor en el ancla quiere decir que no se escribe en ningún objeto.</summary>
internal sealed partial class DocumentEditor
{
    /// <summary>El documento es una presentación con objetos en posición fija.</summary>
    public bool HasSlides => Whole.ArePlaced();

    /// <summary>Número (desde 0) de la diapositiva del cursor.</summary>
    public int CurrentSlide => Caret?.Paragraph.Steps[0] ?? 0;

    /// <summary>El cursor está en la diapositiva y no en el texto de un objeto.</summary>
    private bool OnSlide => _story is null && _note is null && Caret is { Paragraph.Steps.Length: 1 } && Document.ArePlaced();

    /// <summary>El cursor está en el texto de este objeto del ancla de la página.</summary>
    internal bool IsWritingIn(int page, int inline) =>
        SelectedImage is null && page < Pages.Length && Caret is { Paragraph.Steps: [var block, var own, ..] }
        && block == (Pages[page].Section ?? Document.Blocks.Length - 1) && own == inline;

    /// <summary>
    /// Al escribir sin estar en un texto, como en PowerPoint: se escribe en el objeto seleccionado o en el primer marcador
    /// vacío de la diapositiva. Sin ninguno, lo escrito quedará en un cuadro de texto nuevo (<see cref="Slides.Settle"/>).
    /// </summary>
    private void EnterObject()
    {
        if (!OnSlide)
        {
            return;
        }

        var slide = CurrentSlide;
        var target = SelectedImage is { } selected
            ? Document.ObjectsOf(slide).Where(o => o.Inline == selected.Inline && o.Shape.Blocks is [Paragraph, ..])
            : Document.ObjectsOf(slide).Where(o => o.Shape.Role != SlideRole.None && o.Shape.Picture is null && o.Shape.Blocks is [Paragraph { Inlines.IsEmpty: true }]);
        if (target.Select(o => (int?)o.Inline).FirstOrDefault() is { } inline)
        {
            var blocks = ((Paragraph)Document.Blocks[slide]).Inlines[inline] is PreservedInline { Shape: { } shape } ? shape.Blocks : [];
            if (blocks.LastOrDefault() is Paragraph last)
            {
                SetCaret(new TextPosition(new BlockPath([slide, inline, -1, blocks.Length - 1]), last.PlainText.Length), extend: false);
            }
        }
    }

    /// <summary>De dónde a dónde va el texto del objeto seleccionado en la diapositiva; <c>null</c> si no tiene.</summary>
    private (TextPosition From, TextPosition To)? ObjectText()
    {
        if (SelectedImage is not { } selected || Document.ObjectsOf(CurrentSlide).FirstOrDefault(o => o.Inline == selected.Inline).Shape is not { } shape
            || shape.Blocks.IsEmpty || shape.Blocks.Any(b => b is not Paragraph))
        {
            return null;
        }

        TextPosition At(int block, int offset) => new(new BlockPath([CurrentSlide, selected.Inline, -1, block]), offset);
        return (At(0, 0), At(shape.Blocks.Length - 1, shape.Blocks[^1].PlainText.Length));
    }

    /// <summary>Esc: del texto de un objeto se pasa a tenerlo seleccionado, y de ahí a la diapositiva.</summary>
    public bool LeaveObject()
    {
        if (!HasSlides || _story is not null || Caret is not { } caret)
        {
            return false;
        }

        var selected = SelectedImage is null && caret.Paragraph.Steps is [var slide, var inline, ..] ? new ImageSelection(BlockPath.Top(slide), inline) : null;
        SetCaret(new TextPosition(BlockPath.Top(caret.Paragraph.Steps[0]), 0), extend: false);
        SelectedImage = selected;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Lleva el cursor a una diapositiva.</summary>
    public void GoToSlide(int slide)
    {
        if (HasSlides)
        {
            SetCaret(new TextPosition(BlockPath.Top(Math.Clamp(slide, 0, Document.Blocks.Length - 1)), 0), extend: false);
        }
    }

    /// <summary>Añade una diapositiva tras la del cursor, con la maqueta dada o la que corresponde a la que sigue.</summary>
    public void AddSlide(SlideLayout? layout = null) => ChangeSlides((document, slide) =>
        (layout ?? document.LayoutAfter(slide)) is { } used ? (document.AddSlide(slide, used), slide + 1) : (document, slide));

    public void DuplicateSlide() => ChangeSlides((document, slide) => (document.DuplicateSlide(slide), slide + 1));

    public void RemoveSlide() => ChangeSlides((document, slide) => (document.RemoveSlide(slide), Math.Min(slide, Math.Max(document.Blocks.Length - 2, 0))));

    /// <summary>Mueve la diapositiva del cursor hacia el principio (-1) o hacia el final (1).</summary>
    public void MoveSlide(int direction) => ChangeSlides((document, slide) => (document.MoveSlide(slide, slide + direction), slide + direction));

    /// <summary>Oculta al presentar la diapositiva del cursor, o la vuelve a mostrar.</summary>
    public void HideSlide(bool hidden) => ChangeSlides((document, slide) => (document.HideSlide(slide, hidden), slide));

    /// <summary>Cambia las notas del orador de una diapositiva. Lo que se escribe seguido en la misma línea se deshace de una vez.</summary>
    public void SetNotes(int slide, string notes) =>
        Commit(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"notes {slide} {notes.Count(c => c == '\n')}"), Document.WithNotes(slide, notes), Caret, Anchor, SelectedImage);

    private void ChangeSlides(Func<Document, int, (Document Document, int Slide)> change)
    {
        if (!HasSlides)
        {
            return;
        }

        CloseHeaderFooter();
        var (document, slide) = change(Document, CurrentSlide);
        Commit(null, document, new TextPosition(BlockPath.Top(slide), 0), null, null);
    }

    /// <summary>Pone un objeto en la diapositiva del cursor y lo deja seleccionado.</summary>
    private void AddObject(Shape shape)
    {
        var slide = CurrentSlide;
        var (document, inline) = Document.AddObject(slide, shape);
        Commit(null, document, new TextPosition(BlockPath.Top(slide), 0), null, new ImageSelection(BlockPath.Top(slide), inline));
    }

    /// <summary>Selecciona todos los objetos de la diapositiva.</summary>
    private void SelectObjects()
    {
        var path = BlockPath.Top(CurrentSlide);
        var objects = Document.ObjectsOf(CurrentSlide).Select(o => new ImageSelection(path, o.Inline)).ToImmutableArray();
        if (!objects.IsEmpty)
        {
            SelectedImage = objects[0];
            _alsoSelected.AddRange(objects.Skip(1));
        }

        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }
}
