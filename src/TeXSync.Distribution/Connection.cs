using System.Net;
using System.Net.Sockets;

namespace TeXSync.Distribution;

/// <summary>
/// Cómo se conecta TeXSync a Internet. Muchos sitios tienen direcciones IPv6 e IPv4, y .NET las prueba de una en una: en una red
/// que anuncia IPv6 pero no lo lleva a ninguna parte, cada una tarda unos veinte segundos en rendirse. Aquí, si una no conecta
/// enseguida, se prueba la siguiente sin soltar la anterior: gana la primera que conteste.
/// </summary>
public static class Connection
{
    internal static Route Route { get; } = new();

    /// <summary>Con qué direcciones conectarse; cambiarlo vale para las conexiones siguientes.</summary>
    public static AddressChoice Choice { get => Route.Choice; set => Route.Choice = value; }

    /// <summary>La clase de la última conexión: IPv4 o IPv6; <c>null</c> si todavía no hubo ninguna.</summary>
    public static AddressChoice? Current => Of(Route.Current);

    /// <summary>
    /// La clase que deben usar los programas de otros, como el gestor de LaTeX: la elegida a mano o, en automático, la que quedó
    /// después de dejar la otra por lenta. <c>null</c> si pueden decidirlo ellos.
    /// </summary>
    public static AddressChoice? Fixed => Route.Choice != AddressChoice.Automatic ? Route.Choice : Route.Left ? Of(Route.Current) : null;

    /// <summary>Para cada <see cref="HttpClient"/> de TeXSync.</summary>
    public static HttpMessageHandler NewHandler() => new SecondTry(Route, Route.NewHandler(), TimeSpan.FromSeconds(8));

    private static AddressChoice? Of(AddressFamily? family) => family switch
    {
        null => null,
        AddressFamily.InterNetworkV6 => AddressChoice.IPv6,
        _ => AddressChoice.IPv4,
    };

    /// <summary>La primera conexión que sale con alguna de las direcciones, en ese orden; las demás se cierran.</summary>
    /// <exception cref="SocketException">No conectó ninguna.</exception>
    internal static async Task<T> FirstAsync<T>(IEnumerable<IPAddress> addresses, Func<IPAddress, CancellationToken, Task<T>> connect, TimeSpan patience, CancellationToken token)
        where T : IDisposable
    {
        var waiting = new Queue<IPAddress>(addresses);
        var trying = new List<Task<T>>();
        Exception? problem = null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            while (waiting.Count > 0 || trying.Count > 0)
            {
                if (waiting.TryDequeue(out var address))
                {
                    trying.Add(connect(address, stop.Token));
                }

                var enough = Task.Delay(waiting.Count > 0 ? patience : Timeout.InfiniteTimeSpan, stop.Token);
                if (await Task.WhenAny([.. trying, enough]).ConfigureAwait(false) is not Task<T> ended)
                {
                    token.ThrowIfCancellationRequested();
                    continue;
                }

                trying.Remove(ended);
                if (ended.IsCompletedSuccessfully)
                {
                    return await ended.ConfigureAwait(false);
                }

                problem ??= ended.Exception?.InnerException;
            }

            token.ThrowIfCancellationRequested();
            throw problem ?? new SocketException((int)SocketError.HostNotFound);
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            foreach (var late in trying)
            {
                _ = late.ContinueWith(
                    static task =>
                    {
                        if (task.IsCompletedSuccessfully)
                        {
                            task.Result.Dispose();
                        }
                        else
                        {
                            _ = task.Exception; // Ya no importa por qué falló.
                        }
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
    }
}
