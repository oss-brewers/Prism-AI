using System.Net;
using Microsoft.Extensions.Options;
using Prism.Agents.Security;

namespace Prism.Agents.Net;

/// <summary>The default <see cref="IGuardedHttpClientFactory"/> (design 06, section 8), adapted from Prism-RAG's <c>GuardedHttpClientFactory</c>.
/// Its clients are built over the guard's own handler, not through the host's <c>IHttpClientFactory</c>, so that no resilience a host
/// adds to every named client (<c>ConfigureHttpClientDefaults</c>) sends a tool's request twice, and no logger of that factory writes an
/// address that carries a credential. Every client has the guard's timeout and buffers at most <see cref="OutboundHttpOptions.MaxResponseBytes"/>.
/// The hosts a client may reach beyond the public rule are those of its purpose (<see cref="OutboundHttpOptions.AllowedHostsFor"/>), and the clients
/// of each set of allowances share a handler of their own.</summary>
internal sealed class GuardedHttpClientFactory : IGuardedHttpClientFactory, IDisposable
{
    /// <summary>The user agent of every guarded request.</summary>
    public const string UserAgent = "Prism-Agents/1.0";

    private readonly Func<string, CancellationToken, ValueTask<IPAddress[]>>? _resolve;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<OutboundRequestHandler>> _handlers = new(StringComparer.Ordinal);

    /// <summary>Creates the factory over the settings of <c>Prism:Agents:Http:Outbound</c>.</summary>
    /// <param name="options">The settings.</param>
    public GuardedHttpClientFactory(IOptions<PrismAgentsOptions> options)
        : this((options ?? throw new ArgumentNullException(nameof(options))).Value.Http.Outbound)
    {
    }

    /// <summary>Creates the factory over the guard's limits and, for a test, a resolver of its own.</summary>
    /// <param name="options">The limits.</param>
    /// <param name="resolve">Resolves a host name; the system's resolver when null.</param>
    public GuardedHttpClientFactory(OutboundHttpOptions options, Func<string, CancellationToken, ValueTask<IPAddress[]>>? resolve = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        Options = options;
        _resolve = resolve;
    }

    /// <inheritdoc />
    public OutboundHttpOptions Options { get; }

    /// <inheritdoc />
    public HttpClient CreateClient(string purpose) => CreateClient(purpose, new OutboundClientOptions());

    /// <inheritdoc />
    public HttpClient CreateClient(string purpose, OutboundClientOptions client)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        ArgumentNullException.ThrowIfNull(client);
        return Create(Handler(Options.AllowedHostsFor(purpose), client.PlainHttpHosts));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var handler in _handlers.Values.Where(h => h.IsValueCreated))
        {
            handler.Value.Dispose();
        }
    }

    // One handler, with its pool of connections, for each set of allowances, so that a connection made under one purpose's allow-list is never
    // reused by a client of a purpose that may not reach that host (WP-9.4, R-18): the guard checks an address only when a connection is made.
    private OutboundRequestHandler Handler(IReadOnlyCollection<string> allowed, IReadOnlyCollection<string> plain)
    {
        static string Key(IEnumerable<string> hosts) => string.Join(',', hosts.Select(h => h.Trim().TrimEnd('.').ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal));
        var key = Key(allowed) + "|" + Key(plain);
        return _handlers.GetOrAdd(key, _ => new Lazy<OutboundRequestHandler>(() =>
        {
            var guard = new OutboundGuard(Options, _resolve, allowed, plain);
            return new OutboundRequestHandler(guard) { InnerHandler = guard.CreateHandler() };
        })).Value;
    }

    private HttpClient Create(OutboundRequestHandler handler)
    {
#pragma warning disable RS0030 // The outbound guard is the one place a client over its handler is made (design 06, section 8).
        var client = new HttpClient(handler, disposeHandler: false)
        {
            Timeout = Options.Timeout,
            MaxResponseContentBufferSize = Math.Min(Options.MaxResponseBytes, int.MaxValue),
        };
#pragma warning restore RS0030
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return client;
    }
}
