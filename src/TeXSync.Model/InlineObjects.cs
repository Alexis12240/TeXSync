namespace TeXSync.Model;

/// <summary>Casilla de un formulario antiguo de Word (<c>FORMCHECKBOX</c>).</summary>
/// <param name="Checked">Marcada con un aspa.</param>
/// <param name="Size">Lado en puntos; <c>null</c> si va con el tamaño del texto.</param>
public sealed record FormCheckBox(bool Checked, double? Size);

/// <summary>Cómo se reparte la guía sobre su texto.</summary>
public enum RubyAlignment
{
    Center,
    Left,
    Right,

    /// <summary>Las letras se separan hasta los bordes.</summary>
    Letters,

    /// <summary>Las letras se separan, con medio hueco en los bordes.</summary>
    Spaces,
}

/// <summary>Guía de pronunciación que va encima de un texto (<c>w:ruby</c>).</summary>
/// <param name="Text">La guía.</param>
/// <param name="Format">Su letra.</param>
/// <param name="Raise">Puntos entre la línea base del texto y la suya.</param>
public sealed record Ruby(string Text, RunFormat Format, double Raise, RubyAlignment Alignment = RubyAlignment.Center);
