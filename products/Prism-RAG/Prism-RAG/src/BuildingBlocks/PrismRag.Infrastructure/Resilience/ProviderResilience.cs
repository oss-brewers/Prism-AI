using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;
using Polly.CircuitBreaker;
using Polly.RateLimiting;
using Polly.Timeout;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;

namespace PrismRag.Infrastructure.Resilience;

/// <summary>The resilience of the model providers' HTTP clients, under <c>Prism:Rag:Models:Http</c> (design document 07, section 9).</summary>
public sealed class ProviderHttpOptions
{
    /// <summary>The section of the options.</summary>
    public const string Section = "Prism:Rag:Models:Http";

    /// <summary>How long a call may take with its retries, until the answer's headers arrive.</summary>
    public TimeSpan TotalTimeout { get; init; } = TimeSpan.FromSeconds(180);

    /// <summary>How long one attempt may take until the answer's headers arrive.</summary>
    public TimeSpan AttemptTimeout { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>How many times a failed attempt is tried again.</summary>
    public int MaxRetries { get; init; } = 3;

    /// <summary>The first wait before a retry; it doubles, with jitter, unless the provider says how long to wait.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>The share of failed calls over <see cref="SamplingDuration"/> that opens an instance's circuit.</summary>
    public double FailureRatio { get; init; } = 0.5;

    /// <summary>The calls over <see cref="SamplingDuration"/> below which the circuit stays closed whatever fails.</summary>
    public int MinimumThroughput { get; init; } = 10;

    /// <summary>The window over which failures are counted.</summary>
    public TimeSpan SamplingDuration { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How long an open circuit refuses calls before one call probes it.</summary>
    public TimeSpan BreakDuration { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The calls of one instance at once; further calls queue.</summary>
    public int MaxConcurrency { get; init; } = 32;

    /// <summary>The calls of one instance that may queue; further calls are refused at once.</summary>
    public int QueueLimit { get; init; } = 64;

    /// <summary>Whether providers may be reached at private, loopback and link-local addresses at all; off by default.</summary>
    public bool AllowPrivateNetworks { get; init; }

    /// <summary>The hosts that may be reached although they resolve to a private address, such as a model server on the same network.</summary>
    public IList<string> AllowedHosts { get; } = [];
}

/// <summary>Stops a host at start-up when an option of the providers' resilience is out of range.</summary>
public sealed class ProviderHttpOptionsValidator : IValidateOptions<ProviderHttpOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, ProviderHttpOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();
        if (options.TotalTimeout <= TimeSpan.Zero || options.AttemptTimeout <= TimeSpan.Zero || options.AttemptTimeout > options.TotalTimeout)
        {
            failures.Add("The timeouts must be longer than zero, and an attempt no longer than the call.");
        }

        if (options.MaxRetries is < 0 or > 10 || options.RetryDelay < TimeSpan.Zero)
        {
            failures.Add("MaxRetries must be from 0 to 10, and RetryDelay not negative.");
        }

        if (options.FailureRatio is <= 0 or > 1 || options.MinimumThroughput < 2 || options.SamplingDuration < TimeSpan.FromMilliseconds(500) || options.BreakDuration < TimeSpan.FromMilliseconds(500))
        {
            failures.Add("The circuit breaker needs a failure ratio above 0 and at most 1, a minimum throughput of at least 2, and a sampling and break duration of at least half a second.");
        }

        if (options.MaxConcurrency < 1 || options.QueueLimit < 0)
        {
            failures.Add("MaxConcurrency must be at least 1, and QueueLimit not negative.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures.Select(failure => $"{ProviderHttpOptions.Section}: {failure}"));
    }
}

/// <summary>
/// The guard against requests to private addresses (design document 07, section 9): it resolves the host itself and
/// connects to the address it checked, so that a name resolving to another address later cannot slip through. It
/// refuses loopback, private, carrier-grade, link-local (with the cloud metadata address) and unique-local addresses,
/// in their IPv4, IPv6 and IPv4-mapped forms, unless private networks are allowed or the host is on the allow-list.
/// A redirect makes a new connection, which the guard checks again.
/// </summary>
public sealed class SsrfGuard(ProviderHttpOptions options, string reaching = "a model provider", string section = ProviderHttpOptions.Section)
{
    /// <summary>The primary handler of a provider's client, with the guard on every connection.</summary>
    public SocketsHttpHandler CreatePrimaryHandler() => new() { ConnectCallback = ConnectAsync, PooledConnectionLifetime = TimeSpan.FromMinutes(5) };

    /// <summary>True for an address a provider may not be reached at unless it is allowed.</summary>
    public static bool IsPrivate(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.None))
        {
            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            return bytes[0] switch
            {
                0 or 10 or 127 => true,
                100 => bytes[1] is >= 64 and <= 127,
                169 => bytes[1] == 254,
                172 => bytes[1] is >= 16 and <= 31,
                192 => bytes[1] == 168 || (bytes[1] == 0 && bytes[2] is 0 or 2),
                198 => bytes[1] is 18 or 19,
                >= 224 => true,
                _ => false,
            };
        }

        // An IPv6 address that carries an IPv4 one is judged by it (WP-9.10): the deprecated IPv4-compatible form
        // (::a.b.c.d) and the NAT64 prefixes (64:ff9b::/96, 64:ff9b:1::/48), through which a gateway would reach the
        // embedded address, such as the cloud metadata address, on the network behind it.
        var v6 = address.GetAddressBytes();
        if (v6.AsSpan(0, 12).IndexOfAnyExcept((byte)0) < 0 || (v6[0] == 0x00 && v6[1] == 0x64 && v6[2] == 0xFF && v6[3] == 0x9B && (v6.AsSpan(4, 8).IndexOfAnyExcept((byte)0) < 0 || (v6[4] == 0x00 && v6[5] == 0x01))))
        {
            return IsPrivate(new IPAddress(v6.AsSpan(12, 4)));
        }

        // The discard-only prefix (100::/64) reaches nothing on purpose.
        return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal || address.IsIPv6Multicast
            || (v6[0] == 0x01 && v6.AsSpan(1, 7).IndexOfAnyExcept((byte)0) < 0);
    }

    /// <summary>Whether the guard lets a host be reached at an address.</summary>
    public bool Allows(string host, IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(host);
        return !IsPrivate(address) || options.AllowPrivateNetworks || options.AllowedHosts.Any(allowed => string.Equals(allowed, host, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Resolves the host once and connects to the addresses the guard allows, in the order they resolved, so that the
    /// connection is made to an address that was checked; refuses the connection when none is allowed.
    /// </summary>
    public async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var host = context.DnsEndPoint.Host;
        var addresses = IPAddress.TryParse(host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        var allowed = addresses.Where(address => Allows(host, address)).ToList();
        if (allowed.Count == 0)
        {
            throw new PermanentPortException($"{host} resolves to a private address, which {reaching} may not be reached at. Add it to {section}:AllowedHosts to allow it.");
        }

        SocketException? last = null;

        // An IPv4 address written in its IPv6 form is reached over IPv4, which a socket of the IPv6 family alone cannot do.
        foreach (var address in allowed.Select(address => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address))
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            var connected = false;
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), cancellationToken).ConfigureAwait(false);
                connected = true;
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException failure)
            {
                last = failure;
            }
            finally
            {
                if (!connected)
                {
                    socket.Dispose();
                }
            }
        }

        throw last!;
    }
}

/// <summary>The state of a provider instance's circuit.</summary>
public enum ProviderCircuitState
{
    /// <summary>Calls go through.</summary>
    Closed = 0,

    /// <summary>Too many calls failed: calls are refused until the break is over.</summary>
    Open = 1,

    /// <summary>The break is over: one call probes the provider.</summary>
    HalfOpen = 2,
}

/// <summary>The health of one provider instance.</summary>
/// <param name="Instance">The instance's id.</param>
/// <param name="State">The state of its circuit.</param>
/// <param name="Since">When it took that state.</param>
public sealed record ProviderHealth(string Instance, ProviderCircuitState State, DateTimeOffset Since);

/// <summary>
/// Keeps the state of each provider instance's circuit, as its circuit breaker reports it, for the health check, the
/// system status and the gauge <c>prismrag.provider.circuit.open</c> (meter <c>PrismRag.Resilience</c>), which the
/// alert on an open provider circuit reads.
/// </summary>
public sealed class ProviderHealthTracker : IDisposable
{
    private readonly ConcurrentDictionary<string, ProviderHealth> _instances = new(StringComparer.Ordinal);
    private readonly TimeProvider _timeProvider;
    private readonly System.Diagnostics.Metrics.Meter _meter = new(Telemetry.TelemetryCatalog.ResilienceMeter);

    /// <summary>Creates the tracker and its gauge.</summary>
    /// <param name="timeProvider">Where the times come from.</param>
    public ProviderHealthTracker(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
        _meter.CreateObservableGauge(
            "prism.rag.provider.circuit.open",
            () => _instances.Values.Select(health => new System.Diagnostics.Metrics.Measurement<int>(
                health.State == ProviderCircuitState.Open ? 1 : 0,
                new KeyValuePair<string, object?>("provider_instance", health.Instance),
                new KeyValuePair<string, object?>("state", health.State switch { ProviderCircuitState.Open => "open", ProviderCircuitState.HalfOpen => "half-open", _ => "closed" }))),
            "{circuit}",
            "1 while the circuit of a model provider instance is open, 0 otherwise.");
    }

    /// <summary>Every instance a breaker has reported, by id.</summary>
    public IReadOnlyList<ProviderHealth> All => [.. _instances.Values.OrderBy(health => health.Instance, StringComparer.Ordinal)];

    /// <summary>Records a new state of an instance's circuit.</summary>
    public void Report(string instance, ProviderCircuitState state)
    {
        ArgumentException.ThrowIfNullOrEmpty(instance);
        _instances[instance] = new ProviderHealth(instance, state, _timeProvider.GetUtcNow());
    }

    /// <summary>The state of an instance's circuit, closed when nothing was reported.</summary>
    public ProviderCircuitState StateOf(string instance) => _instances.TryGetValue(instance, out var health) ? health.State : ProviderCircuitState.Closed;

    /// <inheritdoc />
    public void Dispose() => _meter.Dispose();
}

/// <summary>
/// The health of the model providers: degraded while an instance's circuit is open, never unhealthy, so that a provider
/// that is down never takes the host out of service.
/// </summary>
/// <param name="tracker">The circuits' states.</param>
public sealed class ProviderHealthCheck(ProviderHealthTracker tracker) : IHealthCheck
{
    /// <summary>The check's name.</summary>
    public const string Name = "model-providers";

    /// <inheritdoc />
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var open = tracker.All.Where(health => health.State != ProviderCircuitState.Closed).ToList();
        return Task.FromResult(open.Count == 0
            ? HealthCheckResult.Healthy("Every provider instance is reachable.")
            : HealthCheckResult.Degraded(
                $"{open.Count} provider instance(s) are not answering: {string.Join(", ", open.Select(health => health.Instance))}.",
                data: open.ToDictionary(health => health.Instance, health => (object)health.State.ToString())));
    }
}

/// <summary>
/// The HTTP clients of the provider instances: one named client whose handler holds a resilience pipeline per instance,
/// chosen by the instance a request is tagged with, over the guard against private addresses. The pipeline's refusals
/// leave it as the port failures a plugin knows: a timeout, an open circuit, a full queue.
/// </summary>
public sealed class ProviderHttpClients(IHttpMessageHandlerFactory handlers) : IProviderHttpClientFactory
{
    /// <summary>The name of the client the pipelines belong to.</summary>
    public const string ClientName = "prism.rag.models.provider";

    private static readonly HttpRequestOptionsKey<string> _instanceKey = new("prism.rag.provider_instance");

    /// <summary>The instance a request is tagged with, which chooses its pipeline.</summary>
    public static string InstanceOf(HttpRequestMessage request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Options.TryGetValue(_instanceKey, out var instance) ? instance : "untagged";
    }

    /// <inheritdoc />
    public HttpClient CreateClient(ProviderInstance instance, DelegatingHandler? outermost = null)
    {
        ArgumentNullException.ThrowIfNull(instance);
        HttpMessageHandler handler = new InstanceHandler(instance.Id) { InnerHandler = handlers.CreateHandler(ClientName) };
        if (outermost is not null)
        {
            outermost.InnerHandler = handler;
            handler = outermost;
        }

        // The factory's handler is pooled and lives on; the client must not dispose it.
        return new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>Tags each request with its instance, and turns the pipeline's refusals into port failures.</summary>
    private sealed class InstanceHandler(string instance) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            request.Options.Set(_instanceKey, instance);
            try
            {
                return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutRejectedException exception)
            {
                throw new TimeoutPortException("The provider did not answer in time.", exception);
            }
            catch (BrokenCircuitException exception)
            {
                throw new TransientPortException("The provider instance is not answering; its calls are paused for a while.", exception);
            }
            catch (RateLimiterRejectedException exception)
            {
                throw new ThrottledPortException("Too many calls to the provider instance are waiting.", exception.RetryAfter ?? TimeSpan.FromSeconds(1), exception);
            }
        }
    }
}

/// <summary>Registers the providers' HTTP clients with their resilience, their guard and their health.</summary>
public static class ProviderResilienceExtensions
{
    /// <summary>
    /// Registers <see cref="IProviderHttpClientFactory"/>: per instance a concurrency limit, a total timeout, retries
    /// (exponential with jitter, honouring <c>Retry-After</c>), a circuit breaker and an attempt timeout, over the guard
    /// against private addresses; the breakers report to <see cref="ProviderHealthTracker"/>, and the health check
    /// <c>model-providers</c> is degraded while a circuit is open.
    /// </summary>
    public static IServiceCollection AddProviderResilience(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<ProviderHttpOptions>().Bind(configuration.GetSection(ProviderHttpOptions.Section)).ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<ProviderHttpOptions>, ProviderHttpOptionsValidator>());
        services.TryAddSingleton<ProviderHealthTracker>();
        services.TryAddSingleton<IProviderHttpClientFactory, ProviderHttpClients>();
        services.AddHealthChecks().AddCheck<ProviderHealthCheck>(ProviderHealthCheck.Name, HealthStatus.Degraded, tags: ["providers"]);
        services.AddHttpClient(ProviderHttpClients.ClientName)
            .ConfigurePrimaryHttpMessageHandler(provider => new SsrfGuard(provider.GetRequiredService<IOptions<ProviderHttpOptions>>().Value).CreatePrimaryHandler())
            .AddResilienceHandler("provider", (builder, context) =>
            {
                var options = context.ServiceProvider.GetRequiredService<IOptions<ProviderHttpOptions>>().Value;
                var tracker = context.ServiceProvider.GetRequiredService<ProviderHealthTracker>();
                var instance = context.InstanceName;
                builder
                    .AddConcurrencyLimiter(options.MaxConcurrency, options.QueueLimit)
                    .AddTimeout(options.TotalTimeout)
                    .AddRetry(new HttpRetryStrategyOptions
                    {
                        MaxRetryAttempts = Math.Max(options.MaxRetries, 1),
                        ShouldHandle = options.MaxRetries == 0 ? static _ => PredicateResult.False() : new HttpRetryStrategyOptions().ShouldHandle,
                        BackoffType = DelayBackoffType.Exponential,
                        UseJitter = true,
                        Delay = options.RetryDelay,
                        ShouldRetryAfterHeader = true,
                    })
                    .AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
                    {
                        FailureRatio = options.FailureRatio,
                        MinimumThroughput = options.MinimumThroughput,
                        SamplingDuration = options.SamplingDuration,
                        BreakDuration = options.BreakDuration,
                        OnOpened = _ =>
                        {
                            tracker.Report(instance, ProviderCircuitState.Open);
                            return default;
                        },
                        OnHalfOpened = _ =>
                        {
                            tracker.Report(instance, ProviderCircuitState.HalfOpen);
                            return default;
                        },
                        OnClosed = _ =>
                        {
                            tracker.Report(instance, ProviderCircuitState.Closed);
                            return default;
                        },
                    })
                    .AddTimeout(options.AttemptTimeout);
            })
            .SelectPipelineBy(_ => ProviderHttpClients.InstanceOf);
        return services;
    }
}
