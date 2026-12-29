using System.Net;

namespace TeXSync.Collaboration;

/// <summary>Por dónde va un paquete: directo a una dirección, o por una conexión web.</summary>
internal sealed record Way(IPEndPoint? Address, WebLink? Web)
{
    public Way(IPEndPoint address)
        : this(address, null)
    {
    }

    public Way(WebLink web)
        : this(null, web)
    {
    }

    /// <summary>Si es de la misma clase que otro camino.</summary>
    public bool Like(Way? other) => other is not null && (Web is null) == (other.Web is null);
}
