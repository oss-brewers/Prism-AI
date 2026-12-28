using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Prism.Studio.Infrastructure.Security;
using Prism.Studio.Telemetry;

namespace Prism.Studio.Planes.Http;

/// <summary>What a call is, for its time limit and whether it is tried again (L06, section 4).</summary>
public enum PlaneCallKind
{
    /// <summary>A read: the read time limit; tried again.</summary>
    Read,

    /// <summary>A write: the write time limit; tried again only when it carries an idempotency key.</summary>
    Write,

    /// <summary>A stream: no time limit once it has answered, never tried again, and outside the limit of concurrent calls.</summary>
    Stream,
}

/// <summary>The one way a plane's call reaches its component over HTTP (L06, sections 2.2 and 4): the component's address, a service token of the
/// principal for the component's audience in <c>Authorization</c>, <c>traceparent</c>, the time limit of the kind of call, retries of reads and of
/// writes that carry an idempotency key, a limit of the calls in flight, and the plane's circuit. A component's refusal becomes Studio's error with
/// the component's code kept.</summary>
public sealed partial class PlaneTransport : IDisposable
{
    /// <summary>The header of an idempotency key, as Prism-Agents and Prism AI Workflow read it.</summary>
    public const string IdempotencyHeader = "Idempotency-Key";
    private readonly IServiceTokenSource _tokens;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly HttpClient _client;
    private readonly SemaphoreSlim _inFlight;

    /// <summary>Makes the transport of one plane.</summary>
    /// <param name="component">The component: <c>prism-gateway</c>, <c>prism-agents</c> or <c>prism-workflow</c>.</param>
    /// <param name="options">The plane's settings.</param>
    /// <param name="http">The process's handler.</param>
    /// <param name="tokens">The source of service tokens.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">The log.</param>
    public PlaneTransport(string component, HttpPlaneOptions options, HttpPlaneHandler http, IServiceTokenSource tokens, TimeProvider time, ILogger logger)
    {
        ArgumentException.ThrowIfNullOrEmpty(component);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(http);
        Component = component;
        Options = options;
        _tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _client = new HttpClient(http.Handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        _inFlight = new SemaphoreSlim(Math.Max(1, options.MaxConcurrentCalls));
        Breaker = new PlaneBreaker(Math.Max(1, options.BreakerFailures), options.BreakerOpenFor, time);
    }

    /// <summary>The component, which is also the audience of its tokens.</summary>
    public string Component { get; }

    /// <summary>The plane's circuit.</summary>
    public PlaneBreaker Breaker { get; }

    /// <summary>The plane's settings.</summary>
    public HttpPlaneOptions Options { get; }

    /// <summary>Now, by the transport's clock.</summary>
    public DateTimeOffset Now => _time.GetUtcNow();

    /// <inheritdoc />
    public void Dispose()
    {
        _client.Dispose();
        _inFlight.Dispose();
    }

    /// <summary>Sends a request as the principal and answers the component's response, whatever its status but a server error (501 apart), which is
    /// counted against the circuit and, for a call that may be repeated, tried again. A response the caller does not read to its end is the caller's
    /// to dispose.</summary>
    /// <param name="by">Who the call is for: the token carries their workspace, subject, groups and the permissions mapped for the component.</param>
    /// <param name="make">Makes the request, with a path relative to the component's root; called again for each try.</param>
    /// <param name="kind">The kind of call.</param>
    /// <param name="idempotencyKey">The write's idempotency key, which makes it safe to repeat; null for none.</param>
    /// <param name="ct">Cancels the call.</param>
    public async Task<HttpResponseMessage> SendAsync(Principal by, Func<HttpRequestMessage> make, PlaneCallKind kind, string? idempotencyKey, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(make);
        if (!Breaker.TryEnter())
        {
            throw Unavailable("it has failed repeatedly and its circuit is open; it is tried again shortly");
        }

        var limited = kind != PlaneCallKind.Stream;
        if (limited && !await _inFlight.WaitAsync(TimeSpan.Zero, ct))
        {
            // The circuit's try, if this was one, is given back: nothing reached the component.
            Breaker.Succeeded();
            throw Unavailable($"{Options.MaxConcurrentCalls} calls already wait on it");
        }

        try
        {
            var repeatable = kind == PlaneCallKind.Read || (kind == PlaneCallKind.Write && idempotencyKey is not null);
            var tries = repeatable ? 1 + Math.Max(0, Options.Retries) : 1;
            for (var attempt = 1; ; attempt++)
            {
                var timeout = kind switch
                {
                    PlaneCallKind.Read => Options.ReadTimeout,
                    PlaneCallKind.Write => Options.WriteTimeout,
                    _ => Options.ReadTimeout,
                };
                using var request = make();
                var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(timeout);
                string failure;
                try
                {
                    request.RequestUri = new Uri(Options.Root, request.RequestUri!.OriginalString.TrimStart('/'));
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await _tokens.MintAsync(by, Component, ct));
                    if (idempotencyKey is not null)
                    {
                        request.Headers.TryAddWithoutValidation(IdempotencyHeader, idempotencyKey);
                    }

                    if (Activity.Current is { } activity && !request.Headers.Contains("traceparent"))
                    {
                        request.Headers.TryAddWithoutValidation("traceparent", activity.Id);
                    }

                    var completion = kind == PlaneCallKind.Stream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead;
                    var response = await _client.SendAsync(request, completion, limit.Token);
                    var status = (int)response.StatusCode;
                    if (status < 500 || status == 501)
                    {
                        // A stream has no time limit once it has answered: the limit ends with this call.
                        Breaker.Succeeded();
                        return response;
                    }

                    failure = $"it answered {status}";
                    response.Dispose();
                }
                catch (HttpRequestException exception)
                {
                    failure = exception.HttpRequestError == HttpRequestError.Unknown ? "it could not be reached" : $"it could not be reached ({exception.HttpRequestError})";
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    failure = $"it did not answer in {timeout.TotalSeconds:0.#} seconds";
                }
                finally
                {
                    limit.Dispose();
                }

                if (attempt >= tries)
                {
                    Breaker.Failed();
                    LogUnavailable(_logger, Component, failure);
                    throw Unavailable(failure);
                }

                var backoff = Options.RetryDelay * Math.Pow(2, attempt - 1) * (0.5 + (RandomNumberGenerator.GetInt32(1000) / 1000.0));
                await Task.Delay(backoff, _time, ct);
            }
        }
        finally
        {
            if (limited)
            {
                _inFlight.Release();
            }
        }
    }

    /// <summary>Sends a request and reads its answer as JSON; a status that is not a success throws the component's error.</summary>
    public async Task<JsonElement> JsonAsync(Principal by, Func<HttpRequestMessage> make, PlaneCallKind kind, string? permission, CancellationToken ct,
        string? idempotencyKey = null)
    {
        using var response = await SendAsync(by, make, kind, idempotencyKey, ct);
        await EnsureAsync(response, permission, ct);
        return await ReadAsync(response, ct);
    }

    /// <summary>Sends a request and reads its answer as JSON; null for a 404, and a status that is otherwise not a success throws.</summary>
    public async Task<JsonElement?> JsonOrNullAsync(Principal by, Func<HttpRequestMessage> make, PlaneCallKind kind, string? permission, CancellationToken ct)
    {
        using var response = await SendAsync(by, make, kind, null, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        await EnsureAsync(response, permission, ct);
        return await ReadAsync(response, ct);
    }

    /// <summary>Sends a request whose answer has no body that the plane reads.</summary>
    public async Task ExecuteAsync(Principal by, Func<HttpRequestMessage> make, PlaneCallKind kind, string? permission, CancellationToken ct, string? idempotencyKey = null)
    {
        using var response = await SendAsync(by, make, kind, idempotencyKey, ct);
        await EnsureAsync(response, permission, ct);
    }

    /// <summary>Throws the error a response that is not a success says (L06, section 4).</summary>
    public async Task EnsureAsync(HttpResponseMessage response, string? permission, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        string? text = null;
        try
        {
            text = await response.Content.ReadAsStringAsync(ct);
        }
        catch (HttpRequestException)
        {
            // A body that cannot be read: the status decides.
        }

        throw ComponentProblems.Translate(Component, (int)response.StatusCode, text, permission);
    }

    /// <summary>A request with a JSON body, in the components' Web form.</summary>
    public static HttpRequestMessage Request(HttpMethod method, string path, object? body = null, JsonSerializerOptions? json = null)
    {
        var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (body is not null)
        {
            request.Content = body is JsonElement element
                ? new StringContent(element.GetRawText(), System.Text.Encoding.UTF8, "application/json")
                : JsonContent.Create(body, body.GetType(), options: json ?? Wire.Web);
        }

        return request;
    }

    /// <summary>A failure of the plane: the component unreachable, slow, failing or refused by the circuit.</summary>
    public PlaneException Unavailable(string why) =>
        new(StudioErrors.Create(StudioErrors.PlaneUnavailable, $"The {Plane} plane ({Component}) is unavailable: {why}.") with
        {
            Details = new Dictionary<string, string>(StringComparer.Ordinal) { ["component"] = Component, ["plane"] = Plane },
        });

    /// <summary>The plane's name.</summary>
    public string Plane => Component switch
    {
        Components.Gateway => "model",
        Components.Agents => "agent",
        Components.Workflow => "run",
        _ => Component,
    };

    /// <summary>Whether the component answers its readiness (L06, section 8). Over HTTP none of the three publishes its version, so the version is
    /// unknown and is not held against it.</summary>
    public async ValueTask<PlaneHealth> CheckAsync(CancellationToken ct)
    {
        if (Breaker.IsOpen)
        {
            return new PlaneHealth(false, null, true) { Detail = $"{Component} has failed repeatedly; the plane's circuit is open." };
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Options.ReadTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Options.Health);
            using var response = await _client.SendAsync(request, limit.Token);
            return response.IsSuccessStatusCode
                ? new PlaneHealth(true, null, true) { Detail = $"{Component} answers at its address; it does not publish its version over HTTP." }
                : new PlaneHealth(false, null, true) { Detail = $"{Component} answered {(int)response.StatusCode} to its readiness check." };
        }
        catch (HttpRequestException)
        {
            return new PlaneHealth(false, null, true) { Detail = $"{Component} could not be reached at its address." };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new PlaneHealth(false, null, true) { Detail = $"{Component} did not answer its readiness check in time." };
        }
    }

    /// <summary>A member's call with its span and its count (L11, section 5): the plane, the operation, the binding and the outcome; never an
    /// argument.</summary>
    public async ValueTask<T> CallAsync<T>(Func<Task<T>> call, [CallerMemberName] string operation = "")
    {
        ArgumentNullException.ThrowIfNull(call);
        using var span = Begin(operation);
        try
        {
            var result = await call();
            Count(operation, StudioInstruments.Ok);
            return result;
        }
        catch (PlaneException exception)
        {
            span.Fail(exception.Error.Code);
            Count(operation, exception.Error.Code);
            throw;
        }
    }

    /// <summary>A member's call without a result.</summary>
    public async ValueTask CallAsync(Func<Task> call, [CallerMemberName] string operation = "")
    {
        ArgumentNullException.ThrowIfNull(call);
        await CallAsync(async () =>
        {
            await call();
            return true;
        }, operation);
    }

    private Activity? Begin(string operation)
    {
        var span = StudioTelemetry.Start(StudioTelemetry.Planes, "studio.plane.call", ActivityKind.Client);
        span?.SetTag(StudioInstruments.PlaneAttribute, Component);
        span?.SetTag(StudioInstruments.OperationAttribute, Operation(operation));
        span?.SetTag("prism.studio.binding", "http");
        return span;
    }

    private void Count(string operation, string outcome) =>
        StudioInstruments.PlaneCalls.Add(1, new(StudioInstruments.PlaneAttribute, Component), new(StudioInstruments.OperationAttribute, Operation(operation)),
            new(StudioInstruments.OutcomeAttribute, outcome));

    // GetRunAsync → get_run: the operation as a bounded, stable name.
    internal static string Operation(string member)
    {
        var name = member.EndsWith("Async", StringComparison.Ordinal) ? member[..^5] : member;
        var text = new System.Text.StringBuilder(name.Length + 4);
        foreach (var c in name)
        {
            if (char.IsUpper(c) && text.Length > 0)
            {
                text.Append('_');
            }

            text.Append(char.ToLowerInvariant(c));
        }

        return text.ToString();
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return default;
        }

        var text = await response.Content.ReadAsStringAsync(ct);
        return text.Length == 0 ? default : JsonElement.Parse(text);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The plane of {Component} is unavailable: {Reason}")]
    private static partial void LogUnavailable(ILogger logger, string component, string reason);
}

/// <summary>The components and the audiences of their tokens.</summary>
public static class Components
{
    /// <summary>Prism Gateway.</summary>
    public const string Gateway = "prism-gateway";

    /// <summary>Prism-Agents.</summary>
    public const string Agents = "prism-agents";

    /// <summary>Prism AI Workflow.</summary>
    public const string Workflow = "prism-workflow";
}

/// <summary>The JSON forms of the wire.</summary>
internal static class Wire
{
    /// <summary>The Web defaults, nulls left out: Prism-Agents' and Prism AI Workflow's form, and Prism Gateway's of quotas and usage.</summary>
    public static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    /// <summary>A string property, or null.</summary>
    public static string? Str(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>A number property, or null.</summary>
    public static long? Long(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;

    /// <summary>A decimal property, or null.</summary>
    public static decimal? Dec(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number) ? number : null;

    /// <summary>A Boolean property, or false.</summary>
    public static bool Bool(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    /// <summary>A property of any kind, or an undefined element.</summary>
    public static JsonElement Prop(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    /// <summary>The items of an array property, or none.</summary>
    public static IEnumerable<JsonElement> Items(this JsonElement element, string name) =>
        element.Prop(name) is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray() : [];

    /// <summary>A time property, or null.</summary>
    public static DateTimeOffset? Time(this JsonElement element, string name) =>
        element.Str(name) is { } text && DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    /// <summary>A duration property in .NET's form, or null.</summary>
    public static TimeSpan? Span(this JsonElement element, string name) =>
        element.Str(name) is { } text && TimeSpan.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var span) ? span : null;

    /// <summary>The strings of an array property, or null when it is absent or null.</summary>
    public static IReadOnlyList<string>? Strings(this JsonElement element, string name) =>
        element.Prop(name) is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList() : null;

    /// <summary>A string escaped as one segment of a path.</summary>
    public static string Seg(string value) => Uri.EscapeDataString(value);

    /// <summary>A camel-case wire name in Pascal case, as Studio's statuses are spelt (<c>waitingForApproval</c> → <c>WaitingForApproval</c>).</summary>
    public static string Pascal(string? value) =>
        string.IsNullOrEmpty(value) ? string.Empty : char.ToUpperInvariant(value[0]) + value[1..];
}
