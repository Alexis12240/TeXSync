using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Media;

namespace TeXSync.Rendering.PostScript;

/// <summary>Fuentes y texto: las estándar se dibujan con las del sistema y las de tipo 3 ejecutando sus procedimientos.</summary>
internal sealed partial class PsMachine
{
    /// <summary>Cuerpo al que se compone el texto antes de llevarlo a su tamaño: así no le afecta el ajuste de las letras pequeñas.</summary>
    private const double Em = 100;

    private (double X, double Y)? _charWidth;

    private PsDict Font => _g.Font ?? FindFont(new PsName("Helvetica", false)) as PsDict ?? throw new PsError("invalidfont");

    private object FindFont(object key)
    {
        if (_fonts.TryGet(key, out var found))
        {
            return found;
        }

        var name = key switch
        {
            PsName n => n.Text,
            PsString s => s.Text,
            _ => "Helvetica",
        };
        var font = new PsDict(20);
        font.Put("FontName", new PsName(name, false));
        font.Put("FontType", 1);
        font.Put("FontMatrix", NewMatrix(Matrix.CreateScale(0.001, 0.001)));
        font.Put("FontBBox", new PsArray([0, -250, 1000, 900]));
        font.Put("Encoding", PsFonts.IsSymbol(name) ? PsFonts.SymbolEncoding() : PsFonts.StandardEncoding());
        font.Put("PaintType", 0);
        font.Put("CharStrings", new PsDict());
        font.Put("Private", new PsDict());
        font.Put("FontInfo", new PsDict());
        font.Put("FID", new PsFontId());
        _fonts.Put(key, font);
        return font;
    }

    private static PsDict Scaled(PsDict font, Matrix by)
    {
        var copy = new PsDict(font.Count + 2);
        foreach (var (key, value) in font.Entries)
        {
            copy.Put(key, value);
        }

        var matrix = font.Find("FontMatrix") is PsArray m ? ToMatrix(m) : Matrix.CreateScale(0.001, 0.001);
        copy.Put("FontMatrix", NewMatrix(matrix * by));
        copy.Put("FID", new PsFontId());
        return copy;
    }

    private static Matrix FontMatrix(PsDict font) => font.Find("FontMatrix") is PsArray m ? ToMatrix(m) : Matrix.CreateScale(0.001, 0.001);

    private static Matrix Linear(Matrix m) => new(m.M11, m.M12, m.M21, m.M22, 0, 0);

    /// <summary>El texto en Unicode de unos códigos según la codificación de la fuente.</summary>
    private static string Characters(PsDict font, ReadOnlySpan<byte> codes)
    {
        var encoding = font.Find("Encoding") as PsArray;
        var text = new StringBuilder(codes.Length);
        foreach (var code in codes)
        {
            var name = encoding is { Length: 256 } && encoding[code] is PsName n ? n.Text : null;
            text.Append(name is null ? (char)code : PsFonts.Character(name) ?? (name == ".notdef" ? ' ' : '?'));
        }

        return text.ToString();
    }

    private static bool IsType3(PsDict font) => font.Find("FontType") is 3 && (font.Find("BuildGlyph") is not null || font.Find("BuildChar") is not null);

    private FormattedText Layout(PsDict font, string text) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, PsFonts.Typeface(font.Find("FontName") is PsName n ? n.Text : string.Empty), Em, Brush);

    /// <summary>Dibuja unos códigos en el punto actual y lo avanza. <paramref name="after"/> recibe cada código y su avance para ashow, kshow...</summary>
    private void Show(ReadOnlySpan<byte> codes, Action<int, int>? between = null, Func<int, Point>? extra = null)
    {
        var font = Font;
        if (IsType3(font) || between is not null || extra is not null)
        {
            for (var i = 0; i < codes.Length; i++)
            {
                if (IsType3(font))
                {
                    Type3(font, codes[i]);
                }
                else
                {
                    Run(font, codes.Slice(i, 1));
                }

                if (extra?.Invoke(codes[i]) is { } add)
                {
                    _g.Current = CurrentPoint + Delta(_g.Ctm, add.X, add.Y);
                }

                if (between is not null && i + 1 < codes.Length)
                {
                    between(codes[i], codes[i + 1]);
                }
            }

            return;
        }

        Run(font, codes);
    }

    /// <summary>Un trozo de texto en una fuente del sistema.</summary>
    private void Run(PsDict font, ReadOnlySpan<byte> codes)
    {
        var origin = CurrentPoint;
        var text = Characters(font, codes);
        var layout = Layout(font, text);
        var glyph = Linear(FontMatrix(font)) * Linear(_g.Ctm);

        // De la caja del texto (y hacia abajo, línea base en Baseline) al espacio del glifo (1000 por cuerpo, y hacia arriba).
        var local = new Matrix(1000 / Em, 0, 0, -1000 / Em, 0, layout.Baseline * 1000 / Em);
        var place = local * glyph * Matrix.CreateTranslation(origin.X, origin.Y);
        if (!string.IsNullOrWhiteSpace(text))
        {
            Paint(c =>
            {
                using (c.PushTransform(place))
                {
                    c.DrawText(layout, default);
                }
            });
        }

        _g.Current = origin + Delta(glyph, layout.WidthIncludingTrailingWhitespace * 1000 / Em, 0);
    }

    /// <summary>Un carácter de una fuente de tipo 3: lo dibuja su propio procedimiento.</summary>
    private void Type3(PsDict font, int code)
    {
        var origin = CurrentPoint;
        var glyph = FontMatrix(font) * Linear(_g.Ctm);
        GSave();
        _g.Ctm = glyph * Matrix.CreateTranslation(origin.X, origin.Y);
        NewPath();
        _charWidth = null;
        var dictionaries = _dictionaries.Count;
        try
        {
            Push(font);
            if (font.Find("BuildGlyph") is { } build)
            {
                Push(font.Find("Encoding") is PsArray { Length: 256 } encoding ? encoding[code] : new PsName(".notdef", false));
                Exec(build);
            }
            else
            {
                Push(code);
                Exec(font.Find("BuildChar")!);
            }
        }
        finally
        {
            if (_dictionaries.Count > dictionaries)
            {
                _dictionaries.RemoveRange(dictionaries, _dictionaries.Count - dictionaries);
            }

            GRestore();
        }

        var (wx, wy) = _charWidth ?? (0, 0);
        _g.Current = origin + Delta(glyph, wx, wy);
    }

    /// <summary>El avance de unos códigos en coordenadas de usuario.</summary>
    private Point Width(ReadOnlySpan<byte> codes)
    {
        var font = Font;
        if (IsType3(font))
        {
            // Se dibujan sin contexto para medirlos.
            var (context, current, painted) = (_context, _g.Current, _painted);
            _context = null;
            GSave();
            _g.Ctm = Matrix.Identity;
            _g.Current = default(Point);
            Show(codes);
            var end = _g.Current ?? default;
            GRestore();
            (_context, _g.Current, _painted) = (context, current, painted);
            return end;
        }

        var layout = Layout(font, Characters(font, codes));
        return Delta(FontMatrix(font), layout.WidthIncludingTrailingWhitespace * 1000 / Em, 0);
    }

    private void TextOperators()
    {
        _system.Put("StandardEncoding", PsFonts.StandardEncoding());
        _system.Put("ISOLatin1Encoding", PsFonts.IsoLatin1Encoding());
        Define("findfont", m => m.Push(m.FindFont(m.Pop())));
        Define("scalefont", m =>
        {
            var size = m.Real();
            m.Push(Scaled(m.Pop<PsDict>(), Matrix.CreateScale(size, size)));
        });
        Define("makefont", m =>
        {
            var matrix = ToMatrix(m.Pop<PsArray>());
            m.Push(Scaled(m.Pop<PsDict>(), matrix));
        });
        Define("setfont", m => m._g.Font = m.Pop<PsDict>());
        Define("currentfont", m => m.Push(m.Font));
        Define("rootfont", m => m.Push(m.Font));
        Define("selectfont", m =>
        {
            var size = m.Pop();
            var font = (PsDict)m.FindFont(m.Pop());
            m._g.Font = Scaled(font, size is PsArray matrix ? ToMatrix(matrix) : Matrix.CreateScale(ToReal(size), ToReal(size)));
        });
        Define("definefont", m =>
        {
            var font = m.Pop<PsDict>();
            var key = m.Pop();
            if (!font.Contains(new PsName("FID", false)))
            {
                font.Put("FID", new PsFontId());
            }

            m._fonts.Put(key, font);
            m.Push(font);
        });
        Define("undefinefont", m => m._fonts.Remove(m.Pop()));
        Define("show", m => m.Show(m.Pop<PsString>().Span));
        Define("glyphshow", m =>
        {
            var name = m.Pop<PsName>().Text;
            var font = m.Font;
            var code = font.Find("Encoding") is PsArray { Length: 256 } encoding
                ? Enumerable.Range(0, 256).FirstOrDefault(i => encoding[i] is PsName n && n.Text == name, -1)
                : -1;
            if (code >= 0)
            {
                m.Show([(byte)code]);
            }
            else if (!IsType3(font) && PsFonts.Character(name) is { } c)
            {
                var origin = m.CurrentPoint;
                var layout = m.Layout(font, c.ToString());
                var glyph = Linear(FontMatrix(font)) * Linear(m._g.Ctm);
                var place = new Matrix(1000 / Em, 0, 0, -1000 / Em, 0, layout.Baseline * 1000 / Em) * glyph * Matrix.CreateTranslation(origin.X, origin.Y);
                m.Paint(context =>
                {
                    using (context.PushTransform(place))
                    {
                        context.DrawText(layout, default);
                    }
                });
                m._g.Current = origin + Delta(glyph, layout.WidthIncludingTrailingWhitespace * 1000 / Em, 0);
            }
        });
        Define("ashow", m =>
        {
            var text = m.Pop<PsString>();
            var ay = m.Real();
            var ax = m.Real();
            m.Show(text.Span, extra: _ => new Point(ax, ay));
        });
        Define("widthshow", m =>
        {
            var text = m.Pop<PsString>();
            var code = m.Int();
            var cy = m.Real();
            var cx = m.Real();
            m.Show(text.Span, extra: c => c == code ? new Point(cx, cy) : default);
        });
        Define("awidthshow", m =>
        {
            var text = m.Pop<PsString>();
            var ay = m.Real();
            var ax = m.Real();
            var code = m.Int();
            var cy = m.Real();
            var cx = m.Real();
            m.Show(text.Span, extra: c => new Point(ax + (c == code ? cx : 0), ay + (c == code ? cy : 0)));
        });
        Define("kshow", m =>
        {
            var text = m.Pop<PsString>();
            var procedure = m.Pop<PsArray>();
            m.Show(text.Span, between: (a, b) =>
            {
                m.Push(a);
                m.Push(b);
                m.Exec(procedure);
            });
        });
        Define("cshow", m =>
        {
            var text = m.Pop<PsString>();
            var procedure = m.Pop<PsArray>();
            foreach (var code in text.Span.ToArray())
            {
                var width = m.Width([code]);
                m.Push(code);
                m.Push(width.X);
                m.Push(width.Y);
                m.Exec(procedure);
            }
        });
        foreach (var (name, x, y) in new[] { ("xshow", true, false), ("yshow", false, true), ("xyshow", true, true) })
        {
            Define(name, m =>
            {
                var positions = m.Pop() switch
                {
                    PsArray array => array.All().Select(ToReal).ToArray(),
                    PsString => [],
                    _ => throw new PsError("typecheck"),
                };
                var text = m.Pop<PsString>().Span.ToArray();
                var step = x && y ? 2 : 1;
                for (var i = 0; i < text.Length; i++)
                {
                    var origin = m.CurrentPoint;
                    m.Show(text.AsSpan(i, 1));
                    var at = i * step;
                    var dx = x && at < positions.Length ? positions[at] : 0;
                    var dy = y && at + (x ? 1 : 0) < positions.Length ? positions[at + (x ? 1 : 0)] : 0;
                    m._g.Current = origin + Delta(m._g.Ctm, dx, dy);
                }
            });
        }

        Define("stringwidth", m =>
        {
            var width = m.Width(m.Pop<PsString>().Span);
            m.Push(width.X);
            m.Push(width.Y);
        });
        Define("charpath", m =>
        {
            m.Pop();
            var text = m.Pop<PsString>();
            var width = m.Width(text.Span);
            m._g.Current = m.CurrentPoint + Delta(m._g.Ctm, width.X, width.Y);
        });
        Define("setcharwidth", m =>
        {
            var wy = m.Real();
            m._charWidth = (m.Real(), wy);
        });
        Define("setcachedevice", m =>
        {
            var v = m.Numbers(6);
            m._charWidth = (v[0], v[1]);
        });
        Define("setcachedevice2", m =>
        {
            var v = m.Numbers(10);
            m._charWidth = (v[0], v[1]);
        });
    }
}
