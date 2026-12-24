using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.Rtf;

/// <summary>
/// Lector de RTF de una sola pasada, sin árbol: grupos, palabras de control y texto. Entiende lo que Word, WordPad y
/// Outlook ponen en el portapapeles (párrafos, estilos de título, listas, formato de letra, tablas, imágenes y
/// formas) y se salta el resto (encabezados, notas, campos, objetos).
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

        /// <summary>Propiedades de una forma (<c>\shpinst</c>): su caja y sus pares <c>\sp</c>.</summary>
        ShapeProperties,

        /// <summary>Nombre de una propiedad de forma (<c>\sn</c>).</summary>
        ShapeName,

        /// <summary>Valor de una propiedad de forma (<c>\sv</c>).</summary>
        ShapeValue,
    }

    /// <summary>Lo que termina al cerrarse el grupo que lo abrió (no los de dentro): una forma o el texto de una forma.</summary>
    private enum Root
    {
        None,
        Shape,
        ShapeText,
    }

    /// <summary>Lo que cambia con cada grupo: el destino y el formato de letra.</summary>
    private sealed class State
    {
        public Destination Destination;
        public Root Root;
        public bool Bold;
        public bool Italic;
        public bool Underline;
        public bool Strike;
        public bool SmallCaps;
        public bool Caps;
        public bool DoubleStrike;
        public UnderlineKind UnderlineKind;
        public ScriptPosition Script;
        public int Highlight;
        public bool Hidden;
        public int Font = -1;
        public double? Size;
        public int Color;

        /// <summary>Caracteres que sustituyen a un <c>\u</c> para quien no lo entiende (<c>\uc</c>).</summary>
        public int Fallback = 1;

        public State Clone()
        {
            var clone = (State)MemberwiseClone();
            clone.Root = Root.None;
            return clone;
        }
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

    /// <summary>Una tabla en construcción: la definición de su fila en curso, sus celdas y sus filas.</summary>
    private sealed class TableLevel
    {
        public readonly List<CellDefinition> Row = [];
        public CellDefinition Cell = new();
        public bool Borders;
        public readonly List<ImmutableArray<Block>> RowCells = [];
        public readonly List<(List<CellDefinition> Definitions, List<ImmutableArray<Block>> Cells)> Rows = [];
        public List<Block> CellBlocks = [];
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

    /// <summary>Nivel de anidamiento de la tabla del párrafo (<c>\itap</c>): 1 = la de fuera.</summary>
    private int _itap = 1;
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

    /// <summary>Recorte de la imagen, en twips de su tamaño original.</summary>
    private (int Left, int Top, int Right, int Bottom) _crop;

    /// <summary>Tablas abiertas, de la de fuera a la más anidada.</summary>
    private readonly List<TableLevel> _tables = [];

    private List<Block> _body = [];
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
                    else if (closed.Destination == Destination.ShapeValue && _state.Destination != Destination.ShapeValue)
                    {
                        _shape?.Properties[_shapeName.ToString().Trim()] = _shapeValue.ToString().Trim();
                    }

                    if (closed.Root == Root.ShapeText)
                    {
                        EndShapeText();
                    }
                    else if (closed.Root == Root.Shape)
                    {
                        EndShape();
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
        Close(0);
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
        if (word is "shp" or "shpgrp" && (_state.Destination == Destination.Text || (_state.Destination == Destination.ShapeProperties && _shape is { Group: true })))
        {
            // Una forma o un grupo, en el texto o dentro de otro grupo. Su texto (\shptxt) se lee aparte.
            _state.Destination = Destination.ShapeProperties;
            _state.Root = Root.Shape;
            _shape = new ShapeReading { Parent = _shape, Group = word == "shpgrp" };
            return;
        }

        if (word == "shptxt" && _shape is { Outer: null } && _state.Destination == Destination.ShapeProperties)
        {
            _state.Destination = Destination.Text;
            _state.Root = Root.ShapeText;
            BeginShapeText();
            return;
        }

        if (Destinations(word) is { } destination)
        {
            _state.Destination = _state.Destination == Destination.Skip ? Destination.Skip : destination;
            Begin(destination);
            return;
        }

        if (word == "shpinst" && _state.Destination == Destination.ShapeProperties)
        {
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
            case Destination.ShapeProperties when _shape is not null:
                ShapeWord(_shape, word, value);
                return;
            case Destination.ShapeName or Destination.ShapeValue:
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
        "sn" => Destination.ShapeName,
        "sv" => Destination.ShapeValue,
        "shppict" or "fldrslt" or "result" or "nesttableprops" => Destination.Text,
        "info" or "header" or "headerl" or "headerr" or "headerf" or "footer" or "footerl" or "footerr" or "footerf"
            or "footnote" or "annotation" or "fldinst" or "nonshppict" or "shprslt" or "do" or "object" or "objdata"
            or "themedata" or "colorschememapping" or "latentstyles" or "datastore" or "xmlnstbl" or "rsidtbl"
            or "generator" or "pgdsctbl" or "revtbl" or "filetbl" or "xe" or "tc" or "txe" or "bkmkstart" or "bkmkend"
            or "atnid" or "atnauthor" or "atrfstart" or "atrfend" or "mmathPr" or "userprops" or "docvar" or "template"
            or "listpicture" or "nonesttables" => Destination.Skip,
        _ => null,
    };

    private void Begin(Destination destination)
    {
        switch (destination)
        {
            case Destination.Picture:
                (_pictureType, _pictureWidth, _pictureHeight, _goalWidth, _goalHeight, _scaleX, _scaleY) = (null, 0, 0, 0, 0, 100, 100);
                _crop = default;
                _hex.Clear();
                _binary.Clear();
                break;
            case Destination.Marker:
                _marker.Clear();
                break;
            case Destination.ShapeName:
                _shapeName.Clear();
                break;
            case Destination.ShapeValue:
                _shapeValue.Clear();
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
            case "cell" or "nestcell":
                EndCell();
                return true;
            case "row" or "nestrow":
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
                (_style, _override, _level, _inTable, _itap, _pnNumbered) = (0, 0, 0, false, 1, null);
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
            case "itap":
                (_itap, _inTable) = (Math.Max(value, 0), value > 0);
                return true;
            case "trowd":
                Defining.Row.Clear();
                Defining.Cell = new CellDefinition();
                return true;
            case "cellx":
                Defining.Cell.Right = value;
                Defining.Row.Add(Defining.Cell);
                Defining.Cell = new CellDefinition();
                return true;
            case "clmrg":
                Defining.Cell.MergeLeft = true;
                return true;
            case "clvmgf":
                Defining.Cell.Merge = VerticalMerge.Restart;
                return true;
            case "clvmrg":
                Defining.Cell.Merge = VerticalMerge.Continue;
                return true;
            case "clcbpat":
                Defining.Cell.Shading = _colors.ElementAtOrDefault(value);
                return true;
            case "clvertalc":
                Defining.Cell.Alignment = CellAlignment.Center;
                return true;
            case "clvertalb":
                Defining.Cell.Alignment = CellAlignment.Bottom;
                return true;
            case "clbrdrt" or "clbrdrb" or "clbrdrl" or "clbrdrr" or "trbrdrt" or "trbrdrb" or "trbrdrl" or "trbrdrr" or "trbrdrh" or "trbrdrv":
                Defining.Borders = true;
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
                (_state.Strike, _state.Script, _state.Highlight, _state.SmallCaps) = (false, ScriptPosition.Normal, 0, false);
                (_state.Caps, _state.DoubleStrike, _state.UnderlineKind) = (false, false, UnderlineKind.Line);
                break;
            case "b":
                _state.Bold = on;
                break;
            case "i":
                _state.Italic = on;
                break;
            case "ul" or "uld" or "uldash" or "uldashd" or "uldashdd" or "uldb" or "ulth" or "ulw" or "ulwave" or "ulhwave" or "ululdbwave" or "ulthd" or "ulthdash" or "ulldash" or "ulthldash" or "ulthdashd" or "ulthdashdd":
                _state.Underline = on;
                _state.UnderlineKind = word switch
                {
                    "uldb" => UnderlineKind.DoubleLine,
                    "ulth" => UnderlineKind.Thick,
                    "uld" or "ulthd" => UnderlineKind.Dotted,
                    "ulw" => UnderlineKind.Words,
                    "ulwave" or "ulhwave" or "ululdbwave" => UnderlineKind.Wave,
                    "ul" => UnderlineKind.Line,
                    _ => UnderlineKind.Dashed,
                };
                break;
            case "caps":
                _state.Caps = on;
                break;
            case "ulnone":
                _state.Underline = false;
                break;
            case "scaps":
                _state.SmallCaps = on;
                break;
            case "strike":
                _state.Strike = on;
                break;
            case "striked":
                _state.DoubleStrike = on;
                break;
            case "super":
                _state.Script = ScriptPosition.Superscript;
                break;
            case "sub":
                _state.Script = ScriptPosition.Subscript;
                break;
            case "nosupersub":
                _state.Script = ScriptPosition.Normal;
                break;
            case "highlight" or "chcbpat":
                _state.Highlight = value;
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
            case "emfblip":
                _pictureType = "image/x-emf";
                break;
            case "wmetafile":
                _pictureType = "image/x-wmf";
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
            case "piccropl":
                _crop.Left = value;
                break;
            case "piccropt":
                _crop.Top = value;
                break;
            case "piccropr":
                _crop.Right = value;
                break;
            case "piccropb":
                _crop.Bottom = value;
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
            case Destination.ShapeName:
                _shapeName.Append(c);
                break;
            case Destination.ShapeValue:
                _shapeValue.Append(c);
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
            _colors.ElementAtOrDefault(_state.Color) is { } color && color != "000000" ? color : null,
            _state.Strike,
            _state.Highlight > 0 ? _colors.ElementAtOrDefault(_state.Highlight) : null,
            _state.Script,
            _state.SmallCaps,
            _state.Underline ? _state.UnderlineKind : UnderlineKind.Line,
            _state.DoubleStrike,
            _state.Caps);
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
        // El de un metarchivo está en centésimas de milímetro.
        var unit = _pictureType is "image/x-emf" or "image/x-wmf" ? 2540.0 : 96.0;
        var fullWidth = _goalWidth > 0 ? _goalWidth / 20.0 : Math.Max(_pictureWidth, 1) / unit * 72;
        var fullHeight = _goalHeight > 0 ? _goalHeight / 20.0 : Math.Max(_pictureHeight, 1) / unit * 72;
        var crop = new ImageCrop(_crop.Left / 20.0 / fullWidth, _crop.Top / 20.0 / fullHeight, _crop.Right / 20.0 / fullWidth, _crop.Bottom / 20.0 / fullHeight);
        crop = crop.Left + crop.Right < 1 && crop.Top + crop.Bottom < 1 ? crop : default;
        var width = Length.FromPoints(fullWidth * (1 - crop.Left - crop.Right) * _scaleX / 100);
        var height = Length.FromPoints(fullHeight * (1 - crop.Top - crop.Bottom) * _scaleY / 100);
        if (_pictureType == "image/x-wmf")
        {
            bytes = Placeable(bytes, _goalWidth > 0 ? _goalWidth : _pictureWidth * 1440 / 2540, _goalHeight > 0 ? _goalHeight : _pictureHeight * 1440 / 2540);
        }

        (_resources, var id) = _resources.Add(new Resource(_pictureType, bytes), _pictureType switch
        {
            "image/png" => "png",
            "image/x-emf" => "emf",
            "image/x-wmf" => "wmf",
            _ => "jpg",
        });
        var image = new Image(id, width, height, null, crop == default ? null : crop);
        if (_shape is { Outer: null } shape)
        {
            // La imagen de un marco (pib) o la que rellena una forma (fillBlip).
            switch (_shapeName.ToString().Trim())
            {
                case "pib":
                    shape.Picture = image;
                    break;
                case "fillBlip":
                    shape.FillPicture = id;
                    break;
            }
        }
        else
        {
            _inlines.Add(image);
        }

        _hex.Clear();
        _binary.Clear();
        _pictureType = null;
    }

    /// <summary>
    /// Un WMF del RTF no lleva la cabecera «colocable» con su tamaño, que necesitan los archivos .wmf: se le añade con
    /// la caja en twips (1440 por pulgada) y su suma de comprobación.
    /// </summary>
    private static byte[] Placeable(byte[] wmf, int width, int height)
    {
        if (wmf.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xD7, 0xCD, 0xC6, 0x9A]))
        {
            return wmf;
        }

        var result = new byte[22 + wmf.Length];
        wmf.CopyTo(result, 22);
        ReadOnlySpan<ushort> header = [0xCDD7, 0x9AC6, 0, 0, 0, (ushort)Math.Clamp(width, 1, short.MaxValue), (ushort)Math.Clamp(height, 1, short.MaxValue), 1440, 0, 0];
        ushort sum = 0;
        for (var i = 0; i < header.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(i * 2), header[i]);
            sum ^= header[i];
        }

        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(20), sum);
        return result;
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

        var depth = Depth;
        Close(depth);
        (depth == 0 ? _body : Level(depth).CellBlocks).Add(paragraph);
    }

    /// <summary>Nivel de tabla del párrafo en curso; 0 fuera de las tablas.</summary>
    private int Depth => _inTable ? Math.Max(_itap, 1) : 0;

    /// <summary>Tabla cuya fila se define ahora (<c>\trowd</c>, <c>\cellx</c>): la del párrafo, o la de fuera entre párrafos.</summary>
    private TableLevel Defining => Level(Math.Max(Depth, 1));

    /// <summary>La tabla del nivel <paramref name="depth"/>; abre las que falten.</summary>
    private TableLevel Level(int depth)
    {
        while (_tables.Count < depth)
        {
            _tables.Add(new TableLevel());
        }

        return _tables[depth - 1];
    }

    /// <summary>Cierra las tablas más anidadas que <paramref name="depth"/>: cada una entra en la celda que la contiene.</summary>
    private void Close(int depth)
    {
        while (_tables.Count > depth)
        {
            var level = _tables[^1];
            _tables.RemoveAt(_tables.Count - 1);
            if (Build(level) is { } table)
            {
                (_tables.Count == 0 ? _body : _tables[^1].CellBlocks).Add(table);
            }
        }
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

    /// <summary>Fin de una celda (<c>\cell</c> o, en una tabla anidada, <c>\nestcell</c>).</summary>
    private void EndCell()
    {
        _inTable = true;
        var depth = Depth;
        Close(depth);
        var level = Level(depth);

        // El último párrafo de una celda termina con \cell, no con \par; una celda acaba siempre en un párrafo.
        if (_inlines.Count > 0 || level.CellBlocks.Count == 0 || level.CellBlocks[^1] is Table)
        {
            EndParagraph(final: false);
        }

        level.RowCells.Add([.. level.CellBlocks]);
        level.CellBlocks = [];
    }

    /// <summary>Fin de una fila (<c>\row</c> o <c>\nestrow</c>), con la definición de fila en curso.</summary>
    private void EndRow()
    {
        var depth = Math.Max(Depth, 1);
        Close(depth);
        var level = Level(depth);
        if (level.RowCells.Count == 0)
        {
            return;
        }

        level.Rows.Add(([.. level.Row], [.. level.RowCells]));
        level.RowCells.Clear();
    }

    /// <summary>
    /// La tabla de un nivel: la rejilla sale de los bordes derechos de las celdas de todas las filas, y cada celda
    /// ocupa las columnas que caen dentro de la suya. <c>null</c> si no tiene filas.
    /// </summary>
    private static Table? Build(TableLevel level)
    {
        if (level.RowCells.Count > 0)
        {
            level.Rows.Add(([.. level.Row], [.. level.RowCells]));
            level.RowCells.Clear();
        }

        if (level.Rows.Count == 0)
        {
            return null;
        }

        var edges = level.Rows.SelectMany(r => r.Definitions.Select(d => d.Right)).Where(r => r > 0).Distinct().Order().ToList();
        if (edges.Count == 0)
        {
            edges = [.. Enumerable.Range(1, level.Rows.Max(r => r.Cells.Count)).Select(i => i * 2160)];
        }

        var grid = edges.Select((edge, i) => Length.FromPoints(Math.Max(edge - (i == 0 ? 0 : edges[i - 1]), 20) / 20.0)).ToImmutableArray();
        var rows = ImmutableArray.CreateBuilder<TableRow>();
        foreach (var (definitions, contents) in level.Rows)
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
        var borders = level.Borders ? new BorderSet(line, line, line, line, line, line) : default;
        return new Table(null, grid, borders, rows.ToImmutable());
    }

    /// <summary>Forma en lectura (<c>\shp</c>): su caja en twips, sus marcos, su ajuste y sus propiedades.</summary>
    private sealed class ShapeReading
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
        public AnchorFrame Horizontal = AnchorFrame.Column;
        public AnchorFrame Vertical = AnchorFrame.Paragraph;
        public int Wrap = 3;
        public bool Behind;
        public ImmutableArray<Block> Blocks = [];
        public Image? Picture;

        /// <summary>Recurso con la imagen que la rellena.</summary>
        public string? FillPicture;

        /// <summary>El grupo, o la forma en cuyo texto va; <c>null</c> en el texto del documento.</summary>
        public ShapeReading? Parent;

        /// <summary>Es un grupo (<c>\shpgrp</c>): sus formas van en <see cref="Children"/>.</summary>
        public bool Group;
        public readonly List<Shape> Children = [];
        public readonly Dictionary<string, string> Properties = [];

        public string? Property(string name) => Properties.GetValueOrDefault(name);

        public int? Number(string name) =>
            int.TryParse(Property(name), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number : null;

        public bool Flag(string name, bool fallback) => Number(name) is { } number ? number != 0 : fallback;

        /// <summary>Va directamente en un grupo, no en el texto de otra forma.</summary>
        public bool Grouped => Parent is { Group: true };

        /// <summary>Un número con 16 bits de fracción: ángulos, posiciones y recortes.</summary>
        public double Fixed(string name) => (Number(name) ?? 0) / 65536.0;

        /// <summary>Giro en grados en el sentido del reloj, en [0, 360).</summary>
        public double Rotation => ((Fixed("rotation") % 360) + 360) % 360;

        /// <summary>
        /// Su caja en puntos, sin girar. La de una forma girada cerca de 90° o 270° se guarda tumbada: con el ancho y el
        /// alto cambiados alrededor de su centro.
        /// </summary>
        public (double X, double Y, double Width, double Height) Box()
        {
            var (x, y, width, height) = Stored();
            return Rotation % 180 is >= 45 and < 135 ? (x + ((width - height) / 2), y + ((height - width) / 2), height, width) : (x, y, width, height);
        }

        /// <summary>
        /// Su caja en puntos, como está guardada. La de una forma de un grupo va en las coordenadas del grupo (<c>relLeft</c>... dentro de
        /// <c>groupLeft</c>...), que aquí se llevan a su tamaño real.
        /// </summary>
        private (double X, double Y, double Width, double Height) Stored()
        {
            if (!Grouped)
            {
                return (Left / 20.0, Top / 20.0, Math.Max(Right - Left, 0) / 20.0, Math.Max(Bottom - Top, 0) / 20.0);
            }

            var (_, _, width, height) = Parent!.Box();
            double At(string name) => Number(name) ?? 0;
            var (left, top) = (Parent.Number("groupLeft") ?? 0, Parent.Number("groupTop") ?? 0);
            var scaleX = width / Math.Max((Parent.Number("groupRight") ?? 21600) - (double)left, 1);
            var scaleY = height / Math.Max((Parent.Number("groupBottom") ?? 21600) - (double)top, 1);
            return ((At("relLeft") - left) * scaleX, (At("relTop") - top) * scaleY,
                Math.Max(At("relRight") - At("relLeft"), 0) * scaleX, Math.Max(At("relBottom") - At("relTop"), 0) * scaleY);
        }

        /// <summary>Lo que había fuera del texto de la forma: cuerpo, tablas, párrafo en curso y sus propiedades.</summary>
        public (List<Block> Body, List<TableLevel> Tables, ImmutableArray<Inline>.Builder Inlines,
            (ParagraphAlignment?, double?, double?, double?, double?, double?, int?, bool) Format,
            (int, int, int, bool, int, bool?) List)? Outer;
    }

    private ShapeReading? _shape;
    private readonly StringBuilder _shapeName = new();
    private readonly StringBuilder _shapeValue = new();
    private int _shapes;

    private static void ShapeWord(ShapeReading shape, string word, int value)
    {
        switch (word)
        {
            case "shpleft":
                shape.Left = value;
                break;
            case "shptop":
                shape.Top = value;
                break;
            case "shpright":
                shape.Right = value;
                break;
            case "shpbottom":
                shape.Bottom = value;
                break;
            case "shpbxpage":
                shape.Horizontal = AnchorFrame.Page;
                break;
            case "shpbxmargin":
                shape.Horizontal = AnchorFrame.Margin;
                break;
            case "shpbxcolumn":
                shape.Horizontal = AnchorFrame.Column;
                break;
            case "shpbypage":
                shape.Vertical = AnchorFrame.Page;
                break;
            case "shpbymargin":
                shape.Vertical = AnchorFrame.Margin;
                break;
            case "shpbypara":
                shape.Vertical = AnchorFrame.Paragraph;
                break;
            case "shpwr":
                shape.Wrap = value;
                break;
            case "shpfblwtxt":
                shape.Behind = value != 0;
                break;
        }
    }

    /// <summary>El texto de una forma se lee como un documento aparte: se guarda lo de fuera hasta que termina.</summary>
    private void BeginShapeText()
    {
        _shape!.Outer = (_body, _tables.ToList(), _inlines, (_alignment, _left, _right, _first, _before, _after, _lineSpacing, _lineMultiple),
            (_style, _override, _level, _inTable, _itap, _pnNumbered));
        _body = [];
        _tables.Clear();
        _inlines = ImmutableArray.CreateBuilder<Inline>();
    }

    private void EndShapeText()
    {
        if (_shape?.Outer is not { } outer)
        {
            return;
        }

        var (body, tables, inlines, format, list) = outer;

        EndParagraph(final: true);
        Close(0);
        _shape.Blocks = [.. _body];
        _shape.Outer = null;
        (_body, _inlines) = (body, inlines);
        _tables.Clear();
        _tables.AddRange(tables);
        (_alignment, _left, _right, _first, _before, _after, _lineSpacing, _lineMultiple) = format;
        (_style, _override, _level, _inTable, _itap, _pnNumbered) = list;
    }

    /// <summary>
    /// Termina una forma: una imagen flotante si es un marco de imagen, o una forma (cuadro de texto, rectángulo,
    /// elipse, flecha, línea...) con su relleno, su línea y su texto, flotando donde dice su caja.
    /// </summary>
    private void EndShape()
    {
        if (_shape is not { } shape)
        {
            return;
        }

        _shape = shape.Parent;
        var (left, top, w, h) = shape.Box();
        var (x, y, width, height) = (Length.FromPoints(left), Length.FromPoints(top), Length.FromPoints(w), Length.FromPoints(h));
        if (shape.Grouped)
        {
            var child = shape.Picture is { } own ? new Shape(width, height, []) { Picture = own.ResourceId, Crop = Cropped(shape), Line = null, Rotation = shape.Rotation } : Drawn(shape, width, height);
            if (child is not null)
            {
                shape.Parent!.Children.Add(child with { X = x, Y = y });
            }

            return;
        }

        var placement = Placement(shape, x, y);
        if (shape.Picture is { } picture)
        {
            width = width.Emu > 0 ? width : picture.Width;
            height = height.Emu > 0 ? height : picture.Height;
            _inlines.Add(shape.Rotation == 0
                ? picture with { Width = width, Height = height, Crop = Cropped(shape), Floating = placement }
                : new PreservedInline("r:drawing", string.Empty) { Shape = new Shape(width, height, []) { Picture = picture.ResourceId, Crop = Cropped(shape), Line = null, Rotation = shape.Rotation, Floating = placement } });
        }
        else if (Drawn(shape, width, height) is { } drawn)
        {
            _inlines.Add(new PreservedInline("r:drawing", string.Empty) { Shape = drawn with { Floating = placement } });
        }
    }

    /// <summary>Recorte de la imagen de un marco; <c>null</c> si se ve entera.</summary>
    private static ImageCrop? Cropped(ShapeReading shape)
    {
        var crop = new ImageCrop(shape.Fixed("cropFromLeft"), shape.Fixed("cropFromTop"), shape.Fixed("cropFromRight"), shape.Fixed("cropFromBottom"));
        return crop == default ? null : crop;
    }

    /// <summary>Dónde flota una forma: sus marcos, su desplazamiento o alineación en cada uno y su ajuste del texto.</summary>
    private FloatingPlacement Placement(ShapeReading shape, Length x, Length y)
    {
        var behind = shape.Behind || shape.Flag("fBehindDocument", false);
        var wrap = shape.Wrap switch
        {
            1 => TextWrap.TopAndBottom,
            2 => TextWrap.Square,
            4 => TextWrap.Tight,
            5 => TextWrap.Through,
            _ => behind ? TextWrap.BehindText : TextWrap.InFrontOfText,
        };
        var horizontal = shape.Number("posrelh") switch
        {
            0 => AnchorFrame.Margin,
            1 => AnchorFrame.Page,
            2 => AnchorFrame.Column,
            3 => AnchorFrame.Character,
            _ => shape.Horizontal,
        };
        var vertical = shape.Number("posrelv") switch
        {
            0 => AnchorFrame.Margin,
            1 => AnchorFrame.Page,
            2 => AnchorFrame.Paragraph,
            3 => AnchorFrame.Line,
            _ => shape.Vertical,
        };
        static PositionAlignment Aligned(int? value) => value switch
        {
            1 => PositionAlignment.Start,
            2 => PositionAlignment.Center,
            3 => PositionAlignment.End,
            4 => PositionAlignment.Inside,
            5 => PositionAlignment.Outside,
            _ => PositionAlignment.None,
        };
        var (alignX, alignY) = (Aligned(shape.Number("posh")), Aligned(shape.Number("posv")));
        return new FloatingPlacement(horizontal, alignX == PositionAlignment.None ? x : null, alignX, vertical, alignY == PositionAlignment.None ? y : null, alignY, wrap)
        {
            Order = 251659264 + ++_shapes,
        };
    }

    /// <summary>La forma leída, sin colocar: un grupo con las suyas (<c>null</c> si quedó vacío) o una forma suelta.</summary>
    private static Shape? Drawn(ShapeReading shape, Length width, Length height)
    {
        if (shape.Group)
        {
            return shape.Children.Count == 0 ? null : new Shape(width, height, []) { Children = [.. shape.Children], Line = null, Rotation = shape.Rotation };
        }

        int? Number(string name) => shape.Number(name);
        bool Flag(string name, bool fallback) => shape.Flag(name, fallback);
        var geometry = Number("shapeType") switch
        {
            2 => ShapeGeometry.RoundedRectangle,
            3 => ShapeGeometry.Ellipse,
            4 => ShapeGeometry.Diamond,
            5 => ShapeGeometry.Triangle,
            6 => ShapeGeometry.RightTriangle,
            13 => ShapeGeometry.RightArrow,
            66 => ShapeGeometry.LeftArrow,
            67 => ShapeGeometry.DownArrow,
            68 => ShapeGeometry.UpArrow,
            20 or 32 => ShapeGeometry.Line,
            _ => ShapeGeometry.Rectangle,
        };
        var paths = RtfShapes.Paths(shape.Property);
        var line = geometry == ShapeGeometry.Line && paths.IsEmpty;
        string Color(string name, string fallback) => Number(name) is { } bgr ? RtfShapes.Color(bgr) : fallback;
        var filled = !line && Flag("fFilled", true);
        var picture = filled && Number("fillType") is 2 or 3 ? shape.FillPicture : null;
        var gradient = filled ? RtfShapes.Gradient(shape.Property) : null;
        Length Inset(string name, double inches) => Number(name) is { } emu ? new Length(emu) : Length.FromInches(inches);
        return new Shape(width, height, shape.Blocks)
        {
            Geometry = geometry,
            Paths = paths,
            Rotation = shape.Rotation,
            Fill = !filled || picture is not null ? null : gradient?.Stops[0].Color ?? Color("fillColor", "FFFFFF"),
            Gradient = gradient,
            FillPicture = picture,
            FillTiled = picture is not null && Number("fillType") == 2,
            Line = Flag("fLine", true) ? Color("lineColor", "000000") : null,
            LineWidth = Number("lineWidth") is { } emu ? emu / 12700.0 : 0.75,
            HeadArrow = Number("lineStartArrowhead") is > 0,
            TailArrow = Number("lineEndArrowhead") is > 0,
            FlipHorizontal = Flag("fFlipH", false),
            FlipVertical = Flag("fFlipV", false),
            TextAnchor = Number("anchorText") switch
            {
                1 or 4 => ShapeTextAnchor.Center,
                2 or 5 => ShapeTextAnchor.Bottom,
                _ => ShapeTextAnchor.Top,
            },
            PaddingLeft = Inset("dxTextLeft", 0.1),
            PaddingTop = Inset("dyTextTop", 0.05),
            PaddingRight = Inset("dxTextRight", 0.1),
            PaddingBottom = Inset("dyTextBottom", 0.05),
        };
    }
}
