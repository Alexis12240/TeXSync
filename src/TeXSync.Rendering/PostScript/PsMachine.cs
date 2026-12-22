using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;

namespace TeXSync.Rendering.PostScript;

/// <summary>
/// Intérprete propio de PostScript, lo justo para dibujar las figuras EPS de LaTeX (ADR-0032): el lenguaje, trazos, recortes,
/// texto con las fuentes estándar en las del sistema, fuentes de tipo 3 e imágenes. No lee ni escribe archivos ni sale a la red,
/// y se detiene tras un número máximo de operaciones.
/// </summary>
internal sealed partial class PsMachine
{
    private const int MaxOperations = 40_000_000;
    private const int MaxStack = 500_000;
    private const int MaxDepth = 300;

    private readonly List<object> _stack = [];
    private readonly List<PsDict> _dictionaries = [];
    private readonly PsDict _system = new();
    private readonly PsDict _user = new();
    private readonly PsDict _fonts = new();
    private readonly Random _random = new(1);
    private PsSource? _current;
    private string _last = string.Empty;
    private int _operations;
    private int _depth;

    private PsMachine()
    {
        Core();
        GraphicsOperators();
        TextOperators();
        ImageOperators();
        _system.Put("systemdict", _system);
        _system.Put("userdict", _user);
        _system.Put("globaldict", _user);
        _system.Put("FontDirectory", _fonts);
        _system.Put("SharedFontDirectory", _fonts);
        _system.Put("statusdict", new PsDict());
        _system.Put("errordict", new PsDict());
        _system.Put("$error", new PsDict());
        _dictionaries.Add(_system);
        _dictionaries.Add(_user);
    }

    /// <summary>
    /// Ejecuta el programa entre <paramref name="start"/> y <paramref name="end"/> y devuelve lo que dibujó dentro de
    /// <paramref name="box"/>, o <c>null</c> si no dibujó nada. Un error detiene el programa, pero se queda lo ya dibujado.
    /// </summary>
    /// <summary>Por qué se detuvo el último programa de este hilo, para las pruebas.</summary>
    [ThreadStatic]
    internal static string? LastError;

    public static RenderTargetBitmap? Draw(byte[] program, int start, int end, Rect box, PixelSize pixels)
    {
        LastError = null;
        var machine = new PsMachine();
        var bitmap = new RenderTargetBitmap(pixels);
        try
        {
            var (sx, sy) = (pixels.Width / box.Width, pixels.Height / box.Height);
            machine._device = Matrix.CreateTranslation(-box.X, -box.Y) * Matrix.CreateScale(sx, -sy) * Matrix.CreateTranslation(0, pixels.Height);
            machine._page = new Rect(0, 0, pixels.Width, pixels.Height);
            machine._g.Ctm = machine._device;
            using (var context = bitmap.CreateDrawingContext())
            using (context.PushTextOptions(Pictures.SmoothText))
            {
                machine._context = context;
                try
                {
                    machine.Run(new PsSource(program, start, end));
                }
                catch (Exception exception) when (exception is PsError or PsExit or InvalidCastException or ArgumentException or OverflowException
                    or IndexOutOfRangeException or InvalidOperationException or InsufficientExecutionStackException)
                {
                    // Lo dibujado hasta el error se queda, como en una impresora.
                    LastError = exception is PsError error ? error.Kind + " en " + machine._last : exception.GetType().Name + " en " + machine._last;
                }

                machine._context = null;
            }

            if (machine._painted)
            {
                var result = bitmap;
                bitmap = null;
                return result;
            }

            return null;
        }
        finally
        {
            bitmap?.Dispose();
            machine._owned.ForEach(o => o.Dispose());
        }
    }

    // ---- Pila de operandos

    public void Push(object value)
    {
        if (_stack.Count >= MaxStack)
        {
            throw new PsError("stackoverflow");
        }

        _stack.Add(value);
    }

    public object Pop()
    {
        if (_stack.Count == 0)
        {
            throw new PsError("stackunderflow");
        }

        var value = _stack[^1];
        _stack.RemoveAt(_stack.Count - 1);
        return value;
    }

    private object Peek(int depth = 0) => _stack.Count > depth ? _stack[^(depth + 1)] : throw new PsError("stackunderflow");

    private T Pop<T>() where T : class => Pop() as T ?? throw new PsError("typecheck");

    public double Real() => Pop() switch
    {
        int i => i,
        double d => d,
        _ => throw new PsError("typecheck"),
    };

    public int Int() => Pop() switch
    {
        int i => i,
        double d when d == Math.Floor(d) && Math.Abs(d) <= int.MaxValue => (int)d,
        _ => throw new PsError("typecheck"),
    };

    private bool Bool() => Pop() is bool b ? b : throw new PsError("typecheck");

    private static bool IsNumber(object value) => value is int or double;

    private static double ToReal(object value) => value switch
    {
        int i => i,
        double d => d,
        _ => throw new PsError("typecheck"),
    };

    /// <summary>Un resultado entero, o real si no cabe en 32 bits, como en PostScript.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1859", Justification = "Devuelve int o double según quepa.")]
    private static object Number(long value)
    {
        if (value is >= int.MinValue and <= int.MaxValue)
        {
            return (int)value;
        }

        return (double)value;
    }

    // ---- Ejecución

    /// <summary>Ejecuta un programa entero, leyendo de él símbolo a símbolo.</summary>
    public void Run(PsSource source)
    {
        var before = _current;
        _current = source;
        Enter();
        try
        {
            while (source.Next() is { } token)
            {
                Token(token);
            }
        }
        finally
        {
            _depth--;
            _current = before;
        }
    }

    private void Token(object token)
    {
        switch (token)
        {
            case PsArray { Executable: true }:
                Push(token);
                break;
            case ImmediateName immediate:
                Push(Lookup(immediate.Text) ?? throw new PsError("undefined"));
                break;
            default:
                Exec(token);
                break;
        }
    }

    public void Exec(object value)
    {
        if (++_operations > MaxOperations)
        {
            throw new PsError("timeout");
        }

        switch (value)
        {
            case PsName { Executable: true } name:
                _last = name.Text;
                var found = Lookup(name.Text) ?? throw new PsError("undefined");
                if (found is PsArray { Executable: true } procedure)
                {
                    Call(procedure);
                }
                else
                {
                    Exec(found);
                }

                break;
            case PsOperator op:
                _last = op.Name;
                op.Run(this);
                break;
            case PsArray { Executable: true } called:
                Call(called);
                break;
            case PsString { Executable: true } text:
                Run(new PsSource(text.Buffer, text.Start, text.Start + text.Length));
                break;
            case PsSource { Executable: true } file:
                Run(file);
                break;
            default:
                Push(value);
                break;
        }
    }

    private void Call(PsArray procedure)
    {
        Enter();
        try
        {
            for (var i = 0; i < procedure.Length; i++)
            {
                Token(procedure.Items[procedure.Start + i]);
            }
        }
        finally
        {
            _depth--;
        }
    }

    private void Enter()
    {
        if (++_depth > MaxDepth || !System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            _depth--;
            throw new PsError("execstackoverflow");
        }
    }

    public object? Lookup(string name)
    {
        var key = new PsName(name, false);
        for (var i = _dictionaries.Count - 1; i >= 0; i--)
        {
            if (_dictionaries[i].TryGet(key, out var value))
            {
                return value;
            }
        }

        return null;
    }

    private PsDict? Where(object key)
    {
        for (var i = _dictionaries.Count - 1; i >= 0; i--)
        {
            if (_dictionaries[i].Contains(key))
            {
                return _dictionaries[i];
            }
        }

        return null;
    }

    private void Define(string name, Action<PsMachine> run) => _system.Put(name, new PsOperator(name, run));

    private void Loop(PsArray body, Func<bool> next)
    {
        try
        {
            while (next())
            {
                Exec(body);
            }
        }
        catch (PsExit)
        {
            // exit: se sale del bucle.
        }
    }

    // ---- Operadores del lenguaje

    private void Core()
    {
        // Pila.
        Define("pop", m => m.Pop());
        Define("exch", m =>
        {
            var b = m.Pop();
            var a = m.Pop();
            m.Push(b);
            m.Push(a);
        });
        Define("dup", m => m.Push(m.Peek()));
        Define("copy", m =>
        {
            var top = m.Pop();
            switch (top)
            {
                case int n:
                    if (n < 0 || n > m._stack.Count)
                    {
                        throw new PsError("rangecheck");
                    }

                    var start = m._stack.Count - n;
                    for (var i = 0; i < n; i++)
                    {
                        m.Push(m._stack[start + i]);
                    }

                    break;
                case PsArray to:
                    var from = m.Pop<PsArray>();
                    if (from.Length > to.Length)
                    {
                        throw new PsError("rangecheck");
                    }

                    Array.Copy(from.Items, from.Start, to.Items, to.Start, from.Length);
                    m.Push(new PsArray(to.Items, to.Start, from.Length, to.Executable));
                    break;
                case PsString to:
                    var source = m.Pop<PsString>();
                    if (source.Length > to.Length)
                    {
                        throw new PsError("rangecheck");
                    }

                    source.Span.CopyTo(to.Span);
                    m.Push(new PsString(to.Buffer, to.Start, source.Length));
                    break;
                case PsDict to:
                    foreach (var (key, value) in m.Pop<PsDict>().Entries.ToList())
                    {
                        to.Put(key, value);
                    }

                    m.Push(to);
                    break;
                default:
                    throw new PsError("typecheck");
            }
        });
        Define("index", m => m.Push(m.Peek(m.Int())));
        Define("roll", m =>
        {
            var shift = m.Int();
            var count = m.Int();
            if (count < 0 || count > m._stack.Count)
            {
                throw new PsError("rangecheck");
            }

            if (count == 0)
            {
                return;
            }

            shift = ((shift % count) + count) % count;
            var part = m._stack.GetRange(m._stack.Count - count, count);
            for (var i = 0; i < count; i++)
            {
                m._stack[m._stack.Count - count + ((i + shift) % count)] = part[i];
            }
        });
        Define("clear", m => m._stack.Clear());
        Define("count", m => m.Push(m._stack.Count));
        Define("mark", m => m.Push(PsMark.Instance));
        Define("[", m => m.Push(PsMark.Instance));
        Define("<<", m => m.Push(PsMark.Instance));
        Define("cleartomark", m =>
        {
            while (m.Pop() is not PsMark)
            {
            }
        });
        Define("counttomark", m => m.Push(m.ToMark()));
        Define("]", m =>
        {
            var n = m.ToMark();
            var items = m._stack.GetRange(m._stack.Count - n, n).ToArray();
            m._stack.RemoveRange(m._stack.Count - n - 1, n + 1);
            m.Push(new PsArray(items));
        });
        Define(">>", m =>
        {
            var n = m.ToMark();
            if (n % 2 != 0)
            {
                throw new PsError("rangecheck");
            }

            var dict = new PsDict(n / 2);
            var start = m._stack.Count - n;
            for (var i = start; i < m._stack.Count; i += 2)
            {
                dict.Put(m._stack[i], m._stack[i + 1]);
            }

            m._stack.RemoveRange(start - 1, n + 1);
            m.Push(dict);
        });

        // Aritmética.
        Define("add", m => m.Arithmetic((a, b) => a + b, (a, b) => a + b));
        Define("sub", m => m.Arithmetic((a, b) => a - b, (a, b) => a - b));
        Define("mul", m => m.Arithmetic((a, b) => a * b, (a, b) => a * b));
        Define("div", m =>
        {
            var b = m.Real();
            var a = m.Real();
            m.Push(b == 0 ? throw new PsError("undefinedresult") : a / b);
        });
        Define("idiv", m =>
        {
            var b = m.Int();
            var a = m.Int();
            m.Push(b == 0 ? throw new PsError("undefinedresult") : (object)(a / b));
        });
        Define("mod", m =>
        {
            var b = m.Int();
            var a = m.Int();
            m.Push(b == 0 ? throw new PsError("undefinedresult") : (object)(a % b));
        });
        Define("neg", m =>
        {
            var v = m.Pop();
            m.Push(v is int i ? Number(-(long)i) : -ToReal(v));
        });
        Define("abs", m =>
        {
            var v = m.Pop();
            m.Push(v is int i ? Number(Math.Abs((long)i)) : Math.Abs(ToReal(v)));
        });
        Define("ceiling", m => m.Rounding(Math.Ceiling));
        Define("floor", m => m.Rounding(Math.Floor));
        Define("round", m => m.Rounding(v => Math.Floor(v + 0.5)));
        Define("truncate", m => m.Rounding(Math.Truncate));
        Define("sqrt", m =>
        {
            var v = m.Real();
            m.Push(v < 0 ? throw new PsError("rangecheck") : Math.Sqrt(v));
        });
        Define("atan", m =>
        {
            var den = m.Real();
            var num = m.Real();
            var angle = Math.Atan2(num, den) * 180 / Math.PI;
            m.Push(angle < 0 ? angle + 360 : angle);
        });
        Define("cos", m => m.Push(Math.Cos(m.Real() * Math.PI / 180)));
        Define("sin", m => m.Push(Math.Sin(m.Real() * Math.PI / 180)));
        Define("exp", m =>
        {
            var e = m.Real();
            m.Push(Math.Pow(m.Real(), e));
        });
        Define("ln", m => m.Push(Math.Log(m.Real())));
        Define("log", m => m.Push(Math.Log10(m.Real())));
        Define("rand", m => m.Push(m._random.Next()));
        Define("srand", m => m.Int());
        Define("rrand", m => m.Push(0));
        Define("cvi", m => m.Push(m.Pop() switch
        {
            int i => i,
            double d when Math.Abs(d) < int.MaxValue => (int)Math.Truncate(d),
            PsString s when PsSource.Number(s.Text.Trim()) is { } n => (int)Math.Truncate(ToReal(n)),
            _ => throw new PsError("typecheck"),
        }));
        Define("cvr", m => m.Push(m.Pop() switch
        {
            int i => (double)i,
            double d => d,
            PsString s when PsSource.Number(s.Text.Trim()) is { } n => ToReal(n),
            _ => throw new PsError("typecheck"),
        }));

        // Comparaciones y lógica.
        Define("eq", m => m.Push(Same(m.Pop(), m.Pop())));
        Define("ne", m => m.Push(!Same(m.Pop(), m.Pop())));
        Define("gt", m => m.Push(m.Compare() > 0));
        Define("ge", m => m.Push(m.Compare() >= 0));
        Define("lt", m => m.Push(m.Compare() < 0));
        Define("le", m => m.Push(m.Compare() <= 0));
        Define("and", m => m.Logic((a, b) => a & b, (a, b) => a && b));
        Define("or", m => m.Logic((a, b) => a | b, (a, b) => a || b));
        Define("xor", m => m.Logic((a, b) => a ^ b, (a, b) => a ^ b));
        Define("not", m => m.Push(m.Pop() switch
        {
            bool b => !b,
            int i => ~i,
            _ => throw new PsError("typecheck"),
        }));
        Define("bitshift", m =>
        {
            var shift = m.Int();
            var value = m.Int();
            m.Push(shift >= 0 ? value << Math.Min(shift, 31) : (int)((uint)value >> Math.Min(-shift, 31)));
        });
        _system.Put("true", true);
        _system.Put("false", false);
        _system.Put("null", PsNull.Instance);

        // Control.
        Define("exec", m => m.Exec(m.Pop()));
        Define("if", m =>
        {
            var procedure = m.Pop<PsArray>();
            if (m.Bool())
            {
                m.Exec(procedure);
            }
        });
        Define("ifelse", m =>
        {
            var otherwise = m.Pop<PsArray>();
            var then = m.Pop<PsArray>();
            m.Exec(m.Bool() ? then : otherwise);
        });
        Define("for", m =>
        {
            var body = m.Pop<PsArray>();
            var limit = m.Pop();
            var step = m.Pop();
            var start = m.Pop();
            if (start is int i && step is int s && limit is int l)
            {
                var at = (long)i;
                m.Loop(body, () =>
                {
                    if (s >= 0 ? at > l : at < l)
                    {
                        return false;
                    }

                    m.Push((int)at);
                    at += s;
                    return true;
                });
            }
            else
            {
                var (at, by, to) = (ToReal(start), ToReal(step), ToReal(limit));
                m.Loop(body, () =>
                {
                    if (by >= 0 ? at > to : at < to)
                    {
                        return false;
                    }

                    m.Push(at);
                    at += by;
                    return true;
                });
            }
        });
        Define("repeat", m =>
        {
            var body = m.Pop<PsArray>();
            var times = m.Int();
            if (times < 0)
            {
                throw new PsError("rangecheck");
            }

            m.Loop(body, () => times-- > 0);
        });
        Define("loop", m => m.Loop(m.Pop<PsArray>(), () => true));
        Define("exit", _ => throw new PsExit());
        Define("stop", _ => throw new PsError("stop"));
        Define("quit", _ => throw new PsError("quit"));
        Define("stopped", m =>
        {
            var body = m.Pop();
            var depth = m._depth;
            var dictionaries = m._dictionaries.Count;
            try
            {
                m.Exec(body);
                m.Push(false);
            }
            catch (PsError error) when (error.Kind is not ("timeout" or "quit"))
            {
                m._depth = depth;
                if (m._dictionaries.Count > dictionaries)
                {
                    m._dictionaries.RemoveRange(dictionaries, m._dictionaries.Count - dictionaries);
                }

                m.Push(true);
            }
        });
        Define("forall", m =>
        {
            var body = m.Pop<PsArray>();
            switch (m.Pop())
            {
                case PsArray array:
                    var i = 0;
                    m.Loop(body, () =>
                    {
                        if (i >= array.Length)
                        {
                            return false;
                        }

                        m.Push(array[i++]);
                        return true;
                    });
                    break;
                case PsString text:
                    var j = 0;
                    m.Loop(body, () =>
                    {
                        if (j >= text.Length)
                        {
                            return false;
                        }

                        m.Push((int)text.Span[j++]);
                        return true;
                    });
                    break;
                case PsDict dict:
                    using (var entries = dict.Entries.ToList().GetEnumerator())
                    {
                        m.Loop(body, () =>
                        {
                            if (!entries.MoveNext())
                            {
                                return false;
                            }

                            m.Push(entries.Current.Key);
                            m.Push(entries.Current.Value);
                            return true;
                        });
                    }

                    break;
                default:
                    throw new PsError("typecheck");
            }
        });
        Define("countexecstack", m => m.Push(m._depth));

        // Tipos.
        Define("type", m => m.Push(new PsName(TypeName(m.Pop()), true)));
        Define("cvlit", m => m.Push(Executable(m.Pop(), false)));
        Define("cvx", m => m.Push(Executable(m.Pop(), true)));
        Define("xcheck", m => m.Push(m.Pop() switch
        {
            PsName n => n.Executable,
            PsArray a => a.Executable,
            PsString s => s.Executable,
            PsOperator => true,
            PsFile f => f.Executable,
            _ => false,
        }));
        foreach (var name in (string[])["executeonly", "noaccess", "readonly"])
        {
            Define(name, _ => { });
        }

        foreach (var name in (string[])["rcheck", "wcheck", "gcheck"])
        {
            Define(name, m =>
            {
                m.Pop();
                m.Push(true);
            });
        }

        Define("cvn", m =>
        {
            var text = m.Pop<PsString>();
            m.Push(new PsName(text.Text, text.Executable));
        });
        Define("cvs", m =>
        {
            var into = m.Pop<PsString>();
            var text = Encoding.Latin1.GetBytes(Display(m.Pop()));
            if (text.Length > into.Length)
            {
                throw new PsError("rangecheck");
            }

            text.CopyTo(into.Span);
            m.Push(new PsString(into.Buffer, into.Start, text.Length));
        });
        Define("cvrs", m =>
        {
            var into = m.Pop<PsString>();
            var radix = m.Int();
            var value = m.Pop();
            var text = Encoding.Latin1.GetBytes(radix == 10 ? Display(value) : InRadix((int)ToReal(value), radix));
            if (text.Length > into.Length)
            {
                throw new PsError("rangecheck");
            }

            text.CopyTo(into.Span);
            m.Push(new PsString(into.Buffer, into.Start, text.Length));
        });

        // Diccionarios.
        Define("dict", m => m.Push(new PsDict(Math.Max(m.Int(), 0))));
        Define("begin", m =>
        {
            if (m._dictionaries.Count > 1000)
            {
                throw new PsError("dictstackoverflow");
            }

            m._dictionaries.Add(m.Pop<PsDict>());
        });
        Define("end", m =>
        {
            if (m._dictionaries.Count <= 2)
            {
                throw new PsError("dictstackunderflow");
            }

            m._dictionaries.RemoveAt(m._dictionaries.Count - 1);
        });
        Define("def", m =>
        {
            var value = m.Pop();
            m._dictionaries[^1].Put(m.Pop(), value);
        });
        Define("load", m => m.Push(m.Pop() switch
        {
            PsName n => m.Lookup(n.Text) ?? throw new PsError("undefined"),
            var key => m.Where(key) is { } d && d.TryGet(key, out var v) ? v : throw new PsError("undefined"),
        }));
        Define("store", m =>
        {
            var value = m.Pop();
            var key = m.Pop();
            (m.Where(key) ?? m._dictionaries[^1]).Put(key, value);
        });
        Define("undef", m =>
        {
            var key = m.Pop();
            m.Pop<PsDict>().Remove(key);
        });
        Define("known", m =>
        {
            var key = m.Pop();
            m.Push(m.Pop<PsDict>().Contains(key));
        });
        Define("where", m =>
        {
            if (m.Where(m.Pop()) is { } found)
            {
                m.Push(found);
                m.Push(true);
            }
            else
            {
                m.Push(false);
            }
        });
        Define("currentdict", m => m.Push(m._dictionaries[^1]));
        Define("countdictstack", m => m.Push(m._dictionaries.Count));
        Define("cleardictstack", m => m._dictionaries.RemoveRange(2, m._dictionaries.Count - 2));
        Define("maxlength", m => m.Push(Math.Max(m.Pop<PsDict>().Capacity, 1000)));
        Define("get", m =>
        {
            var key = m.Pop();
            m.Push(m.Pop() switch
            {
                PsDict d => d.TryGet(key, out var v) ? v : throw new PsError("undefined"),
                PsArray a => a[(int)ToReal(key)],
                PsString s => (uint)(int)ToReal(key) < (uint)s.Length ? (int)s.Span[(int)ToReal(key)] : throw new PsError("rangecheck"),
                _ => throw new PsError("typecheck"),
            });
        });
        Define("put", m =>
        {
            var value = m.Pop();
            var key = m.Pop();
            switch (m.Pop())
            {
                case PsDict d:
                    d.Put(key, value);
                    break;
                case PsArray a:
                    a[(int)ToReal(key)] = value;
                    break;
                case PsString s:
                    var at = (int)ToReal(key);
                    if ((uint)at >= (uint)s.Length)
                    {
                        throw new PsError("rangecheck");
                    }

                    s.Span[at] = (byte)(int)ToReal(value);
                    break;
                default:
                    throw new PsError("typecheck");
            }
        });
        Define("length", m => m.Push(m.Pop() switch
        {
            PsDict d => d.Count,
            PsArray a => a.Length,
            PsString s => s.Length,
            PsName n => n.Text.Length,
            _ => throw new PsError("typecheck"),
        }));

        // Matrices y cadenas.
        Define("array", m =>
        {
            var n = m.Int();
            if (n is < 0 or > 10_000_000)
            {
                throw new PsError("rangecheck");
            }

            var items = new object[n];
            Array.Fill(items, PsNull.Instance);
            m.Push(new PsArray(items));
        });
        Define("string", m =>
        {
            var n = m.Int();
            m.Push(n is < 0 or > 64_000_000 ? throw new PsError("rangecheck") : new PsString(new byte[n]));
        });
        Define("aload", m =>
        {
            var array = m.Pop<PsArray>();
            foreach (var item in array.All())
            {
                m.Push(item);
            }

            m.Push(array);
        });
        Define("astore", m =>
        {
            var array = m.Pop<PsArray>();
            for (var i = array.Length - 1; i >= 0; i--)
            {
                array[i] = m.Pop();
            }

            m.Push(array);
        });
        Define("getinterval", m =>
        {
            var count = m.Int();
            var index = m.Int();
            m.Push(m.Pop() switch
            {
                PsArray a when index >= 0 && count >= 0 && index + count <= a.Length => new PsArray(a.Items, a.Start + index, count, a.Executable),
                PsString s when index >= 0 && count >= 0 && index + count <= s.Length => new PsString(s.Buffer, s.Start + index, count),
                PsArray or PsString => throw new PsError("rangecheck"),
                _ => throw new PsError("typecheck"),
            });
        });
        Define("putinterval", m =>
        {
            var source = m.Pop();
            var index = m.Int();
            switch (m.Pop(), source)
            {
                case (PsArray to, PsArray from) when index >= 0 && index + from.Length <= to.Length:
                    Array.Copy(from.Items, from.Start, to.Items, to.Start + index, from.Length);
                    break;
                case (PsString to, PsString from) when index >= 0 && index + from.Length <= to.Length:
                    from.Span.CopyTo(to.Span[index..]);
                    break;
                default:
                    throw new PsError("rangecheck");
            }
        });
        Define("search", m => m.Search(anchored: false));
        Define("anchorsearch", m => m.Search(anchored: true));
        Define("token", m =>
        {
            switch (m.Pop())
            {
                case PsString text:
                    var source = new PsSource(text.Buffer, text.Start, text.Start + text.Length);
                    if (source.Next() is { } token)
                    {
                        m.Push(new PsString(text.Buffer, source.Position, text.Start + text.Length - source.Position));
                        m.Push(token);
                        m.Push(true);
                    }
                    else
                    {
                        m.Push(false);
                    }

                    break;
                case PsSource file:
                    if (file.Next() is { } next)
                    {
                        m.Push(next);
                        m.Push(true);
                    }
                    else
                    {
                        m.Push(false);
                    }

                    break;
                default:
                    throw new PsError("typecheck");
            }
        });
        Define("bind", m => Bind((PsArray)m.Peek(), m, 0));

        // Archivos: solo el propio programa y los filtros sobre él.
        Define("currentfile", m => m.Push(m._current ?? throw new PsError("ioerror")));
        Define("filter", m =>
        {
            var name = m.Pop<PsName>().Text;
            var source = m.Pop();
            while (source is PsDict or int or double or bool or PsString { Length: 0 })
            {
                source = m.Pop(); // Parámetros del filtro.
            }

            m.Push(PsFilters.Open(name, source as PsFile ?? (source is PsString s ? new PsSource(s.Buffer, s.Start, s.Start + s.Length) : throw new PsError("typecheck"))));
        });
        Define("read", m =>
        {
            var b = m.Pop<PsFile>().Read();
            if (b >= 0)
            {
                m.Push(b);
            }

            m.Push(b >= 0);
        });
        Define("readhexstring", m => m.ReadInto(hex: true));
        Define("readstring", m => m.ReadInto(hex: false));
        Define("readline", m =>
        {
            var into = m.Pop<PsString>();
            var file = m.Pop<PsFile>();
            var n = 0;
            var ended = false;
            while (file.Read() is var b && b >= 0)
            {
                if (b == '\n')
                {
                    ended = true;
                    break;
                }

                if (b == '\r')
                {
                    if (file is PsSource source && source.Peek() == '\n')
                    {
                        source.Position++;
                    }

                    ended = true;
                    break;
                }

                if (n >= into.Length)
                {
                    throw new PsError("rangecheck");
                }

                into.Span[n++] = (byte)b;
            }

            m.Push(new PsString(into.Buffer, into.Start, n));
            m.Push(ended);
        });
        Define("closefile", m => m.Pop<PsFile>().Close());
        Define("flushfile", m =>
        {
            var file = m.Pop<PsFile>();
            if (file is not PsSource)
            {
                while (file.Read() >= 0)
                {
                }
            }
        });
        Define("bytesavailable", m =>
        {
            m.Pop();
            m.Push(-1);
        });
        foreach (var name in (string[])["file", "run", "deletefile", "renamefile", "filenameforall", "status"])
        {
            Define(name, _ => throw new PsError("invalidfileaccess"));
        }

        // Lo que no cambia el dibujo.
        foreach (var name in (string[])["flush", "setpacking", "setglobal", "setobjectformat", "setuserparams", "setsystemparams", "setvmthreshold", "vmreclaim", "setcolortransfer", "settransfer", "setscreen", "setcolorscreen", "sethalftone", "setblackgeneration", "setundercolorremoval", "setucacheparams", "setcacheparams", "setcachelimit", "setpagedevice", "setoverprint", "setstrokeadjust", "setflat", "setsmoothness", "setcolorrendering", "setdevparams", "setshared", "print", "=", "==", "pstack", "stack", "erasepage", "copypage", "showpage", "setjobname", "setpagetype"])
        {
            var pops = name switch
            {
                "flush" or "erasepage" or "copypage" or "showpage" or "pstack" or "stack" => 0,
                "setcolortransfer" or "setblackgeneration" => name == "setcolortransfer" ? 4 : 1,
                "setscreen" => 3,
                "setcolorscreen" => 12,
                _ => 1,
            };
            Define(name, m =>
            {
                for (var i = 0; i < pops; i++)
                {
                    m.Pop();
                }
            });
        }

        Define("currentpacking", m => m.Push(false));
        Define("currentglobal", m => m.Push(false));
        Define("currentoverprint", m => m.Push(false));
        Define("currentstrokeadjust", m => m.Push(false));
        Define("currentflat", m => m.Push(1.0));
        Define("currentsmoothness", m => m.Push(0.02));
        Define("currenttransfer", m => m.Push(new PsArray([], executable: true)));
        Define("currentscreen", m =>
        {
            m.Push(60.0);
            m.Push(45.0);
            m.Push(new PsArray([], executable: true));
        });
        Define("currentpagedevice", m => m.Push(new PsDict()));
        Define("currentuserparams", m => m.Push(new PsDict()));
        Define("languagelevel", m => m.Push(2));
        Define("version", m => m.Push(PsString.Of("3010")));
        Define("product", m => m.Push(PsString.Of("TeXSync")));
        Define("revision", m => m.Push(1));
        Define("serialnumber", m => m.Push(0));
        Define("usertime", m => m.Push(m._operations / 1000));
        Define("realtime", m => m.Push(m._operations / 1000));
        Define("vmstatus", m =>
        {
            m.Push(0);
            m.Push(0);
            m.Push(10_000_000);
        });
        Define("save", m =>
        {
            m.Push(new PsSave(m._states.Count));
            m.GSave();
        });
        Define("restore", m =>
        {
            var save = m.Pop<PsSave>();
            while (m._states.Count > save.Depth)
            {
                m.GRestore();
            }
        });

        // Recursos: solo fuentes.
        Define("findresource", m =>
        {
            var category = m.Pop<PsName>().Text;
            var key = m.Pop();
            m.Push(category == "Font" ? m.FindFont(key) : m.Resource(category).TryGet(key, out var v) ? v : throw new PsError("undefinedresource"));
        });
        Define("defineresource", m =>
        {
            var category = m.Pop<PsName>().Text;
            var value = m.Pop();
            var key = m.Pop();
            (category == "Font" ? m._fonts : m.Resource(category)).Put(key, value);
            m.Push(value);
        });
        Define("undefineresource", m =>
        {
            var category = m.Pop<PsName>().Text;
            m.Resource(category).Remove(m.Pop());
        });
        Define("resourcestatus", m =>
        {
            var category = m.Pop<PsName>().Text;
            var key = m.Pop();
            if ((category == "Font" ? m._fonts : m.Resource(category)).Contains(key))
            {
                m.Push(1);
                m.Push(0);
                m.Push(true);
            }
            else
            {
                m.Push(false);
            }
        });
    }

    private readonly Dictionary<string, PsDict> _resources = [];

    private PsDict Resource(string category)
    {
        if (!_resources.TryGetValue(category, out var dict))
        {
            _resources[category] = dict = new PsDict();
        }

        return dict;
    }

    private static string InRadix(int value, int radix)
    {
        if (radix is < 2 or > 36)
        {
            throw new PsError("rangecheck");
        }

        var rest = (uint)value;
        var digits = new StringBuilder();
        do
        {
            digits.Insert(0, "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ"[(int)(rest % (uint)radix)]);
            rest /= (uint)radix;
        }
        while (rest > 0);
        return digits.ToString();
    }

    private int ToMark()
    {
        for (var i = _stack.Count - 1; i >= 0; i--)
        {
            if (_stack[i] is PsMark)
            {
                return _stack.Count - 1 - i;
            }
        }

        throw new PsError("unmatchedmark");
    }

    private void Arithmetic(Func<long, long, long> whole, Func<double, double, double> real)
    {
        var b = Pop();
        var a = Pop();
        Push(a is int x && b is int y ? Number(whole(x, y)) : real(ToReal(a), ToReal(b)));
    }

    private void Rounding(Func<double, double> round)
    {
        var value = Pop();
        Push(value is int ? value : round(ToReal(value)));
    }

    private int Compare()
    {
        var b = Pop();
        var a = Pop();
        return a is PsString s && b is PsString t ? s.Span.SequenceCompareTo(t.Span) : ToReal(a).CompareTo(ToReal(b));
    }

    private void Logic(Func<int, int, int> bits, Func<bool, bool, bool> truth)
    {
        var b = Pop();
        var a = Pop();
        Push(a is bool x && b is bool y ? truth(x, y) : a is int i && b is int j ? bits(i, j) : throw new PsError("typecheck"));
    }

    private static bool Same(object a, object b) => (a, b) switch
    {
        _ when IsNumber(a) && IsNumber(b) => ToReal(a) == ToReal(b),
        (PsString x, PsString y) => x.Span.SequenceEqual(y.Span),
        (PsString x, PsName y) => x.Text == y.Text,
        (PsName x, PsString y) => x.Text == y.Text,
        (PsName x, PsName y) => x.Text == y.Text,
        (bool x, bool y) => x == y,
        (PsArray x, PsArray y) => x.Items == y.Items && x.Start == y.Start && x.Length == y.Length,
        _ => ReferenceEquals(a, b),
    };

    private static string TypeName(object value) => value switch
    {
        int => "integertype",
        double => "realtype",
        bool => "booleantype",
        PsName => "nametype",
        PsString => "stringtype",
        PsArray => "arraytype",
        PsDict => "dicttype",
        PsOperator => "operatortype",
        PsMark => "marktype",
        PsNull => "nulltype",
        PsSave => "savetype",
        PsFontId => "fonttype",
        PsFile => "filetype",
        _ => "nulltype",
    };

    private static object Executable(object value, bool executable) => value switch
    {
        PsName n => new PsName(n.Text, executable),
        PsArray a => new PsArray(a.Items, a.Start, a.Length, executable),
        PsString s => new PsString(s.Buffer, s.Start, s.Length, executable),
        _ => value,
    };

    private static string Display(object value) => value switch
    {
        int i => i.ToString(CultureInfo.InvariantCulture),
        double d => PsFormat.Number(d),
        bool b => b ? "true" : "false",
        PsName n => n.Text,
        PsString s => s.Text,
        PsOperator o => o.Name,
        _ => "--nostringval--",
    };

    /// <summary>Cambia en el procedimiento los nombres de operadores por los operadores: así se ejecuta más deprisa.</summary>
    private static void Bind(PsArray procedure, PsMachine machine, int depth)
    {
        if (depth > 50)
        {
            return;
        }

        for (var i = 0; i < procedure.Length; i++)
        {
            switch (procedure[i])
            {
                case PsName { Executable: true } name when machine.Lookup(name.Text) is PsOperator op:
                    procedure[i] = op;
                    break;
                case PsArray { Executable: true } inner:
                    Bind(inner, machine, depth + 1);
                    break;
            }
        }
    }

    private void Search(bool anchored)
    {
        var seek = Pop<PsString>();
        var text = Pop<PsString>();
        var at = anchored ? (text.Span.StartsWith(seek.Span) ? 0 : -1) : text.Span.IndexOf(seek.Span);
        if (at < 0)
        {
            Push(text);
            Push(false);
            return;
        }

        if (anchored)
        {
            Push(new PsString(text.Buffer, text.Start + seek.Length, text.Length - seek.Length));
            Push(new PsString(text.Buffer, text.Start, seek.Length));
        }
        else
        {
            Push(new PsString(text.Buffer, text.Start + at + seek.Length, text.Length - at - seek.Length));
            Push(new PsString(text.Buffer, text.Start + at, seek.Length));
            Push(new PsString(text.Buffer, text.Start, at));
        }

        Push(true);
    }

    private void ReadInto(bool hex)
    {
        var into = Pop<PsString>();
        var file = Pop<PsFile>();
        var n = 0;
        var high = -1;
        while (n < into.Length && file.Read() is var b && b >= 0)
        {
            if (!hex)
            {
                into.Span[n++] = (byte)b;
                continue;
            }

            var digit = PsSource.Hex(b);
            if (digit < 0)
            {
                continue;
            }

            if (high < 0)
            {
                high = digit;
            }
            else
            {
                into.Span[n++] = (byte)(high * 16 + digit);
                high = -1;
            }
        }

        Push(new PsString(into.Buffer, into.Start, n));
        Push(n == into.Length);
    }
}
