using System.Globalization;
using System.Xml.Linq;
using TeXSync.Model;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace TeXSync.Formats.Docx;

/// <summary>Medidas de las letras en <c>w:rPr</c>: espaciado, ancho, altura sobre la línea base y ajuste de pares.</summary>
internal sealed partial class DocxWriter
{
    private static void ApplyLetterMetrics(XElement properties, RunFormat before, RunFormat after)
    {
        void Put(string name, double? old, double? now, double unit)
        {
            if (old != now)
            {
                Set<W.RunProperties>(properties, name, now is { } value ? Val(name, Math.Round(value * unit).ToString(CultureInfo.InvariantCulture)) : null);
            }
        }

        Put("spacing", before.LetterSpacing, after.LetterSpacing, 20);
        Put("w", before.LetterScale, after.LetterScale, 100);
        Put("kern", before.KernFrom, after.KernFrom, 2);
        Put("position", before.Raise, after.Raise, 2);
    }
}
