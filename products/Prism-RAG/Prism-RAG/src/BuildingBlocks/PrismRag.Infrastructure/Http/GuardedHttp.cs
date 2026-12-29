using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Errors;
using PrismRag.Infrastructure.Resilience;

namespace PrismRag.Infrastructure.Http;

/// <summary>
/// The limits of the outbound calls of tools, nodes and connectors (NFR-SEC-010): the hosts allowed on private
/// networks, the time a call may take, the redirects it may follow and the most bytes of an answer it reads.
/// </summary>
public sealed class OutboundHttpOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Prism:Rag:Http:Outbound";

    /// <summary>True to let calls reach private, loopback and link-local addresses; for a closed deployment only.</summary>
    public bool AllowPrivateNetworks { get; set; }

    /// <summary>Hosts that may be reached although they resolve to a private address.</summary>
    public IList<string> AllowedHosts { get; } = [];

    /// <summary>How long a call may take, its redirects included.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The most redirects a call follows.</summary>
    public int MaxRedirects { get; set; } = 5;

    /// <summary>The most bytes of an answer read.</summary>
    public long MaxResponseBytes { get; set; } = 10 * 1024 * 1024;
}

/// <summary>
/// Makes the HTTP clients of tools, nodes and connectors (design document 04, section 8): every connection, those of
/// redirects included, is made to an address resolved at connection time and refused when it is private, loopback,
/// link-local or a cloud metadata address, unless the host is allowed. A tool never makes its own client.
/// </summary>
public interface IGuardedHttpClientFactory
{
    /// <summary>A client for one purpose, such as a tool's name; it may be disposed when done.</summary>
    HttpClient CreateClient(string purpose);

    /// <summary>The limits the clients apply.</summary>
    OutboundHttpOptions Options { get; }
}

/// <inheritdoc cref="IGuardedHttpClientFactory"/>
/// <param name="clients">The host's client factory, which holds the guarded client's handler.</param>
/// <param name="options">The limits.</param>
public sealed class GuardedHttpClientFactory(IHttpClientFactory clients, IOptions<OutboundHttpOptions> options) : IGuardedHttpClientFactory
{
    /// <summary>The name of the guarded client in the host's client factory.</summary>
    public const string ClientName = "prism.rag.outbound";

    /// <inheritdoc />
    public OutboundHttpOptions Options { get; } = (options ?? throw new ArgumentNullException(nameof(options))).Value;

    /// <inheritdoc />
    public HttpClient CreateClient(string purpose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        var client = clients.CreateClient(ClientName);
        client.Timeout = Options.Timeout;
        return client;
    }

    /// <summary>The handler of the guarded client: connections checked by the SSRF guard, redirects followed within the limit.</summary>
    public static SocketsHttpHandler CreateHandler(OutboundHttpOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var guard = new ProviderHttpOptions { AllowPrivateNetworks = options.AllowPrivateNetworks };
        foreach (var host in options.AllowedHosts)
        {
            guard.AllowedHosts.Add(host);
        }

        var handler = new SsrfGuard(guard, "a tool or a node", OutboundHttpOptions.Section).CreatePrimaryHandler();
        handler.AllowAutoRedirect = options.MaxRedirects > 0;
        handler.MaxAutomaticRedirections = Math.Max(1, options.MaxRedirects);
        handler.AutomaticDecompression = DecompressionMethods.All;
        return handler;
    }
}

/// <summary>Reads answers within a limit.</summary>
public static class CappedContent
{
    /// <summary>The body of an answer as text, at most <paramref name="maxBytes"/> of it, and whether it was cut.</summary>
    public static async Task<(string Text, bool Truncated)> ReadAsStringAsync(HttpResponseMessage response, long maxBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            var buffer = new byte[maxBytes + 1];
            var read = 0;
            while (read < buffer.Length)
            {
                var count = await stream.ReadAsync(buffer.AsMemory(read), cancellationToken).ConfigureAwait(false);
                if (count == 0)
                {
                    break;
                }

                read += count;
            }

            var truncated = read > maxBytes;
            var encoding = response.Content.Headers.ContentType?.CharSet is { Length: > 0 } charset && TryEncoding(charset) is { } named ? named : System.Text.Encoding.UTF8;
            return (encoding.GetString(buffer, 0, (int)Math.Min(read, maxBytes)), truncated);
        }
    }

    private static System.Text.Encoding? TryEncoding(string name)
    {
        try
        {
            return System.Text.Encoding.GetEncoding(name.Trim('"'));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}

/// <summary>The registration of the guarded clients.</summary>
public static class GuardedHttpServiceCollectionExtensions
{
    /// <summary>Adds <see cref="IGuardedHttpClientFactory"/> with its options from <see cref="OutboundHttpOptions.Section"/>.</summary>
    public static IServiceCollection AddGuardedHttp(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        // Called by the telemetry and by the Agents module: once is enough, and twice would add the user agent twice.
        if (services.Any(descriptor => descriptor.ServiceType == typeof(GuardedHttpRegistered)))
        {
            return services;
        }

        services.AddSingleton<GuardedHttpRegistered>();
        services.AddOptions<OutboundHttpOptions>().Bind(configuration.GetSection(OutboundHttpOptions.Section));
        services.AddHttpClient(GuardedHttpClientFactory.ClientName, client => client.DefaultRequestHeaders.UserAgent.ParseAdd("PrismRag/1.0"))
            .ConfigurePrimaryHttpMessageHandler(provider => GuardedHttpClientFactory.CreateHandler(provider.GetRequiredService<IOptions<OutboundHttpOptions>>().Value))

            // The hosts' standard resilience would send a tool's POST again after a failure or its 10-second attempt
            // limit, under the tool's own timeout: a call is made once, and its caller decides what a failure means.
            .RemoveAllResilienceHandlers()

            // The factory's loggers write each request's address, and some services put a credential in it (a
            // Telegram bot's token is part of the path): the guarded calls are not logged by address.
            .RemoveAllLoggers();
        services.TryAddSingleton<IGuardedHttpClientFactory, GuardedHttpClientFactory>();
        return services;
    }

    /// <summary>Marks a service collection in which the guarded clients are registered.</summary>
    private sealed class GuardedHttpRegistered;

    /// <summary>The port exception an outbound call's failure is.</summary>
    public static PortException Failure(Exception failure, string what) => failure switch
    {
        PortException port => port,
        TaskCanceledException or TimeoutException => new TimeoutPortException($"{what} did not answer in time."),
        _ => new TransientPortException($"{what} could not be reached: {failure.Message}", failure),
    };
}
