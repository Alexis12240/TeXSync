using System.Collections.Immutable;
using System.Runtime.InteropServices;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>
/// Volver a paginar solo lo que cambia. Al colocar los bloques se apunta, en cada página, cómo iba todo al llegar a su primer bloque
/// (<see cref="Mark"/>). La vez siguiente se empieza por la última marca anterior al primer cambio y, si pasado el último cambio todo
/// vuelve a ir como la otra vez, las páginas que quedan son las mismas.
/// </summary>
internal sealed partial class PageLayout
{
    /// <summary>
    /// Cómo iba la colocación justo antes de un bloque. Solo se apunta donde no hay nada a medias: ni columnas, ni objetos que aparten el
    /// texto, ni notas, ni letra capital, ni un encabezado de tabla por repetir.
    /// </summary>
    /// <param name="Index">El bloque que toca.</param>
    /// <param name="Sheets">Páginas ya acabadas.</param>
    /// <param name="Items">Cuánto hay ya en la página.</param>
    internal sealed record Mark(
        int Index, int Section, int Sheets, int Items, Sheet Sheet, double Y, double ColumnTop, double Lowest, double Gap, double Apart,
        bool Empty, bool BreakPending, bool ColumnPending, bool Opening, bool Kept, int LineNumber, int NextNumber);

    /// <summary>Una paginación entera, para aprovecharla en la siguiente.</summary>
    /// <param name="Labels">Los números que salen en cada bloque.</param>
    /// <param name="Marks">Una por página como mucho, y el bloque más lejano que se miró antes de ella: un título mira lo que lo sigue.</param>
    internal sealed record Trace(
        Document Document, string?[] Labels, List<SectionLayout> Sections, List<(Mark Mark, int Looked)> Marks,
        List<(Sheet Sheet, ImmutableArray<Primitive> Items)> Sheets, (int First, int Last)[] Spans, ImmutableArray<LaidOutPage> Pages);

    /// <summary>Lo apuntado en la última vuelta; <c>null</c> si no sirve para otra vez.</summary>
    private Trace? _trace;

    /// <summary>El bloque más lejano que se ha mirado.</summary>
    private int _looked;

    /// <summary>Aprovecha la paginación anterior al hacer esta, y apunta lo que servirá en la siguiente.</summary>
    private sealed class Recorder
    {
        private readonly PageLayout _layout;
        private readonly Trace? _old;
        private readonly string?[] _labels;
        private readonly List<SectionLayout> _sections;
        private readonly List<(Mark Mark, int Looked)> _marks = [];

        /// <summary>Hay los mismos bloques y secciones: lo de después del último cambio puede quedar igual.</summary>
        private readonly bool _aligned;

        /// <summary>El primer bloque que cambió.</summary>
        private readonly int _first;

        /// <summary>El primero de los que siguen iguales hasta el final.</summary>
        private readonly int _rest;
        private int _next;

        private Recorder(PageLayout layout, List<SectionLayout> sections, Trace? old)
        {
            (_layout, _sections, _old) = (layout, sections, old);
            layout._looked = 0;
            var blocks = layout._document.Blocks;
            _labels = new string?[blocks.Length];
            for (var i = 0; i < blocks.Length; i++)
            {
                _labels[i] = layout.LabelsOf(blocks[i]);
            }

            if (old is null)
            {
                return;
            }

            var before = old.Document.Blocks;
            bool Same(int i) => ReferenceEquals(before[i], blocks[i]) && old.Labels[i] == _labels[i];
            while (_first < before.Length && _first < blocks.Length && Same(_first))
            {
                _first++;
            }

            // Lo colocado lleva el número de su bloque: si hay más o menos, lo de después del cambio no sirve.
            _aligned = before.Length == blocks.Length && old.Sections.SequenceEqual(sections);
            _rest = blocks.Length;
            while (_aligned && _rest > _first && Same(_rest - 1))
            {
                _rest--;
            }
        }

        /// <summary><c>null</c> si en este documento unas páginas dependen de otras de un modo que las marcas no cuentan.</summary>
        public static Recorder? For(PageLayout layout, List<SectionLayout> sections)
        {
            if (layout._placed || layout._early.Count > 0 || layout._notes.Keys.Any(n => n.AtEnd)
                || (layout._notes.Count > 0 && sections.Exists(s => s.Page.Footnotes.Restart == NoteRestart.EachPage)))
            {
                return null;
            }

            // Todo lo demás del documento, los estilos, las imágenes y los ajustes, tiene que ser lo mismo.
            var old = layout._cache.Last;
            return new Recorder(layout, sections, old is not null && old.Document with { Blocks = layout._document.Blocks } == layout._document ? old : null);
        }

        /// <summary>La marca por la que se puede empezar, ya con todo lo que hay antes de ella; <c>null</c> para empezar de cero.</summary>
        public Mark? Resume(List<(Sheet Sheet, ImmutableArray<Primitive> Items)> sheets, ImmutableArray<Primitive>.Builder items, (int First, int Last)[] spans)
        {
            if (_old is null)
            {
                return null;
            }

            var at = _old.Marks.FindLastIndex(m => m.Looked < _first && SameSections(m.Mark.Section) && InOrder(_old.Sheets[m.Mark.Sheets].Items));
            if (at < 0)
            {
                return null;
            }

            (var mark, _layout._looked) = _old.Marks[at];
            _marks.AddRange(CollectionsMarshal.AsSpan(_old.Marks)[..(at + 1)]);
            sheets.AddRange(CollectionsMarshal.AsSpan(_old.Sheets)[..mark.Sheets]);
            items.AddRange(_old.Sheets[mark.Sheets].Items.AsSpan()[..mark.Items]);
            _old.Spans.AsSpan(0, mark.Section + 1).CopyTo(spans);
            return mark;
        }

        /// <summary>Lo de la página está en el orden en que se colocó: lo que flota va detrás o delante (<see cref="Layered"/>).</summary>
        private static bool InOrder(ImmutableArray<Primitive> items) => items.All(i => i.Floating is null);

        private bool SameSections(int last) =>
            _aligned || (last < _sections.Count && _old!.Sections.Take(last + 1).SequenceEqual(_sections.Take(last + 1)));

        public void Look(int block) => _layout._looked = Math.Max(_layout._looked, block);

        /// <summary>La página que va después de <paramref name="sheets"/> ya tiene su marca.</summary>
        public bool Has(int sheets) => _marks.Count > 0 && _marks[^1].Mark.Sheets == sheets;

        /// <summary>
        /// Apunta cómo va la página. Si desde aquí todo queda como la otra vez, pone las páginas que faltan y devuelve <c>true</c>: no hay
        /// más que colocar.
        /// </summary>
        public bool Reach(Mark mark, List<(Sheet Sheet, ImmutableArray<Primitive> Items)> sheets, ImmutableArray<Primitive>.Builder items, (int First, int Last)[] spans)
        {
            _marks.Add((mark, _layout._looked));

            // El espacio antes de un bloque depende del anterior, que tiene que verse y ser de los que siguen iguales.
            if (_old is null || !_aligned || mark.Index <= _rest || (_layout._document.Blocks[mark.Index - 1] is Paragraph previous && _layout.IsHidden(previous)))
            {
                return false;
            }

            var marks = _old.Marks;
            while (_next < marks.Count && marks[_next].Mark.Index < mark.Index)
            {
                _next++;
            }

            if (_next >= marks.Count || marks[_next].Mark != mark)
            {
                return false;
            }

            // Lo que ya había en la página puede ser el final de lo que cambió.
            var page = _old.Sheets[mark.Sheets];
            var fresh = false;
            foreach (var item in items)
            {
                fresh |= item.Path.IsEmpty || item.Path[0] < _rest;
            }

            if (fresh && !InOrder(page.Items))
            {
                return false;
            }

            sheets.Add(fresh ? (page.Sheet, [.. items, .. page.Items.AsSpan()[mark.Items..]]) : page);
            sheets.AddRange(CollectionsMarshal.AsSpan(_old.Sheets)[(mark.Sheets + 1)..]);
            spans[mark.Section].Last = _old.Spans[mark.Section].Last;
            _old.Spans.AsSpan(mark.Section + 1).CopyTo(spans.AsSpan(mark.Section + 1));
            foreach (var (later, looked) in CollectionsMarshal.AsSpan(marks)[(_next + 1)..])
            {
                _marks.Add((later, Math.Max(looked, _layout._looked)));
            }

            return true;
        }

        /// <summary>La página de la otra vez si no cambió nada en ella: así, quien la enseña sabe que no tiene que volver a dibujarla.</summary>
        public LaidOutPage? Kept(int index, (Sheet Sheet, ImmutableArray<Primitive> Items) sheet, PageStory header, PageStory footer, string number) =>
            _old is not null && index < _old.Sheets.Count && _old.Sheets[index].Items == sheet.Items && _old.Sheets[index].Sheet == sheet.Sheet
            && _old.Pages[index] is var page && page.Number == number && page.Header == header && page.Footer == footer ? page : null;

        public Trace Trace(List<(Sheet Sheet, ImmutableArray<Primitive> Items)> sheets, (int First, int Last)[] spans, ImmutableArray<LaidOutPage> pages) =>
            new(_layout._document, _labels, _sections, _marks, sheets, spans, pages);
    }
}
