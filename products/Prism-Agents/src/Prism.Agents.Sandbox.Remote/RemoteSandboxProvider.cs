using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;
using Prism.Gateway.Hosting;

namespace Prism.Agents.Sandbox.Remote;

/// <summary>The remote sandbox provider (design 10, section 8; SBX-13), adapted from Prism-RAG's <c>RemoteSandbox</c>: it sends executions to
/// an executor on another machine over the remote sandbox protocol (<c>docs/sandbox-protocol.md</c>), so that untrusted code stays off the
/// machines that hold tenant data and credentials. Every connection is made by a client of the outbound guard
/// (<see cref="IGuardedHttpClientFactory"/>), with the executor's bearer token from the host's secret provider, over TLS, which authenticates
/// the executor to the provider as the token authenticates the provider to the executor.</summary>
/// <remarks>The provider asks the executor what it offers (<c>GET /capabilities</c>) before its first sandbox and every
/// <see cref="RemoteSandboxOptions.CapabilitiesLifetime"/>, and speaks 1.1 to an executor of 1.1 or later. An executor that answers 404 speaks
/// 1.0 and is refused unless <see cref="RemoteSandboxOptions.AllowProtocol10"/> is set, and then it is declared with fewer capabilities. The
/// level is the executor's claim, at most <see cref="RemoteSandboxOptions.TrustedIsolation"/>. A request that needs what the executor lacks is
/// refused before anything is sent. An execution is sent once: a connection lost during it, or an answer that does not come, is a failure of the
/// execution and is never retried, since the code may have run; the health and capabilities calls are retried.</remarks>
public sealed class RemoteSandboxProvider : ISandboxProvider, IDisposable
{
    /// <summary>The provider's id, which <c>Prism:Agents:Sandbox:Provider</c> names.</summary>
    public const string ProviderId = "remote";

    /// <summary>The purpose of the guarded clients the provider takes.</summary>
    public const string ClientPurpose = "sandbox:remote";

    private static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(5);
    private readonly RemoteSandboxOptions _options;
    private readonly IGuardedHttpClientFactory _clients;
    private readonly ISecretProvider? _secrets;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly HttpClient _client;
    private readonly SemaphoreSlim _negotiating = new(1, 1);
    private readonly SandboxProviderDescriptor _configured;
    private readonly Uri _root;
    private volatile RemoteExecutor? _executor;
    private volatile Tuple<string, DateTimeOffset>? _token;
    private int _warnedOfTrust;

    /// <summary>Creates the provider.</summary>
    /// <param name="options">The settings; refused when invalid.</param>
    /// <param name="clients">The outbound guard's clients.</param>
    /// <param name="secrets">The host's secret provider, which holds the token; needed when <see cref="RemoteSandboxOptions.TokenSecret"/> is set.</param>
    /// <param name="timeProvider">The clock; the system's when null.</param>
    /// <param name="logger">Where warnings go.</param>
    public RemoteSandboxProvider(RemoteSandboxOptions options, IGuardedHttpClientFactory clients, ISecretProvider? secrets = null, TimeProvider? timeProvider = null,
        ILogger<RemoteSandboxProvider>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(clients);
        var errors = RemoteSandboxOptionsValidator.Collect(options);
        if (options.TokenSecret is not null && secrets is null)
        {
            errors = [.. errors, new ConfigurationError(AgentErrorCodes.ConfigurationInvalid, $"{RemoteSandboxOptions.SectionName}:TokenSecret",
                "A token secret is named and no secret provider is registered.", "Register the host's secret provider, such as with AddPrismGateway().")];
        }

        if (errors.Count > 0)
        {
            throw new AgentConfigurationException(errors);
        }

        _options = options;
        _clients = clients;
        _secrets = secrets;
        _time = timeProvider ?? TimeProvider.System;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
        _root = options.Url!.AbsoluteUri.EndsWith('/') ? options.Url : new Uri(options.Url.AbsoluteUri + "/");
        _client = CreateClient();
        _configured = new SandboxProviderDescriptor
        {
            Id = ProviderId,
            Languages = [.. options.Languages.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.ToLowerInvariant())],
            Capabilities = SandboxCapabilities.FileInput | SandboxCapabilities.FileOutput | SandboxCapabilities.Sessions | SandboxCapabilities.StreamedFiles
                | SandboxCapabilities.NetworkAllowList,
            ConfiguredIsolation = options.TrustedIsolation,
            Endpoint = _root.GetLeftPart(UriPartial.Authority),
        };
    }

    /// <summary>What the provider declares: what the executor said of itself once it has been asked, and the most protocol 1.1 can carry, with
    /// the configured languages, before.</summary>
    public SandboxProviderDescriptor Descriptor => _executor?.Descriptor ?? _configured;

    /// <summary>The settings.</summary>
    public RemoteSandboxOptions Options => _options;

    internal Uri Root => _root;

    // A client of the purpose sandbox:remote, allowed plain http to the executor's own host when the operator set AllowPlainHttp (WP-9.4, R-16).
    private HttpClient CreateClient() => _options.AllowPlainHttp && _root.Scheme == Uri.UriSchemeHttp
        ? _clients.CreateClient(ClientPurpose, new OutboundClientOptions { PlainHttpHosts = [_root.IdnHost] })
        : _clients.CreateClient(ClientPurpose);

    internal TimeProvider Time => _time;

    internal HttpClient Client => _client;

    /// <inheritdoc />
    public async ValueTask<SandboxIsolation> ProbeIsolationAsync(CancellationToken ct) => (await NegotiateAsync(ct)).Level;

    /// <inheritdoc />
    public async ValueTask<ISandbox> AcquireAsync(SandboxSpec spec, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var executor = await NegotiateAsync(ct);
        Check(spec, executor);
        if (!executor.Sessions)
        {
            return new RemoteSandbox(this, executor, spec, sessionId: null, executor.Level, executor.ImageDigest, isNew: true);
        }

        var sessionId = RemoteProtocol.SessionIdOf(spec.Tenant, spec.Session);
        var limits = RemoteProtocol.LimitsOf(spec.Limits, spec.Limits.WallClock);
        var open = new OpenSessionMessage
        {
            Language = spec.Language,
            TimeoutMs = limits.TimeoutMs!.Value,
            MemoryBytes = limits.MemoryBytes,
            Limits = limits with { TimeoutMs = null, MemoryBytes = null },
            Network = NetworkOf(spec.Network),
            IdleSeconds = Seconds(spec.IdleLimit),
            MinimumIsolation = RemoteProtocol.NameOf(spec.MinimumIsolation),
        };
        var answer = await SendAsync<OpenSessionAnswer>(HttpMethod.Post, $"sessions/{sessionId}", JsonContent.Create(open, options: RemoteProtocol.Json), retry: false, ct);
        var level = Trusted(RemoteProtocol.LevelOf(answer.Isolation ?? RemoteProtocol.NameOf(executor.Claimed)));
        if (!level.Satisfies(spec.MinimumIsolation))
        {
            throw TooLow(spec.MinimumIsolation, level);
        }

        return new RemoteSandbox(this, executor, spec, sessionId, level, answer.ImageDigest ?? executor.ImageDigest, answer.IsNew);
    }

    /// <inheritdoc />
    public async ValueTask<SandboxHealth> CheckHealthAsync(CancellationToken ct)
    {
        try
        {
            var answer = await SendAsync<HealthAnswer>(HttpMethod.Get, "health", null, retry: true, ct);
            return SandboxHealth.Ok with { Description = $"The executor runs {string.Join(", ", answer.Languages ?? [])}." };
        }
        catch (Exception exception) when (exception is PortException or AgentException && !ct.IsCancellationRequested)
        {
            return new SandboxHealth(false, $"The executor cannot serve: {exception.Message}");
        }
    }

    /// <inheritdoc />
    public async ValueTask<bool> EndSessionAsync(TenantId tenant, SessionId session, CancellationToken ct)
    {
        var executor = await NegotiateAsync(ct);
        if (!executor.Sessions)
        {
            return false;
        }

        var answer = await SendAsync<EndSessionAnswer>(HttpMethod.Delete, $"sessions/{RemoteProtocol.SessionIdOf(tenant, session)}", null, retry: true, ct);
        return answer.Ended;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _client.Dispose();
        _negotiating.Dispose();
    }

    /// <summary>What the executor said of itself, asked again when it is older than its lifetime.</summary>
    internal async ValueTask<RemoteExecutor> NegotiateAsync(CancellationToken ct)
    {
        if (_executor is { } known && _time.GetUtcNow() - known.At < _options.CapabilitiesLifetime)
        {
            return known;
        }

        await _negotiating.WaitAsync(ct);
        try
        {
            if (_executor is { } again && _time.GetUtcNow() - again.At < _options.CapabilitiesLifetime)
            {
                return again;
            }

            var executor = await AskAsync(ct);
            _executor = executor;
            return executor;
        }
        finally
        {
            _negotiating.Release();
        }
    }

    /// <summary>Sends a request and reads its answer, mapping a refusal to the port's errors; the health, capabilities and file calls may be
    /// retried, an execution never.</summary>
    internal async Task<T> SendAsync<T>(HttpMethod method, string path, HttpContent? content, bool retry, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var request = await RequestAsync(method, path, content, ct);
            try
            {
                using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                await EnsureAsync(response, path, execution: false, ct);
                return await ReadAsync<T>(response, _clients.Options.MaxResponseBytes, path, ct);
            }
            catch (Exception exception) when (retry && attempt < 3 && Transient(exception) && !ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), _time, ct);
            }
            catch (HttpRequestException exception)
            {
                throw new TransientPortException($"The executor could not be reached at {_root.Host} ({exception.HttpRequestError}).", exception);
            }
            catch (TaskCanceledException exception) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutPortException($"The executor at {_root.Host} did not answer within {_client.Timeout.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s.", exception);
            }
        }
    }

    /// <summary>A request to the executor, with the version and the token.</summary>
    internal async ValueTask<HttpRequestMessage> RequestAsync(HttpMethod method, string path, HttpContent? content, CancellationToken ct)
    {
        var request = new HttpRequestMessage(method, new Uri(_root, path)) { Content = content };
        request.Headers.Add(RemoteProtocol.VersionHeader, RemoteProtocol.Version);
        if (await TokenAsync(ct) is { } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return request;
    }

    /// <summary>A guarded client for one execution, whose timeout is the execution's limit and the margin (design 10, section 8.3).</summary>
    internal HttpClient ExecutionClient(TimeSpan wallClock)
    {
        var client = CreateClient();
        client.Timeout = wallClock + _options.ExecutionMargin;
        return client;
    }

    /// <summary>Maps an answer that is not a success to the port's errors (protocol, section 6).</summary>
    internal async Task EnsureAsync(HttpResponseMessage response, string path, bool execution, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var (text, _) = await CappedContent.ReadAsStringAsync(response, 4096, ct);
        ErrorAnswer? error = null;
        try
        {
            error = JsonSerializer.Deserialize<ErrorAnswer>(text, RemoteProtocol.Json);
        }
        catch (JsonException)
        {
        }

        var status = ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
        var detail = error?.Error is { Length: > 0 } message ? (message.Length > 300 ? message[..300] : message) : "no detail";
        var what = $"The executor at {_root.Host} answered {status} to {path}{(error?.Code is { } code ? $" ({code})" : string.Empty)}: {detail}";
        throw response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new AuthenticationPortException(
                $"The executor at {_root.Host} refused the provider's credential ({status}); check {RemoteSandboxOptions.SectionName}:TokenSecret and the executor's callers."),
            HttpStatusCode.TooManyRequests => new ThrottledPortException($"The executor at {_root.Host} is busy; nothing ran.", response.Headers.RetryAfter?.Delta),
            HttpStatusCode.UnprocessableEntity => new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.SandboxControlUnavailable, what,
                metadata: new Dictionary<string, object?> { ["control"] = error?.Control, ["provider"] = ProviderId })),
            HttpStatusCode.ServiceUnavailable => new TransientPortException(what + " Nothing ran."),
            _ when execution && (int)response.StatusCode >= 500 => new PermanentPortException(what + " The program may have run, and it is not sent again."),
            _ when (int)response.StatusCode >= 500 => new TransientPortException(what),
            _ => new PermanentPortException(what),
        };
    }

    /// <summary>Reads a JSON answer, no larger than a bound.</summary>
    internal static async Task<T> ReadAsync<T>(HttpResponseMessage response, long maxBytes, string path, CancellationToken ct)
    {
        var (bytes, truncated) = await CappedContent.ReadAsBytesAsync(response, maxBytes, ct);
        if (truncated)
        {
            throw new PermanentPortException($"The executor's answer to {path} is larger than {maxBytes.ToString(CultureInfo.InvariantCulture)} bytes.");
        }

        try
        {
            return JsonSerializer.Deserialize<T>(bytes, RemoteProtocol.Json) ?? throw new PermanentPortException($"The executor answered nothing to {path}.");
        }
        catch (JsonException exception)
        {
            throw new PermanentPortException($"The executor's answer to {path} is not the protocol's: {exception.Message}", exception);
        }
    }

    /// <summary>A level as the provider reports it: the executor's claim, at most the level it is trusted for (SBX-3); the first claim above it is
    /// logged.</summary>
    internal SandboxIsolation Trusted(SandboxIsolation claimed)
    {
        if (claimed.Satisfies(_options.TrustedIsolation) && claimed != _options.TrustedIsolation)
        {
            if (Interlocked.Exchange(ref _warnedOfTrust, 1) == 1)
            {
                return _options.TrustedIsolation;
            }

            _logger.LogWarning("The executor at {Host} reports {Claimed}, and it is trusted for {Trusted} ({Section}:TrustedIsolation); it is reported at {Trusted}.",
                _root.Host, claimed, _options.TrustedIsolation, RemoteSandboxOptions.SectionName, _options.TrustedIsolation);
            return _options.TrustedIsolation;
        }

        return claimed;
    }

    internal static ProtocolNetwork NetworkOf(SandboxNetwork network) =>
        network.IsClosed ? new ProtocolNetwork("none", []) : new ProtocolNetwork("allowList", [.. network.Destinations.Select(d => d.ToString())]);

    internal static long Seconds(TimeSpan time) => Math.Max(1, (long)Math.Ceiling(time.TotalSeconds));

    internal static AgentException TooLow(SandboxIsolation required, SandboxIsolation available) =>
        new(AgentErrorCatalogue.Create(AgentErrorCodes.SandboxIsolationTooLow,
            $"The sandbox needs the isolation level {required}, and the remote executor gives {available}, as far as it is trusted.",
            metadata: new Dictionary<string, object?> { ["required"] = required.ToString(), ["available"] = available.ToString(), ["provider"] = ProviderId }));

    internal static AgentException ControlUnavailable(string control, string message) =>
        new(AgentErrorCatalogue.Create(AgentErrorCodes.SandboxControlUnavailable, message,
            metadata: new Dictionary<string, object?> { ["control"] = control, ["provider"] = ProviderId }));

    // A request that needs what the executor lacks is refused before anything is sent (design 10, section 8.3).
    private static void Check(SandboxSpec spec, RemoteExecutor executor)
    {
        if (!executor.Descriptor.Runs(spec.Language))
        {
            // A language the executor does not run is refused for good, as by every provider (TCK-SANDBOX; WP-9.5, G-5): a retry cannot succeed.
            throw new PermanentPortException($"The remote executor runs {string.Join(" and ", executor.Descriptor.Languages)}, not '{spec.Language}'.");
        }

        if (!executor.Level.Satisfies(spec.MinimumIsolation))
        {
            throw TooLow(spec.MinimumIsolation, executor.Level);
        }

        if (!spec.Network.IsClosed && !executor.AllowList)
        {
            throw ControlUnavailable("network.allowList", "The sandbox may reach network destinations, and the remote executor cannot enforce a list of them.");
        }

        if (executor.Version == "1.0")
        {
            return;
        }

        var above = RemoteProtocol.Above(RemoteProtocol.LimitsOf(spec.Limits, spec.Limits.WallClock), executor.Limits).ToList();
        if (above.Count > 0)
        {
            throw ControlUnavailable(above[0].Control, "The remote executor grants less than the sandbox's limits: "
                + string.Join(", ", above.Select(a => $"{a.Control} {a.Asked} above its {a.Most}")) + ".");
        }
    }

    private async Task<RemoteExecutor> AskAsync(CancellationToken ct)
    {
        var answer = await CapabilitiesAsync(ct);
        var at = _time.GetUtcNow();
        if (answer is null)
        {
            if (!_options.AllowProtocol10)
            {
                throw ControlUnavailable("protocol", $"The remote executor at {_root.Host} speaks protocol 1.0, which cannot carry the limits every execution needs (SBX-6); "
                    + $"set {RemoteSandboxOptions.SectionName}:AllowProtocol10 to accept it with a minimum of shared kernel.");
            }

            _logger.LogWarning("The remote executor at {Host} speaks protocol 1.0: it applies the time and memory limits alone and reports no isolation level ({Section}:AllowProtocol10).",
                _root.Host, RemoteSandboxOptions.SectionName);
            return new RemoteExecutor("1.0", SandboxIsolation.SharedKernel, SandboxIsolation.SharedKernel, null, Sessions: false, FileStreams: false, AllowList: false, null, null, at,
                _configured with { Capabilities = SandboxCapabilities.FileInput | SandboxCapabilities.FileOutput, ConfiguredIsolation = SandboxIsolation.SharedKernel });
        }

        if (RemoteProtocol.Parse(answer.ProtocolVersion) is not { } version || version.Major < 1 || version is { Major: 1, Minor: 0 }
            || (version.Major > 1 && !(answer.ProtocolVersions ?? []).Contains(RemoteProtocol.Version, StringComparer.Ordinal)))
        {
            throw ControlUnavailable("protocol", $"The remote executor at {_root.Host} speaks protocol '{answer.ProtocolVersion}', and this provider speaks {RemoteProtocol.Version}.");
        }

        var claimed = RemoteProtocol.LevelOf(answer.Isolation);
        var sessions = answer.Sessions;
        var capabilities = SandboxCapabilities.FileInput | SandboxCapabilities.FileOutput
            | (sessions ? SandboxCapabilities.Sessions : SandboxCapabilities.None)
            | (sessions && answer.FileStreams ? SandboxCapabilities.StreamedFiles : SandboxCapabilities.None)
            | (answer.Network?.AllowList == true ? SandboxCapabilities.NetworkAllowList : SandboxCapabilities.None);
        var languages = answer.Languages is { Count: > 0 } listed ? listed.Select(l => l.ToLowerInvariant()).ToList() : [.. _configured.Languages];
        return new RemoteExecutor(RemoteProtocol.Version, claimed, Trusted(claimed), answer.ImageDigest, sessions, sessions && answer.FileStreams, answer.Network?.AllowList == true,
            answer.Limits, answer.MaxIdleSeconds, at, _configured with { Languages = languages, Capabilities = capabilities });
    }

    // An executor of 1.0 has no capabilities route: it answers 404 there. The call is retried, as the health call is.
    private async Task<CapabilitiesAnswer?> CapabilitiesAsync(CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var request = await RequestAsync(HttpMethod.Get, "capabilities", null, ct);
            try
            {
                using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return null;
                }

                await EnsureAsync(response, "capabilities", execution: false, ct);
                return await ReadAsync<CapabilitiesAnswer>(response, _clients.Options.MaxResponseBytes, "capabilities", ct);
            }
            catch (Exception exception) when (attempt < 3 && Transient(exception) && !ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), _time, ct);
            }
            catch (HttpRequestException exception)
            {
                throw new TransientPortException($"The executor could not be reached at {_root.Host} ({exception.HttpRequestError}).", exception);
            }
            catch (TaskCanceledException exception) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutPortException($"The executor at {_root.Host} did not answer within {_client.Timeout.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s.", exception);
            }
        }
    }

    private async ValueTask<string?> TokenAsync(CancellationToken ct)
    {
        if (_options.TokenSecret is not { } name)
        {
            return null;
        }

        if (_token is { } kept && _time.GetUtcNow() - kept.Item2 < TokenLifetime)
        {
            return kept.Item1;
        }

        var value = (await _secrets!.GetAsync(new SecretReference(name), tenant: null, ct)).Reveal();
        _token = Tuple.Create(value, _time.GetUtcNow());
        return value;
    }

    private static bool Transient(Exception exception) => exception switch
    {
        HttpRequestException => true,
        TransientPortException => true,
        _ => false,
    };
}

/// <summary>What an executor said of itself, at a time (protocol, section 3.2).</summary>
/// <param name="Version">The version spoken: <c>1.0</c> or <c>1.1</c>.</param>
/// <param name="Claimed">The level it claims.</param>
/// <param name="Level">The level reported: the claim, at most the level it is trusted for.</param>
/// <param name="ImageDigest">Its image's digest, where it named one.</param>
/// <param name="Sessions">Whether it keeps sandboxes for sessions.</param>
/// <param name="FileStreams">Whether it offers the file routes.</param>
/// <param name="AllowList">Whether it enforces a network list.</param>
/// <param name="Limits">The most it grants; none for 1.0.</param>
/// <param name="MaxIdleSeconds">The longest idle limit it keeps a session for.</param>
/// <param name="At">When it was asked.</param>
/// <param name="Descriptor">What the provider declares for it.</param>
internal sealed record RemoteExecutor(string Version, SandboxIsolation Claimed, SandboxIsolation Level, string? ImageDigest, bool Sessions, bool FileStreams, bool AllowList,
    ProtocolLimits? Limits, long? MaxIdleSeconds, DateTimeOffset At, SandboxProviderDescriptor Descriptor);
