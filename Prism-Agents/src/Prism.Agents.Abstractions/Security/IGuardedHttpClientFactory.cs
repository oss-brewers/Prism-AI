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

    /// <summary>The limits the clients apply.</summary>
    OutboundHttpOptions Options { get; }
}
