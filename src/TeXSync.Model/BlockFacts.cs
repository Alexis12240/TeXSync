using System.Runtime.CompilerServices;

namespace TeXSync.Model;

/// <summary>
/// Lo que se pregunta de todos los bloques con cada tecla: sus palabras y si llevan comentarios o cambios. Un bloque no
/// cambia nunca, así que se averigua una vez por bloque, y al escribir solo se mira el párrafo que se edita.
/// </summary>
public static class BlockFacts
{
    private static readonly ConditionalWeakTable<Block, Facts> Known = [];

    /// <summary>Palabras del cuerpo y de las tablas; con <paramref name="shapes"/>, también las de las formas.</summary>
    public static int Words(this Document document, bool shapes)
    {
        ArgumentNullException.ThrowIfNull(document);
        var words = 0;
        foreach (var block in document.Blocks)
        {
            var facts = Of(block);
            words += facts.Words + (shapes ? facts.ShapeWords : 0);
        }

        return words;
    }

    internal static bool HasComments(Block block) => Of(block).Comments;

    internal static bool HasRevisions(Block block) => Of(block).Revisions;

    private static Facts Of(Block block) => Known.GetValue(block, static b =>
    {
        var paragraphs = Paragraphs(b).ToList();
        return new Facts(
            Count(b.PlainText),
            b is Paragraph own ? own.Inlines.Select(Slides.AsShape).OfType<Shape>().SelectMany(s => s.Leaves()).SelectMany(s => s.Blocks).Sum(t => Count(t.PlainText)) : 0,
            paragraphs.Exists(p => p.Inlines.Any(i => i is Comment or CommentMark)),
            paragraphs.Exists(p => p.FormatChange is not null || p.MarkRevision is not null || p.Inlines.Any(i => Editing.RevisionOf(i.Wrapper) is not null || i is TextRun { FormatChange: not null })));
    });

    private static int Count(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    /// <summary>Los párrafos de un bloque, entrando en las tablas y en las formas.</summary>
    private static IEnumerable<Paragraph> Paragraphs(Block block) => block switch
    {
        Paragraph paragraph => paragraph.Inlines.OfType<PreservedInline>().Select(i => i.Shape).OfType<Shape>()
            .SelectMany(s => s.Leaves()).SelectMany(s => s.Blocks).SelectMany(Paragraphs).Prepend(paragraph),
        Table table => table.Rows.SelectMany(r => r.Cells).SelectMany(c => c.Blocks).SelectMany(Paragraphs),
        _ => [],
    };

    private sealed record Facts(int Words, int ShapeWords, bool Comments, bool Revisions);
}
