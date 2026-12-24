using System.Text;
using System.Xml;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.Docx;

/// <summary>Casillas de formulario y guías de pronunciación: se ven como en Word y se escriben como estaban.</summary>
internal sealed partial class DocxReader
{
    /// <summary>Letra de un texto en una escritura compleja (<c>w:rtl</c>, <c>w:cs</c>), que Word guarda aparte de la de los demás.</summary>
    private readonly record struct ComplexScript(string? Font, double? Size, bool? Bold, bool? Italic)
    {
        public RunFormat Apply(RunFormat format) => format with
        {
            Font = Font ?? format.Font,
            Size = Size ?? format.Size,
            Bold = Bold ?? false,
            Italic = Italic ?? false,
            Off = (format.Off & ~(RunToggles.Bold | RunToggles.Italic)) | (Bold == false ? RunToggles.Bold : 0) | (Italic == false ? RunToggles.Italic : 0),
        };
    }

    /// <summary>
    /// La casilla de un <c>w:fldChar</c> (<c>w:ffData/w:checkBox</c>) o la opción elegida de su lista (<c>w:ddList</c>), que Word no
    /// guarda como texto. Deja el lector tras él.
    /// </summary>
    private (FormCheckBox? Box, string? Chosen) ReadFormField()
    {
        if (_reader.IsEmptyElement)
        {
            _reader.Read();
            return default;
        }

        using var inner = _reader.ReadSubtree();
        var data = XElement.Load(inner);
        var box = data.Descendants(XName.Get("checkBox", WordNames.Main)).FirstOrDefault();
        _reader.Read();
        XElement? Of(string name) => box?.Element(XName.Get(name, WordNames.Main));
        static string? Value(XElement? element) => element?.Attribute(XName.Get("val", WordNames.Main))?.Value;
        if (data.Descendants(XName.Get("ddList", WordNames.Main)).FirstOrDefault() is { } list)
        {
            var chosen = Measures.Integer(Value(list.Element(XName.Get("result", WordNames.Main))) ?? Value(list.Element(XName.Get("default", WordNames.Main)))) ?? 0;
            return (null, Value(list.Elements(XName.Get("listEntry", WordNames.Main)).ElementAtOrDefault((int)Math.Clamp(chosen, 0, int.MaxValue))));
        }

        return box is null ? default : (new FormCheckBox((Of("checked") ?? Of("default")) is { } state && IsOn(Value(state)), Measures.HalfPoints(Value(Of("size")))), null);
    }

    /// <summary>Un <c>w:ruby</c>: la guía, el texto que lleva debajo y la letra de este. Deja el lector tras él.</summary>
    private (Ruby Ruby, string Base, RunFormat Format) ReadRuby()
    {
        var (guide, text) = (new StringBuilder(), new StringBuilder());
        var (guideFormat, format) = (default(RunFormat), default(RunFormat));
        var (raise, alignment, above) = (0d, RubyAlignment.Center, false);
        var depth = _reader.Depth;
        if (_reader.IsEmptyElement)
        {
            _reader.Read();
            return (new Ruby(string.Empty, default, 0), string.Empty, default);
        }

        _reader.Read();
        while (!(_reader.NodeType == XmlNodeType.EndElement && _reader.Depth == depth))
        {
            if (_reader.NodeType != XmlNodeType.Element)
            {
                _reader.Read();
            }
            else if (IsWord("rPr"))
            {
                var own = ReadRunFormat();
                (guideFormat, format) = above ? (own, format) : (guideFormat, own);
            }
            else if (IsWord("t"))
            {
                (above ? guide : text).Append(ConsumeElement());
            }
            else
            {
                above = IsWord("rt") || (above && !IsWord("rubyBase"));
                raise = IsWord("hpsRaise") ? Measures.HalfPoints(WordAttribute("val")) ?? 0 : raise;
                alignment = !IsWord("rubyAlign") ? alignment : WordAttribute("val") switch
                {
                    "left" => RubyAlignment.Left,
                    "right" => RubyAlignment.Right,
                    "distributeLetter" => RubyAlignment.Letters,
                    "distributeSpace" => RubyAlignment.Spaces,
                    _ => RubyAlignment.Center,
                };
                _reader.Read();
            }
        }

        _reader.Read();
        return (new Ruby(guide.ToString(), guideFormat, raise, alignment), text.ToString(), format);
    }
}
