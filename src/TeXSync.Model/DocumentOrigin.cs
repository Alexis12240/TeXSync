namespace TeXSync.Model;

/// <summary>De dónde salió el PDF del que se dedujo un documento. Solo es para contarlo: no se guarda con él.</summary>
/// <param name="IsLatex">Lo hizo LaTeX.</param>
/// <param name="Drawings">Los dibujos hechos en el propio LaTeX, como los de TikZ, que han quedado como imagen.</param>
public sealed record DocumentOrigin(bool IsLatex, int Drawings = 0);
