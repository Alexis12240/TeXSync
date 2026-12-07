using System.Collections.Concurrent;
using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using RaTeX;
using RaTeX.Avalonia;

namespace TeXSync.Rendering;

/// <summary>
/// Una ecuación LaTeX dispuesta por RaTeX (ADR-0024): la única clase que conoce el motor de fórmulas. La
/// disposición (en em) se calcula desde cualquier hilo y se comparte entre las ecuaciones con el mismo LaTeX.
/// Los glifos se preparan al dibujar, en el hilo de la interfaz. Si RaTeX no acepta la fórmula o su biblioteca
/// nativa no carga, se muestra el código LaTeX en rojo, como hace KaTeX.
/// </summary>
internal sealed class Formula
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

    /// <summary>Motivo por el que no se pudo disponer, o <c>null</c> si se dibuja como fórmula.</summary>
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
            var options = new RatexOptions { Mode = display ? RatexMode.Display : RatexMode.Inline };
            return Ratex.TryParseAndLayout(latex, options, out var list, out var error)
                ? new Formula(latex, list, null)
                : new Formula(latex, null, error?.NativeMessage ?? "no se pudo disponer");
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException
            or TypeInitializationException or RatexProtocolException or RatexException)
        {
            return new Formula(latex, null, exception.Message);
        }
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
