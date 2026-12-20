using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.Rtf;

/// <summary>
/// Lector de RTF de una sola pasada, sin árbol: grupos, palabras de control y texto. Entiende lo que Word, WordPad y
/// Outlook ponen en el portapapeles (párrafos, estilos de título, listas, formato de letra, tablas e imágenes PNG o
/// JPEG) y se salta el resto (encabezados, notas, campos, objetos, formas).
/// </summary>
internal sealed class RtfReader(string rtf)
{
    /// <summary>Qué se hace con el texto del grupo.</summary>
    private enum Destination
    {
        /// <summary>Texto del documento.</summary>
        Text,

        /// <summary>Se ignora.</summary>
        Skip,
        Fonts,
        Colors,
        Styles,
        Picture,
        ListTable,
        ListOverrides,

        /// <summary>Número o viñeta escritos de un elemento de lista (<c>\listtext</c>, <c>\pntext</c>).</summary>
        Marker,

        /// <summary>Numeración de WordPad (<c>\pn</c>): dice si es de viñetas o de números.</summary>
        Numbering,
    }

    /// <summary>Lo que cambia con cada grupo: el destino y el formato de letra.</summary>
    private sealed class State
    {
        public Destination Destination;
        public bool Bold;
        public bool Italic;
        public bool Underline;
        public bool Hidden;
        public int Font = -1;
        public double? Size;
        public int Color;

        /// <summary>Caracteres que sustituyen a un <c>\u</c> para quien no lo entiende (<c>\uc</c>).</summary>
        public int Fallback = 1;

        public State Clone() => (State)MemberwiseClone();
    }

    /// <summary>Celda de la definición de la fila (<c>\cellx</c> y lo que la precede).</summary>
    private sealed class CellDefinition
    {
        public int Right;
        public bool MergeLeft;
        public VerticalMerge Merge;
        public string? Shading;
        public CellAlignment Alignment;
    }

    private readonly string _rtf = rtf;
    private int _at;
    private readonly Stack<State> _states = new();
    private State _state = new();

    /// <summary>Tras <c>\*</c>: si la palabra siguiente es un destino que no se conoce, el grupo entero se ignora.</summary>
    private bool _ignorable;

    /// <summary>Caracteres que aún hay que saltar tras un <c>\u</c>.</summary>
    private int _skip;

    /// <summary>Bytes de <c>\'hh</c> seguidos, que se descodifican juntos (las páginas de códigos de Asia usan dos).</summary>
    private readonly List<byte> _bytes = [];

    private readonly Dictionary<int, (string Name, int CodePage)> _fonts = [];
    private int _defaultFont = -1;
    private int _codePage = 1252;
    private int _fontEntry;
    private readonly StringBuilder _name = new();
    private readonly List<string?> _colors = [];
    private (int Red, int Green, int Blue) _color;
    private readonly Dictionary<int, string?> _styles = [];
    private int _styleEntry;
    private int? _styleOutline;

    // Listas: \listtable define cada lista (si su primer nivel es de números) y \listoverridetable las numera (\ls).
    private readonly Dictionary<int, bool> _listNumbered = [];
    private readonly Dictionary<int, int> _overrides = [];
    private int? _firstLevelFormat;
    private int _overrideList;
    private readonly Dictionary<string, int> _lists = [];
    private ImmutableDictionary<int, ListDefinition> _definitions = ImmutableDictionary<int, ListDefinition>.Empty;
    private readonly StringBuilder _marker = new();

    // Propiedades del párrafo en curso (\pard las reinicia).
    private ParagraphAlignment? _alignment;
    private double? _left;
    private double? _right;
    private double? _first;
    private double? _before;
    private double? _after;
    private int? _lineSpacing;
    private bool _lineMultiple;
    private int _style;
    private int _override;
    private int _level;
    private bool _inTable;
    private bool? _pnNumbered;

    // Imagen en curso.
    private readonly StringBuilder _hex = new();
    private readonly List<byte> _binary = [];
    private string? _pictureType;
    private int _pictureWidth;
    private int _pictureHeight;
    private int _goalWidth;
    private int _goalHeight;
    private int _scaleX = 100;
    private int _scaleY = 100;

    // Tablas.
    private readonly List<CellDefinition> _row = [];
    private CellDefinition _cell = new();
    private bool _borders;
    private readonly List<ImmutableArray<Block>> _rowCells = [];
    private readonly List<(List<CellDefinition> Definitions, List<ImmutableArray<Block>> Cells)> _tableRows = [];
    private List<Block> _cellBlocks = [];

    private readonly List<Block> _body = [];
    private ImmutableArray<Inline>.Builder _inlines = ImmutableArray.CreateBuilder<Inline>();
    private ResourceSet _resources = ResourceSet.Empty;

    public Clipping Read()
    {
        while (_at < _rtf.Length)
        {
            var c = _rtf[_at++];
            switch (c)
            {
                case '{':
                    Flush();
                    _states.Push(_state);
                    _state = _state.Clone();
                    _skip = 0;
                    if (_state.Destination is Destination.Fonts or Destination.Styles)
                    {
                        _name.Clear();
                        (_styleEntry, _styleOutline) = (0, null);
                    }

                    break;
                case '}':
                    Flush();
                    _skip = 0;
                    var closed = _state;
                    _state = _states.TryPop(out var outer) ? outer : new State();
                    if (closed.Destination == Destination.Picture && _state.Destination != Destination.Picture)
                    {
                        EndPicture();
                    }

                    break;
                case '\\':
                    Control();
                    break;
                case '\r' or '\n':
                    break;
                default:
                    if (_skip > 0)
                    {
                        _skip--;
                    }
                    else if (c >= 0x80)
                    {
                        _bytes.Add((byte)c);
                    }
                    else
                    {
                        Flush();
                        Character(c);
                    }

                    break;
            }
        }

        Flush();
        EndParagraph(final: true);
        EndTable();
        var styles = StyleSheet.Empty with { Paragraphs = StyleSheet.Headings, Lists = _definitions };
        return new Clipping([.. _body]) { Styles = styles, Resources = _resources };
    }

    /// <summary>Una palabra o un símbolo de control, tras la barra.</summary>
    private void Control()
    {
        if (_at >= _rtf.Length)
        {
            return;
        }

        var c = _rtf[_at];
        if (!char.IsAsciiLetter(c))
        {
            _at++;
            Symbol(c);
            return;
        }

        var start = _at;
        while (_at < _rtf.Length && char.IsAsciiLetter(_rtf[_at]))
        {
            _at++;
        }

        var word = _rtf[start.._at];
        int? parameter = null;
        var numberStart = _at;
        if (_at < _rtf.Length && (_rtf[_at] == '-' || char.IsAsciiDigit(_rtf[_at])))
        {
            _at++;
            while (_at < _rtf.Length && char.IsAsciiDigit(_rtf[_at]))
            {
                _at++;
            }

            parameter = int.TryParse(_rtf.AsSpan(numberStart, _at - numberStart), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)
                ? value
                : 0;
        }

        if (_at < _rtf.Length && _rtf[_at] == ' ')
        {
            _at++;
        }

        if (word == "bin")
        {
            // Datos binarios: tantos bytes como dice el parámetro, sin interpretar.
            var count = Math.Clamp(parameter ?? 0, 0, _rtf.Length - _at);
            if (_state.Destination == Destination.Picture)
            {
                _binary.AddRange(_rtf.AsSpan(_at, count).ToArray().Select(ch => (byte)ch));
            }

            _at += count;
            return;
        }

        if (word != "u")
        {
            Flush();
        }

        if (_skip > 0 && word != "u")
        {
            _skip--;
            return;
        }

        Word(word, parameter);
    }

    private void Symbol(char c)
    {
        switch (c)
        {
            case '\'':
                if (_at + 2 <= _rtf.Length && byte.TryParse(_rtf.AsSpan(_at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
                {
                    _at += 2;
                    if (_skip > 0)
                    {
                        _skip--;
                    }
                    else
                    {
                        _bytes.Add(value);
                    }
                }

                return;
            case '*':
                _ignorable = true;
                return;
        }

        Flush();
        if (_skip > 0)
        {
            _skip--;
            return;
        }

        switch (c)
        {
            case '\\' or '{' or '}':
                Character(c);
                break;
            case '~':
                Character('\u00A0');
                break;
            case '_':
                Character('\u2011');
                break;
            case '\r' or '\n':
                Word("par", null);
                break;
        }
    }

    private void Word(string word, int? parameter)
    {
        var ignorable = _ignorable;
        _ignorable = false;
        var value = parameter ?? 1;
        if (Destinations(word) is { } destination)
        {
            _state.Destination = _state.Destination == Destination.Skip ? Destination.Skip : destination;
            Begin(destination);
            return;
        }

        if (ignorable)
        {
            _state.Destination = Destination.Skip;
            return;
        }

        switch (_state.Destination)
        {
            case Destination.Fonts:
                if (word == "f")
                {
                    (_fontEntry, _name.Length) = (value, 0);
                }
                else if (word == "fcharset")
                {
                    _fonts[_fontEntry] = (_fonts.GetValueOrDefault(_fontEntry).Name ?? string.Empty, CodePageOf(value));
                }

                return;
            case Destination.Colors:
                switch (word)
                {
                    case "red":
                        _color.Red = value;
                        break;
                    case "green":
                        _color.Green = value;
                        break;
                    case "blue":
                        _color.Blue = value;
                        break;
                }

                return;
            case Destination.Styles:
                if (word == "s")
                {
                    _styleEntry = value;
                }
                else if (word == "outlinelevel")
                {
                    _styleOutline = value;
                }

                return;
            case Destination.Picture:
                Picture(word, value);
                return;
            case Destination.ListTable:
                if (word == "list")
                {
                    _firstLevelFormat = null;
                }
                else if (word is "levelnfc" or "levelnfcn")
                {
                    _firstLevelFormat ??= value;
                }
                else if (word == "listid")
                {
                    _listNumbered[value] = _firstLevelFormat is not (23 or 255);
                }

                return;
            case Destination.ListOverrides:
                if (word == "listid")
                {
                    _overrideList = value;
                }
                else if (word == "ls")
                {
                    _overrides[value] = _overrideList;
                }

                return;
            case Destination.Numbering:
                if (word == "pnlvlblt")
                {
                    _pnNumbered = false;
                }
                else if (word is "pnlvlbody" or "pnlvlcont" or "pnlvl")
                {
                    _pnNumbered ??= true;
                }

                return;
            case Destination.Skip or Destination.Marker:
                return;
        }

        if (!Character(word, value) && !ParagraphWord(word, parameter, value))
        {
            Run(word, parameter, value);
        }
    }

    /// <summary>Palabras que abren un destino: tablas del encabezado, imágenes o partes que no se muestran.</summary>
    private static Destination? Destinations(string word) => word switch
    {
        "fonttbl" => Destination.Fonts,
        "colortbl" => Destination.Colors,
        "stylesheet" => Destination.Styles,
        "pict" => Destination.Picture,
        "listtable" => Destination.ListTable,
        "listoverridetable" => Destination.ListOverrides,
        "listtext" or "pntext" => Destination.Marker,
        "pn" => Destination.Numbering,
        "shppict" or "fldrslt" or "result" => Destination.Text,
        "info" or "header" or "headerl" or "headerr" or "headerf" or "footer" or "footerl" or "footerr" or "footerf"
            or "footnote" or "annotation" or "fldinst" or "nonshppict" or "shp" or "do" or "object" or "objdata"
            or "themedata" or "colorschememapping" or "latentstyles" or "datastore" or "xmlnstbl" or "rsidtbl"
            or "generator" or "pgdsctbl" or "revtbl" or "filetbl" or "xe" or "tc" or "txe" or "bkmkstart" or "bkmkend"
            or "atnid" or "atnauthor" or "atrfstart" or "atrfend" or "mmathPr" or "userprops" or "docvar" or "template"
            or "listpicture" or "nesttableprops" => Destination.Skip,
        _ => null,
    };

    private void Begin(Destination destination)
    {
        switch (destination)
        {
            case Destination.Picture:
                (_pictureType, _pictureWidth, _pictureHeight, _goalWidth, _goalHeight, _scaleX, _scaleY) = (null, 0, 0, 0, 0, 100, 100);
                _hex.Clear();
                _binary.Clear();
                break;
            case Destination.Marker:
                _marker.Clear();
                break;
            case Destination.Numbering:
                _pnNumbered = null;
                break;
        }
    }

    /// <summary>Caracteres especiales y saltos; <c>false</c> si la palabra es otra cosa.</summary>
    private bool Character(string word, int value)
    {
        switch (word)
        {
            case "par" or "sect" or "page":
                EndParagraph(final: false);
                return true;
            case "line":
                Text("\n");
                return true;
            case "tab":
                Text("\t");
                return true;
            case "emdash":
                Text("\u2014");
                return true;
            case "endash":
                Text("\u2013");
                return true;
            case "emspace" or "enspace" or "qmspace":
                Text(" ");
                return true;
            case "lquote":
                Text("\u2018");
                return true;
            case "rquote":
                Text("\u2019");
                return true;
            case "ldblquote":
                Text("\u201C");
                return true;
            case "rdblquote":
                Text("\u201D");
                return true;
            case "bullet":
                Text("\u2022");
                return true;
            case "u":
                Flush();
                Text(((char)(value < 0 ? value + 65536 : value)).ToString());
                _skip = _state.Fallback;
                return true;
            case "uc":
                _state.Fallback = Math.Max(value, 0);
                return true;
            case "cell":
                EndCell();
                return true;
            case "nestcell":
                // Las tablas anidadas quedan como párrafos de la celda de fuera.
                EndParagraph(final: false);
                return true;
            case "row":
                EndRow();
                return true;
            default:
                return false;
        }
    }

    /// <summary>Propiedades de párrafo y de tabla; <c>false</c> si la palabra es otra cosa.</summary>
    private bool ParagraphWord(string word, int? parameter, int value)
    {
        switch (word)
        {
            case "pard":
                (_alignment, _left, _right, _first, _before, _after, _lineSpacing, _lineMultiple) = (null, null, null, null, null, null, null, false);
                (_style, _override, _level, _inTable, _pnNumbered) = (0, 0, 0, false, null);
                return true;
            case "ql":
                _alignment = ParagraphAlignment.Left;
                return true;
            case "qc":
                _alignment = ParagraphAlignment.Center;
                return true;
            case "qr":
                _alignment = ParagraphAlignment.Right;
                return true;
            case "qj" or "qd":
                _alignment = ParagraphAlignment.Justify;
                return true;
            case "li" or "lin":
                _left = value / 20.0;
                return true;
            case "ri" or "rin":
                _right = value / 20.0;
                return true;
            case "fi":
                _first = value / 20.0;
                return true;
            case "sb":
                _before = value / 20.0;
                return true;
            case "sa":
                _after = value / 20.0;
                return true;
            case "sl":
                _lineSpacing = parameter;
                return true;
            case "slmult":
                _lineMultiple = value == 1;
                return true;
            case "s":
                _style = value;
                return true;
            case "ls":
                _override = value;
                return true;
            case "ilvl":
                _level = Math.Clamp(value, 0, 8);
                return true;
            case "intbl":
                _inTable = true;
                return true;
            case "trowd":
                _row.Clear();
                _cell = new CellDefinition();
                return true;
            case "cellx":
                _cell.Right = value;
                _row.Add(_cell);
                _cell = new CellDefinition();
                return true;
            case "clmrg":
                _cell.MergeLeft = true;
                return true;
            case "clvmgf":
                _cell.Merge = VerticalMerge.Restart;
                return true;
            case "clvmrg":
                _cell.Merge = VerticalMerge.Continue;
                return true;
            case "clcbpat":
                _cell.Shading = _colors.ElementAtOrDefault(value);
                return true;
            case "clvertalc":
                _cell.Alignment = CellAlignment.Center;
                return true;
            case "clvertalb":
                _cell.Alignment = CellAlignment.Bottom;
                return true;
            case "clbrdrt" or "clbrdrb" or "clbrdrl" or "clbrdrr" or "trbrdrt" or "trbrdrb" or "trbrdrl" or "trbrdrr" or "trbrdrh" or "trbrdrv":
                _borders = true;
                return true;
            default:
                return false;
        }
    }

    /// <summary>Formato de letra.</summary>
    private void Run(string word, int? parameter, int value)
    {
        var on = parameter is null || parameter != 0;
        switch (word)
        {
            case "plain":
                (_state.Bold, _state.Italic, _state.Underline, _state.Hidden, _state.Font, _state.Size, _state.Color) = (false, false, false, false, -1, null, 0);
                break;
            case "b":
                _state.Bold = on;
                break;
            case "i":
                _state.Italic = on;
                break;
            case "ul" or "uld" or "uldash" or "uldashd" or "uldashdd" or "uldb" or "ulth" or "ulw" or "ulwave" or "ulhwave" or "ululdbwave" or "ulthd" or "ulthdash" or "ulldash" or "ulthldash" or "ulthdashd" or "ulthdashdd":
                _state.Underline = on;
                break;
            case "ulnone":
                _state.Underline = false;
                break;
            case "v":
                _state.Hidden = on;
                break;
            case "f":
                _state.Font = value;
                break;
            case "fs":
                _state.Size = value / 2.0;
                break;
            case "cf":
                _state.Color = value;
                break;
            case "deff":
                _defaultFont = value;
                break;
            case "ansicpg":
                _codePage = value;
                break;
        }
    }

    private void Picture(string word, int value)
    {
        switch (word)
        {
            case "pngblip":
                _pictureType = "image/png";
                break;
            case "jpegblip":
                _pictureType = "image/jpeg";
                break;
            case "picw":
                _pictureWidth = value;
                break;
            case "pich":
                _pictureHeight = value;
                break;
            case "picwgoal":
                _goalWidth = value;
                break;
            case "pichgoal":
                _goalHeight = value;
                break;
            case "picscalex":
                _scaleX = value;
                break;
            case "picscaley":
                _scaleY = value;
                break;
        }
    }

    /// <summary>Un carácter suelto: el texto en su destino.</summary>
    private void Character(char c)
    {
        switch (_state.Destination)
        {
            case Destination.Text:
                Text(c.ToString());
                break;
            case Destination.Picture:
                if (char.IsAsciiHexDigit(c))
                {
                    _hex.Append(c);
                }

                break;
            case Destination.Marker:
                _marker.Append(c);
                break;
            case Destination.Fonts or Destination.Styles:
                if (c == ';')
                {
                    EndEntry();
                }
                else
                {
                    _name.Append(c);
                }

                break;
            case Destination.Colors:
                if (c == ';')
                {
                    _colors.Add(_colors.Count == 0 && _color == default ? null : $"{_color.Red:X2}{_color.Green:X2}{_color.Blue:X2}");
                    _color = default;
                }

                break;
        }
    }

    /// <summary>Fin de una fuente o un estilo de la tabla del encabezado (su nombre termina en <c>;</c>).</summary>
    private void EndEntry()
    {
        var name = _name.ToString().Trim();
        _name.Clear();
        if (_state.Destination == Destination.Fonts)
        {
            _fonts[_fontEntry] = (name, _fonts.TryGetValue(_fontEntry, out var font) ? font.CodePage : 0);
            return;
        }

        // Los títulos se reconocen por su nombre en inglés (el que escribe Word) o por su nivel de esquema.
        var lower = name.ToLowerInvariant();
        _styles[_styleEntry] =
            lower.StartsWith("heading ", StringComparison.Ordinal) && int.TryParse(lower.AsSpan(8), CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 6 ? $"Heading{n}"
            : _styleOutline is >= 0 and <= 5 ? $"Heading{_styleOutline + 1}"
            : lower == "title" ? "Title"
            : lower == "subtitle" ? "Subtitle"
            : null;
    }

    /// <summary>Descodifica los bytes acumulados con la página de códigos de la fuente.</summary>
    private void Flush()
    {
        if (_bytes.Count == 0)
        {
            return;
        }

        var page = _state.Font >= 0 && _fonts.TryGetValue(_state.Font, out var font) && font.CodePage > 0 ? font.CodePage : _codePage;
        var text = TextEncoding(page).GetString([.. _bytes]);
        _bytes.Clear();
        foreach (var c in text)
        {
            Character(c);
        }
    }

    private static Encoding TextEncoding(int page)
    {
        try
        {
            return page == 65001 ? Encoding.UTF8 : CodePagesEncodingProvider.Instance.GetEncoding(page) ?? Encoding.Latin1;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            return Encoding.Latin1;
        }
    }

    /// <summary>Página de códigos de un juego de caracteres de fuente (<c>\fcharset</c>); 0 = la del documento.</summary>
    private static int CodePageOf(int charset) => charset switch
    {
        77 => 10000,
        128 => 932,
        129 => 949,
        134 => 936,
        136 => 950,
        161 => 1253,
        162 => 1254,
        163 => 1258,
        177 => 1255,
        178 => 1256,
        186 => 1257,
        204 => 1251,
        222 => 874,
        238 => 1250,
        _ => 0,
    };

    /// <summary>Texto del documento con el formato de letra en curso; se une al fragmento anterior si es igual.</summary>
    private void Text(string text)
    {
        if (_state.Destination != Destination.Text)
        {
            foreach (var c in text)
            {
                Character(c);
            }

            return;
        }

        if (_state.Hidden)
        {
            return;
        }

        var format = new RunFormat(
            _state.Bold,
            _state.Italic,
            _state.Underline,
            _state.Font >= 0 && _state.Font != _defaultFont && _fonts.TryGetValue(_state.Font, out var font) && font.Name.Length > 0 ? font.Name : null,
            _state.Size,
            _colors.ElementAtOrDefault(_state.Color) is { } color && color != "000000" ? color : null);
        if (_inlines.Count > 0 && _inlines[^1] is TextRun last && last.Format == format)
        {
            _inlines[^1] = last with { Text = last.Text + text };
        }
        else
        {
            _inlines.Add(new TextRun(text, format));
        }
    }

    private void EndPicture()
    {
        if (_pictureType is null)
        {
            return;
        }

        var bytes = _binary.Count > 0 ? [.. _binary] : Convert.FromHexString(_hex.Length % 2 == 0 ? _hex.ToString() : _hex.ToString(0, _hex.Length - 1));
        if (bytes.Length == 0)
        {
            return;
        }

        // El tamaño en que se muestra va en twips (\picwgoal), con su escala; si falta, el de la imagen a 96 ppp.
        var width = _goalWidth > 0 ? Length.FromPoints(_goalWidth / 20.0 * _scaleX / 100) : Length.FromInches(Math.Max(_pictureWidth, 1) / 96.0);
        var height = _goalHeight > 0 ? Length.FromPoints(_goalHeight / 20.0 * _scaleY / 100) : Length.FromInches(Math.Max(_pictureHeight, 1) / 96.0);
        (_resources, var id) = _resources.Add(new Resource(_pictureType, bytes), _pictureType == "image/png" ? "png" : "jpg");
        _inlines.Add(new Image(id, width, height));
        _hex.Clear();
        _binary.Clear();
        _pictureType = null;
    }

    /// <summary>Cierra el párrafo en curso: en la celda abierta si va en una tabla, o en el cuerpo.</summary>
    private void EndParagraph(bool final)
    {
        if (final && _inlines.Count == 0)
        {
            return;
        }

        var format = ParagraphFormat.None;
        if (_before is not null || _after is not null || _left is not null || _right is not null || _first is not null || _lineSpacing is not (null or 0))
        {
            format = new ParagraphFormat(_before, _after, LeftIndent: _left, RightIndent: _right, FirstLineIndent: _first);
            if (_lineSpacing is { } spacing and not 0)
            {
                format = _lineMultiple ? format with { LineSpacing = spacing / 240.0 }
                    : spacing < 0 ? format with { ExactLineHeight = -spacing / 20.0 }
                    : format with { MinimumLineHeight = spacing / 20.0 };
            }
        }

        var paragraph = new Paragraph(_styles.GetValueOrDefault(_style), _inlines.ToImmutable())
        {
            Alignment = _alignment,
            Format = format,
            List = ListItem(),
        };
        _inlines = ImmutableArray.CreateBuilder<Inline>();
        _marker.Clear();

        if (_inTable)
        {
            _cellBlocks.Add(paragraph);
            return;
        }

        EndTable();
        _body.Add(paragraph);
    }

    /// <summary>Elemento de lista del párrafo: por su <c>\ls</c>, por la numeración de WordPad o por su número escrito.</summary>
    private ListItem? ListItem()
    {
        bool numbered;
        string key;
        if (_override > 0)
        {
            numbered = _overrides.TryGetValue(_override, out var list) && _listNumbered.TryGetValue(list, out var known)
                ? known
                : _marker.ToString().Any(char.IsAsciiLetterOrDigit);
            key = $"ls{_override}";
        }
        else if (_pnNumbered is { } pn)
        {
            (numbered, key) = (pn, pn ? "pn#" : "pn*");
        }
        else
        {
            return null;
        }

        if (!_lists.TryGetValue(key, out var id))
        {
            id = _definitions.Count + 1;
            _definitions = _definitions.Add(id, ListDefinition.Default(numbered, -id));
            _lists[key] = id;
        }

        return new ListItem(id, _level);
    }

    private void EndCell()
    {
        // El último párrafo de una celda termina con \cell, no con \par.
        if (_inlines.Count > 0 || _cellBlocks.Count == 0)
        {
            _inTable = true;
            EndParagraph(final: false);
        }

        _rowCells.Add([.. _cellBlocks]);
        _cellBlocks = [];
    }

    private void EndRow()
    {
        if (_rowCells.Count == 0)
        {
            return;
        }

        _tableRows.Add(([.. _row], [.. _rowCells]));
        _rowCells.Clear();
    }

    /// <summary>
    /// Cierra la tabla en curso: la rejilla sale de los bordes derechos de las celdas de todas las filas, y cada celda
    /// ocupa las columnas que caen dentro de la suya.
    /// </summary>
    private void EndTable()
    {
        if (_rowCells.Count > 0)
        {
            EndRow();
        }

        if (_tableRows.Count == 0)
        {
            return;
        }

        var edges = _tableRows.SelectMany(r => r.Definitions.Select(d => d.Right)).Where(r => r > 0).Distinct().Order().ToList();
        if (edges.Count == 0)
        {
            edges = [.. Enumerable.Range(1, _tableRows.Max(r => r.Cells.Count)).Select(i => i * 2160)];
        }

        var grid = edges.Select((edge, i) => Length.FromPoints(Math.Max(edge - (i == 0 ? 0 : edges[i - 1]), 20) / 20.0)).ToImmutableArray();
        var rows = ImmutableArray.CreateBuilder<TableRow>();
        foreach (var (definitions, contents) in _tableRows)
        {
            var cells = new List<TableCell>();
            var column = 0;
            for (var i = 0; i < contents.Count; i++)
            {
                var definition = i < definitions.Count ? definitions[i] : null;
                var end = definition is { Right: > 0 } ? edges.IndexOf(definition.Right) : column;
                var span = Math.Max(end - column + 1, 1);
                column += span;
                if (definition?.MergeLeft == true && cells.Count > 0)
                {
                    cells[^1] = cells[^1] with { GridSpan = cells[^1].GridSpan + span };
                    continue;
                }

                var blocks = contents[i].IsEmpty ? [new Paragraph(null, [])] : contents[i];
                cells.Add(new TableCell(blocks, span, definition?.Merge ?? VerticalMerge.None)
                {
                    Shading = definition?.Shading,
                    VerticalAlignment = definition?.Alignment ?? CellAlignment.Top,
                });
            }

            if (column < grid.Length)
            {
                cells.Add(new TableCell([new Paragraph(null, [])], grid.Length - column));
            }

            rows.Add(new TableRow([.. cells]));
        }

        var line = new Border(BorderStyle.Solid);
        var borders = _borders ? new BorderSet(line, line, line, line, line, line) : default;
        _body.Add(new Table(null, grid, borders, rows.ToImmutable()));
        _tableRows.Clear();
        _borders = false;
    }
}
