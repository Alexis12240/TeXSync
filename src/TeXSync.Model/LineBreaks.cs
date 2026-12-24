using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>
/// Dónde acababa cada renglón de un párrafo en el archivo del que vino, si ese formato lo dice (un PDF). Sirve para que se
/// siga viendo igual aunque cada programa corte los renglones a su manera, y no toca el texto: vale mientras sus letras, su
/// tipo de letra y su ancho sean los mismos. Al editar, los renglones anteriores al cambio siguen en su sitio y los demás se
/// cortan como los de cualquier párrafo.
/// </summary>
/// <param name="Width">Ancho del texto, en puntos, sin las sangrías del párrafo.</param>
/// <param name="Ends">Cada renglón, en orden. Puede no llegar al final del párrafo.</param>
public sealed record LineBreaks(double Width, ImmutableArray<WrittenLine> Ends)
{
    /// <summary>Los renglones que siguen valiendo: dónde acaba cada uno, contando desde el principio del párrafo.</summary>
    /// <param name="paragraph">El párrafo, como está ahora.</param>
    /// <param name="style">El estilo con el que se ve.</param>
    public IEnumerable<(int End, WrittenLine Line)> Valid(Paragraph paragraph, ParagraphStyle style)
    {
        ArgumentNullException.ThrowIfNull(paragraph);
        ArgumentNullException.ThrowIfNull(style);
        var reader = new Reader(paragraph, style);
        var end = 0;
        foreach (var line in Ends)
        {
            if (line.Length <= 0 || reader.Next(line.Length) != line.Hash)
            {
                yield break;
            }

            end += line.Length;
            yield return (end, line);
        }
    }

    /// <summary>Los mismos renglones con la huella del texto que tienen ahora.</summary>
    public LineBreaks Sealed(Paragraph paragraph, ParagraphStyle style)
    {
        ArgumentNullException.ThrowIfNull(paragraph);
        ArgumentNullException.ThrowIfNull(style);
        var reader = new Reader(paragraph, style);
        return this with { Ends = [.. Ends.Select(l => l with { Hash = reader.Next(l.Length) })] };
    }

    /// <summary>Lo que ocupa un elemento al contar los caracteres de un renglón: una imagen, una ecuación o una nota son uno.</summary>
    public static int LengthOf(Inline inline) => inline switch
    {
        TextRun run => run.Text.Length,
        Bookmark or CommentMark => 0,
        PreservedInline preserved => preserved.Text.Length,
        _ => 1,
    };

    /// <summary>Recorre el texto de un párrafo y da la huella de cada tramo: sus letras y el formato que cambia su ancho.</summary>
    private sealed class Reader(Paragraph paragraph, ParagraphStyle style)
    {
        private int _inline;
        private int _at;

        public uint Next(int length)
        {
            // El tamaño se compara al medio punto, que es como lo guarda Word.
            var hash = new Fnv64().Add(style.FontFamily).Add((ulong)Math.Round(style.FontSize * 2)).Add(style.Bold).Add(style.Italic);
            RunFormat? last = null;
            while (length > 0 && _inline < paragraph.Inlines.Length)
            {
                var inline = paragraph.Inlines[_inline];
                var size = LengthOf(inline);
                var part = Math.Min(length, size - _at);
                if (part > 0)
                {
                    if (inline is TextRun run)
                    {
                        // Un tramo partido en dos con el mismo formato es el mismo texto.
                        var format = new RunFormat(run.Format.Bold, run.Format.Italic, Font: run.Format.Font, Size: run.Format.Size is { } points ? Math.Round(points * 2) : null, Script: run.Format.Script, SmallCaps: run.Format.SmallCaps);
                        hash = last == format ? hash : format.AddTo(hash);
                        last = format;
                        foreach (var letter in run.Text.AsSpan(_at, part))
                        {
                            hash = hash.Add((ulong)letter);
                        }
                    }
                    else
                    {
                        hash = hash.Add(1UL << 32);
                    }
                }

                length -= part;
                _at += part;
                if (_at >= size)
                {
                    (_inline, _at) = (_inline + 1, 0);
                }
            }

            return length > 0 ? 0 : Math.Max(1, (uint)(hash.Value ^ (hash.Value >> 32)));
        }
    }
}

/// <summary>Un renglón de un párrafo.</summary>
/// <param name="Length">Sus caracteres, con los espacios del final.</param>
/// <param name="IsDivided">Acaba en medio de una palabra, con un guion que no está en el texto.</param>
/// <param name="Hash">Huella de su texto (<see cref="LineBreaks.Sealed"/>); 0 si aún no se ha calculado.</param>
/// <param name="Room">
/// Los puntos que quedaban libres en la página debajo de él, si era el último de la suya: con ese sitio, y solo con ese, lo que
/// sigue empieza en otra página. <c>null</c> en los demás.
/// </param>
public readonly record struct WrittenLine(int Length, bool IsDivided = false, uint Hash = 0, double? Room = null);
