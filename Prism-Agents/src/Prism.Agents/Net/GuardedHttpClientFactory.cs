using System.Net;
using Microsoft.Extensions.Options;
using Prism.Agents.Security;

namespace Prism.Agents.Net;

/// <summary>The default <see cref="IGuardedHttpClientFactory"/> (design 06, section 8), adapted from Prism-RAG's <c>GuardedHttpClientFactory</c>.
/// Its clients are built over the guard's own handler, not through the host's <c>IHttpClientFactory</c>, so that no resilience a host
/// adds to every named client (<c>ConfigureHttpClientDefaults</c>) sends a tool's request twice, and no logger of that factory writes an
/// address that carries a credential. Every client has the guard's timeout and buffers at most <see cref="OutboundHttpOptions.MaxResponseBytes"/>.</summary>
internal sealed class GuardedHttpClientFactory : IGuardedHttpClientFactory, IDisposable
{
    /// <summary>The user agent of every guarded request.</summary>
    public const string UserAgent = "Prism-Agents/1.0";

    private readonly OutboundRequestHandler _handler;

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
        var guard = new OutboundGuard(options, resolve);
        _handler = new OutboundRequestHandler(guard) { InnerHandler = guard.CreateHandler() };
    }

    /// <inheritdoc />
    public OutboundHttpOptions Options { get; }

    /// <inheritdoc />
    public HttpClient CreateClient(string purpose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
#pragma warning disable RS0030 // The outbound guard is the one place a client over its handler is made (design 06, section 8).
        var client = new HttpClient(_handler, disposeHandler: false)
        {
            Timeout = Options.Timeout,
            MaxResponseContentBufferSize = Math.Min(Options.MaxResponseBytes, int.MaxValue),
        };
#pragma warning restore RS0030
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return client;
    }

    /// <inheritdoc />
    public void Dispose() => _handler.Dispose();
}
