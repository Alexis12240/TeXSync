using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using RaTeX;
using RaTeX.Avalonia;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>
/// Una ecuación LaTeX dispuesta por RaTeX (ADR-0024): la única clase que conoce el motor de fórmulas. La
/// disposición (en em) se calcula desde cualquier hilo y se comparte entre las ecuaciones con el mismo LaTeX.
/// Los glifos se preparan al dibujar, en el hilo de la interfaz. Las órdenes de paquetes corrientes se cambian por las de siempre,
/// y de las que no se conocen se ve en rojo solo su nombre (ADR-0024). Si ni así se puede leer la fórmula, o si la biblioteca
/// nativa no carga, se muestra todo su código en rojo, como hace KaTeX.
/// </summary>
internal sealed partial class Formula
{
    private static readonly ConcurrentDictionary<(string Latex, bool Display), Formula> Cache = new();
    private static readonly IBrush ErrorBrush = new ImmutableSolidColorBrush(Color.FromRgb(0xCC, 0x00, 0x00));

    private readonly DisplayList? _list;

    private Formula(string latex, DisplayList? list, string? error)
    {
        Latex = latex;
        _list = list;
        Error = error;
    }

    public string Latex { get; }

    /// <summary>Motivo por el que no se pudo disponer o la orden que no se conoce; <c>null</c> si se dibuja entera.</summary>
    public string? Error { get; }

    public static Formula For(string latex, bool display)
    {
        if (Cache.Count > 4096)
        {
            Cache.Clear();
        }

        return Cache.GetOrAdd((latex, display), key => Create(key.Latex, key.Display));
    }

    private static Formula Create(string latex, bool display)
    {
        if (string.IsNullOrWhiteSpace(latex))
        {
            return new Formula(latex, null, "vacía");
        }

        try
        {
            if (TryLayout(Spaced(latex), display, out var error) is { } list)
            {
                return new Formula(latex, list, null);
            }

            // Lo mismo con las órdenes de siempre y, de lo que tampoco se conozca así, en rojo solo su nombre: lo demás se lee igual.
            var known = LatexPackages.Expand(latex);
            known = known.Contains('&', StringComparison.Ordinal) && !known.Contains("\\begin", StringComparison.Ordinal) ? $"\\begin{{aligned}}{known}\\end{{aligned}}" : known;
            const int most = 24;
            string? unknown = null;
            for (var i = 0; i < most; i++)
            {
                if (TryLayout(known, display, out var other) is { } readable)
                {
                    return new Formula(latex, readable, unknown is null ? null : $"no se conoce {unknown}");
                }

                if (Undefined.Match(other) is not { Success: true, Groups: var parts })
                {
                    break;
                }

                if (parts["name"] is { Success: true, Value: var name })
                {
                    unknown ??= "\\" + name;
                    known = Regex.Replace(known, $@"\\{Regex.Escape(name)}(?![a-zA-Z])", $"{{\\textcolor{{#CC0000}}{{\\texttt{{\\textbackslash {name}}}}}}}".Replace("$", "$$", StringComparison.Ordinal));
                }
                else
                {
                    unknown ??= parts["environment"].Value;
                    known = Regex.Replace(known, $@"\\(?<side>begin|end)\{{{Regex.Escape(parts["environment"].Value)}\}}", "\\${side}{gathered}");
                }
            }

            return new Formula(latex, null, error);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException
            or TypeInitializationException or RatexProtocolException or RatexException)
        {
            return new Formula(latex, null, exception.Message);
        }
    }

    /// <summary>
    /// Un <c>+</c> o un <c>\cdot</c> junto a un espacio escrito (<c>«\ »</c>) pierde en RaTeX el espacio que TeX le pone a cada lado:
    /// un grupo vacío entre los dos se lo devuelve. El <c>+</c> y el <c>-</c> que siguen a otro signo son de un número y no lo llevan.
    /// Al que acaba la fórmula, RaTeX le quita el blanco y no entiende la barra que queda: lleva otro grupo detrás.
    /// </summary>
    private static string Spaced(string latex) => latex.Contains("\\ ", StringComparison.Ordinal)
        ? Operator.Replace(latex, m => (m.Groups["before"].Length > 0 ? m.Groups["before"].Value + "{}" : string.Empty) + m.Groups["sign"].Value + (m.Groups["after"].Length > 0 ? "{}" + m.Groups["after"].Value : string.Empty)) + (latex.EndsWith("\\ ", StringComparison.Ordinal) ? "{}" : string.Empty)
        : latex;

    [GeneratedRegex(@"(?<=(?<!\\[a-zA-Z]*)[\w)\]}']|\\(?:alpha|beta|gamma|delta|epsilon|varepsilon|eta|theta|lambda|mu|rho|sigma|tau|phi|varphi|omega|Delta|Omega))(?<before>(?:\\ )*)(?<sign>[+\-]|\\(?:cdot|times|div|pm)(?![a-zA-Z]))(?<after>\\ )?")]
    private static partial Regex Operator { get; }

    /// <summary>Lo que RaTeX dice que no conoce: una orden o un entorno.</summary>
    [GeneratedRegex(@"Undefined control sequence: \\(?<name>[a-zA-Z]+)|No such environment: (?<environment>[^\s]+)")]
    private static partial Regex Undefined { get; }

    private static DisplayList? TryLayout(string latex, bool display, out string error)
    {
        var options = new RatexOptions { Mode = display ? RatexMode.Display : RatexMode.Inline };
        var isRead = Ratex.TryParseAndLayout(latex, options, out var list, out var why);
        error = isRead ? string.Empty : why?.NativeMessage ?? "no se pudo disponer";
        return isRead ? list : null;
    }

    /// <summary>Tamaño a <paramref name="fontSize"/> DIP por em y distancia de su borde superior a la línea base.</summary>
    public (Size Size, double Ascent) Measure(double fontSize)
    {
        if (_list is { } list)
        {
            return (new Size(list.Width * fontSize, list.TotalHeight * fontSize), list.Height * fontSize);
        }

        var text = ErrorText(fontSize);
        return (new Size(text.WidthIncludingTrailingWhitespace, text.Height), text.Baseline);
    }

    /// <summary>Dibuja la fórmula con su esquina superior izquierda en <paramref name="origin"/>.</summary>
    public void Draw(DrawingContext context, Point origin, double fontSize)
    {
        if (_list is { } list && Prepared.Get(list, fontSize) is { } prepared)
        {
            using (context.PushTransform(Matrix.CreateTranslation(origin.X, origin.Y)))
            {
                prepared.Draw(context);
            }

            return;
        }

        context.DrawText(ErrorText(fontSize), origin);
    }

    private FormattedText ErrorText(double fontSize) =>
        new(Latex, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default), fontSize * 0.9, ErrorBrush);

    /// <summary>
    /// Glifos preparados de las fórmulas dibujadas hace poco. Solo se usan en el hilo de la interfaz, donde
    /// RaTeX exige prepararlos y liberarlos; los más antiguos se liberan al pasar del límite.
    /// </summary>
    private static class Prepared
    {
        private const int Limit = 512;
        private static readonly Dictionary<(DisplayList, double), LinkedListNode<(DisplayList List, double Size, PreparedDisplayList? Prepared)>> Index = [];
        private static readonly LinkedList<(DisplayList List, double Size, PreparedDisplayList? Prepared)> Order = new();

        public static PreparedDisplayList? Get(DisplayList list, double size)
        {
            if (Index.TryGetValue((list, size), out var node))
            {
                Order.Remove(node);
                Order.AddFirst(node);
                return node.Value.Prepared;
            }

            PreparedDisplayList? prepared;
            try
            {
                prepared = PreparedDisplayList.Prepare(list, size, true);
            }
            catch (RatexRenderException)
            {
                prepared = null;
            }

            Index[(list, size)] = Order.AddFirst((list, size, prepared));
            while (Order.Count > Limit)
            {
                var last = Order.Last!;
                Order.RemoveLast();
                Index.Remove((last.Value.List, last.Value.Size));
                last.Value.Prepared?.Dispose();
            }

            return prepared;
        }
    }
}
