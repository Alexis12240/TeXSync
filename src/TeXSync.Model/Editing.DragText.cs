namespace TeXSync.Model;

public static partial class Editing
{
    /// <summary>
    /// Arrastrar texto seleccionado, como en Word: lo mueve (o, con <paramref name="copy"/>, lo copia) a otra posición
    /// con su formato. Devuelve el documento y dónde quedó el texto, para dejarlo seleccionado. Soltarlo dentro de sí
    /// mismo no cambia nada.
    /// </summary>
    public static (Document Document, TextPosition From, TextPosition To) MoveText(this Document document, TextPosition from, TextPosition to, TextPosition at, bool copy)
    {
        if (from > to)
        {
            (from, to) = (to, from);
        }

        if (from == to || !from.Paragraph.SameContainer(to.Paragraph) || (!copy && at >= from && at <= to))
        {
            return (document, from, to);
        }

        var clipping = document.Copy(from, to);
        if (copy)
        {
            var (pasted, end) = document.Paste(at, clipping);
            return (pasted, at, end);
        }

        if (at < from)
        {
            // Lo de antes no se mueve al borrar: primero se quita y luego se pone.
            var (deleted, _) = document.Delete(from, to);
            var (pasted, end) = deleted.Paste(at, clipping);
            return (pasted, at, end);
        }

        // Después: primero se pone (lo de antes no se mueve) y luego se quita el original, corriendo lo pegado.
        var (inserted, after) = document.Paste(at, clipping);
        var (result, _) = inserted.Delete(from, to);
        return (result, ShiftAfterDelete(at, from, to), ShiftAfterDelete(after, from, to));
    }

    /// <summary>Dónde queda una posición posterior a un tramo borrado.</summary>
    private static TextPosition ShiftAfterDelete(TextPosition position, TextPosition from, TextPosition to)
    {
        if (position.Paragraph.Equals(to.Paragraph))
        {
            return new TextPosition(from.Paragraph, from.Offset + (position.Offset - to.Offset));
        }

        // Un párrafo posterior del mismo contenedor, o algo dentro de un bloque posterior (una celda de una tabla).
        var removed = to.Paragraph.Index - from.Paragraph.Index;
        var container = from.Paragraph.Steps.Length - 1;
        var steps = position.Paragraph.Steps;
        if (removed > 0 && steps.Length > container && steps.AsSpan(0, container).SequenceEqual(from.Paragraph.Steps.AsSpan(0, container))
            && steps[container] > to.Paragraph.Index)
        {
            return position with { Paragraph = new BlockPath(steps.SetItem(container, steps[container] - removed)) };
        }

        return position;
    }
}
