namespace TeXSync.Model;

/// <summary>Las propiedades del archivo, que no se ven en sus páginas. Pasan de un formato a otro con el documento.</summary>
/// <param name="Keywords">Tal como se escribieron: cada programa las separa a su manera.</param>
public sealed record DocumentInfo(string Title = "", string Author = "", string Subject = "", string Keywords = "")
{
    public static DocumentInfo Empty { get; } = new();
}
