using System.Collections.Immutable;
using System.Globalization;

namespace TeXSync.Model;

public static partial class Slides
{
    /// <summary>Clase del campo que muestra el número de su diapositiva.</summary>
    public const string NumberField = "slidenum";

    /// <summary>
    /// Pone al día los números que muestran las diapositivas tras añadir, quitar o mover alguna. La presentación puede no
    /// empezar en 1: el primer número sale de lo que mostraba <paramref name="before"/>.
    /// </summary>
    private static Document Renumbered(this Document document, Document before)
    {
        if (before.Blocks.Select((b, i) => FirstNumber(b) - i).FirstOrDefault(n => n is not null) is not { } first)
        {
            return document;
        }

        return document with
        {
            Blocks = [.. document.Blocks.Select((b, i) => b is Paragraph anchor ? Anchor(anchor, (first + i).ToString(CultureInfo.InvariantCulture)) : b)],
        };

        static Block Anchor(Paragraph anchor, string number)
        {
            var inlines = Map(anchor.Inlines, i => i is PreservedInline { Shape: { } shape } own && Numbered(shape, number) is var changed && !ReferenceEquals(changed, shape) ? own with { Shape = changed } : i);
            return inlines == anchor.Inlines ? anchor : anchor with { Inlines = inlines };
        }
    }

    private static int? FirstNumber(Block block) => ((block as Paragraph)?.Inlines ?? []).OfType<PreservedInline>().Select(i => i.Shape).OfType<Shape>().SelectMany(s => s.Leaves())
        .SelectMany(s => s.Blocks).OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<PreservedInline>().Where(f => f.Kind == NumberField)
        .Select(f => int.TryParse(f.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : (int?)null).FirstOrDefault(n => n is not null);

    /// <summary>La forma con ese número en sus campos; la misma si no cambia ninguno.</summary>
    private static Shape Numbered(Shape shape, string number)
    {
        var children = Map(shape.Children, c => Numbered(c, number));
        var blocks = Map(shape.Blocks, b =>
        {
            if (b is not Paragraph paragraph)
            {
                return b;
            }

            var inlines = Map(paragraph.Inlines, i => i is PreservedInline { Kind: NumberField } field && field.Text != number ? field with { Text = number } : i);
            return inlines == paragraph.Inlines ? b : paragraph with { Inlines = inlines };
        });
        return children == shape.Children && blocks == shape.Blocks ? shape : shape with { Children = children, Blocks = blocks };
    }

    /// <summary>La misma lista si no cambia ninguno.</summary>
    private static ImmutableArray<T> Map<T>(ImmutableArray<T> items, Func<T, T> change)
        where T : class
    {
        var changed = items;
        for (var i = 0; i < items.Length; i++)
        {
            if (change(items[i]) is var item && !ReferenceEquals(item, items[i]))
            {
                changed = changed.SetItem(i, item);
            }
        }

        return changed;
    }
}
