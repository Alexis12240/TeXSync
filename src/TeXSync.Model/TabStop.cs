namespace TeXSync.Model;

/// <summary>Cómo se alinea el texto que sigue a una tabulación respecto a su posición.</summary>
public enum TabAlignment
{
    Left,
    Center,
    Right,

    /// <summary>El separador decimal queda en la posición.</summary>
    DecimalPoint,

    /// <summary>Quita, en un párrafo, la tabulación del estilo en la misma posición.</summary>
    Clear,
}

/// <summary>Relleno del hueco que deja una tabulación (por ejemplo, los puntos de un índice).</summary>
public enum TabLeader
{
    None,
    Dot,
    Hyphen,
    Underscore,
    MiddleDot,
}

/// <summary>Posición de tabulación, en puntos desde el borde izquierdo del texto (sin la sangría).</summary>
public sealed record TabStop(double Position, TabAlignment Alignment = TabAlignment.Left, TabLeader Leader = TabLeader.None);
