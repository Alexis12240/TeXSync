namespace TeXSync.Formats.Latex;

public enum LatexSeverity
{
    /// <summary>Detiene la compilación.</summary>
    Error,

    /// <summary>Compila, pero algo no sale como se escribió.</summary>
    Warning,

    /// <summary>Un detalle de estilo.</summary>
    Suggestion,
}

/// <summary>El cambio que arregla un problema: <paramref name="Text"/> en lugar de un trozo del código.</summary>
/// <param name="Name">Lo que hace, para su botón.</param>
public sealed record LatexFix(string Name, int Start, int Length, string Text);

/// <summary>Algo que revisar en un código LaTeX.</summary>
/// <param name="Start">Dónde está el trozo que lo causa.</param>
/// <param name="Line">Su línea, desde 1.</param>
/// <param name="Title">Qué pasa.</param>
/// <param name="Reason">Por qué importa.</param>
public sealed record LatexProblem(LatexSeverity Severity, int Start, int Length, int Line, string Title, string Reason, LatexFix? Fix);
