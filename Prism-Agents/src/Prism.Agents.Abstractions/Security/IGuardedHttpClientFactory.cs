namespace Prism.Agents.Security;

/// <summary>The only way the runtime and its adapters obtain an <see cref="HttpClient"/> for a destination that a model, a tool's argument or a
/// tenant's settings chose (design 06, section 8; SEC-11). Every connection a client makes, those of redirects included, is checked by the
/// outbound guard: the name is resolved once, an address that is not public is refused unless its host is allowed, and the connection is
/// made to the address that was checked. Every client has a timeout (NFR-REL-3). A refusal is an <see cref="OutboundBlockedException"/>.</summary>
public interface IGuardedHttpClientFactory
{
    /// <summary>A client for one purpose, such as a tool's name. The clients share one guarded handler; disposing of one does not close it.</summary>
    /// <param name="purpose">What the client is for.</param>
    /// <returns>The client.</returns>
    HttpClient CreateClient(string purpose);

    /// <summary>A client for one purpose with what a connection of the operator's configuration allows beyond the guard's settings: plain
    /// <c>http</c> to its own host (NFR-SEC-1: a plain-text connection needs a setting on that connection). A redirect from https to http is
    /// still refused, and every other rule of the guard holds. A factory that cannot honour the options refuses them, rather than ignore them.</summary>
    /// <param name="purpose">What the client is for.</param>
    /// <param name="client">What the connection allows.</param>
    /// <returns>The client.</returns>
    /// <exception cref="NotSupportedException">The factory cannot honour the options.</exception>
    HttpClient CreateClient(string purpose, OutboundClientOptions client)
    {
        ArgumentNullException.ThrowIfNull(client);
        return client.PlainHttpHosts.Count == 0
            ? CreateClient(purpose)
            : throw new NotSupportedException($"{GetType().Name} cannot allow plain http to a connection's own host; use the guarded client factory of AddPrismAgents.");
    }

    /// <summary>The limits the clients apply.</summary>
    OutboundHttpOptions Options { get; }
}
