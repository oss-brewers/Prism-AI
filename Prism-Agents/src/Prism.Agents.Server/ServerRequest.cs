using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Server;

/// <summary>What one mapping of the routes shares: its settings and its count of open streams.</summary>
internal sealed class ServerContext(PrismAgentsServerOptions options, string prefix)
{
    public PrismAgentsServerOptions Options { get; } = options;

    /// <summary>The prefix the routes were mapped under, for the location of a run.</summary>
    public string Prefix { get; } = prefix.TrimEnd('/');

    public StreamLimiter Streams { get; } = new(options.MaxStreamsPerCaller);
}

/// <summary>The limit on open event streams per caller of a tenant (design 11, section 9).</summary>
internal sealed class StreamLimiter(int max)
{
    private readonly ConcurrentDictionary<string, int> _open = new(StringComparer.Ordinal);

    /// <summary>A slot for one more stream, or null when the caller holds the most it may.</summary>
    public IDisposable? TryEnter(TenantId tenant, ClaimsPrincipal caller)
    {
        var key = tenant.Value + "\u001f" + ServerRequest.Actor(caller);
        var now = _open.AddOrUpdate(key, 1, (_, count) => count + 1);
        if (now <= max)
        {
            return new Slot(this, key);
        }

        Leave(key);
        return null;
    }

    /// <summary>How many streams the caller holds open now.</summary>
    public int OpenOf(TenantId tenant, ClaimsPrincipal caller) => _open.TryGetValue(tenant.Value + "\u001f" + ServerRequest.Actor(caller), out var count) ? count : 0;

    private void Leave(string key)
    {
        while (_open.TryGetValue(key, out var count))
        {
            if (count <= 1 ? _open.TryRemove(new KeyValuePair<string, int>(key, count)) : _open.TryUpdate(key, count - 1, count))
            {
                return;
            }
        }
    }

    private sealed class Slot(StreamLimiter owner, string key) : IDisposable
    {
        private int _left;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _left, 1) == 0)
            {
                owner.Leave(key);
            }
        }
    }
}

/// <summary>The request's caller, its tenant and its body.</summary>
internal static class ServerRequest
{
    private const string TenantKey = "prism.agents.tenant";

    /// <summary>The tenant the filter resolved for the request.</summary>
    public static TenantId Tenant(this HttpContext http) =>
        http.Items.TryGetValue(TenantKey, out var tenant) && tenant is TenantId id ? id : throw new InvalidOperationException("The request has no resolved tenant.");

    /// <summary>Who the caller is, as the library records it: <c>sub</c>, the name identifier, or the name.</summary>
    public static string Actor(ClaimsPrincipal? caller) =>
        caller?.FindFirst("sub")?.Value ?? caller?.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? caller?.Identity?.Name ?? "anonymous";

    /// <summary>The request's headers, first value by name, for a resolver that reads one in development.</summary>
    public static Dictionary<string, string> Headers(HttpRequest request)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, values) in request.Headers)
        {
            if (values.Count > 0 && values[0] is { } first)
            {
                headers[name] = first;
            }
        }

        return headers;
    }

    /// <summary>Resolves the caller's tenant with the host's <see cref="ITenantResolver"/> and keeps it on the request; null when it has none.</summary>
    public static async ValueTask<TenantId?> ResolveTenantAsync(HttpContext http)
    {
        var resolver = http.RequestServices.GetRequiredService<ITenantResolver>();
        var tenant = await resolver.ResolveAsync(new TenantResolutionContext(http.User, http.RequestServices) { Headers = Headers(http.Request) }, http.RequestAborted);
        if (tenant is { } resolved)
        {
            http.Items[TenantKey] = resolved;
        }

        return tenant;
    }

    /// <summary>The refusal of a request with no tenant: 401 when the caller is not authenticated, 403 otherwise, with <c>tenant.unresolved</c>.</summary>
    public static IResult Unresolved(HttpContext http) => http.User.Identity?.IsAuthenticated == true
        ? ServerProblems.From(http, AgentErrorCodes.TenantUnresolved)
        : ServerProblems.Problem(http, StatusCodes.Status401Unauthorized, AgentErrorCodes.TenantUnresolved,
            AgentErrorCatalogue.Get(AgentErrorCodes.TenantUnresolved).DefaultMessage, retryable: false);

    /// <summary>Reads the body as JSON within the limit: <c>request.too_large</c> above it, <c>request.invalid</c> when it is not JSON or is
    /// missing where it is required.</summary>
    public static async ValueTask<JsonElement?> ReadJsonAsync(HttpContext http, ServerContext server, bool required)
    {
        var max = server.Options.MaxRequestBodyBytes;
        if (http.Request.ContentLength > max)
        {
            throw TooLarge(max);
        }

        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = max;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await http.Request.Body.ReadAsync(chunk, http.RequestAborted)) > 0)
        {
            if (buffer.Length + read > max)
            {
                throw TooLarge(max);
            }

            buffer.Write(chunk, 0, read);
        }

        if (buffer.Length == 0)
        {
            return required ? throw Invalid("The request needs a JSON body.") : null;
        }

        try
        {
            using var document = JsonDocument.Parse(buffer.ToArray());
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw Invalid("The request's body is not valid JSON.");
        }
    }

    /// <summary>A body that must be a JSON object.</summary>
    public static async ValueTask<JsonElement> ReadObjectAsync(HttpContext http, ServerContext server)
    {
        var body = (await ReadJsonAsync(http, server, required: true))!.Value;
        return body.ValueKind == JsonValueKind.Object ? body : throw Invalid("The request's body must be a JSON object.");
    }

    /// <summary>A body that may be absent, and is a JSON object when present.</summary>
    public static async ValueTask<JsonElement?> ReadOptionalObjectAsync(HttpContext http, ServerContext server)
    {
        var body = await ReadJsonAsync(http, server, required: false);
        return body is null || body.Value.ValueKind == JsonValueKind.Object ? body : throw Invalid("The request's body must be a JSON object.");
    }

    /// <summary>A string member of a body, or null.</summary>
    public static string? String(JsonElement? body, string name) =>
        body is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Null => null,
                _ => throw Invalid($"'{name}' must be a string."),
            }
            : null;

    public static AgentException Invalid(string message) => new(AgentErrorCatalogue.Create(AgentErrorCodes.RequestInvalid, message));

    /// <summary>A request's identifier from the route: <c>&lt;run&gt;/&lt;step&gt;/&lt;call&gt;</c>, whose slashes a client escapes as <c>%2F</c>,
    /// which the route leaves escaped.</summary>
    public static string RequestOf(string value) => Uri.UnescapeDataString(value);

    public static RunId RunOf(string value) => RunId.TryParse(value, out var run) ? run : throw Invalid("The run is not a valid run identifier.");

    private static AgentException TooLarge(long max) =>
        new(AgentErrorCatalogue.Create(AgentErrorCodes.RequestTooLarge, $"The request's body is larger than the {max} bytes the server allows."));
}

/// <summary>The filter of every route of the package (design 11, section 9): it resolves the tenant from the credential, refuses a request with
/// none, and turns every refusal of the library into problem details. A refusal's detail is the library's message, which names nothing of a
/// resource of another tenant; an unexpected failure is logged and says nothing of its cause.</summary>
internal sealed class TenantFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        try
        {
            if (await ServerRequest.ResolveTenantAsync(http) is null)
            {
                return ServerRequest.Unresolved(http);
            }

            return await next(context);
        }
        catch (Exception exception) when (Problem(http, exception) is { } problem)
        {
            return problem;
        }
    }

    /// <summary>The problem a failure answers with, or null for a cancellation of the request itself.</summary>
    public static IResult? Problem(HttpContext http, Exception exception)
    {
        switch (exception)
        {
            case OperationCanceledException when http.RequestAborted.IsCancellationRequested:
                return null;
            case AgentException agent:
                return ServerProblems.From(http, agent.Error);
            case CapabilityNotSupportedException capability:
                return ServerProblems.From(http, AgentErrorCodes.HostNotSupported, $"The run host does not support '{capability.Capability}'.");
            case PortException port:
                return ServerProblems.From(http, PortErrorMapper.Map(port, PortErrorCodes.Store));
            case JsonException or FormatException:
                return ServerProblems.From(http, AgentErrorCodes.RequestInvalid, "A value of the request is not valid.");
            case ArgumentException argument:
                return ServerProblems.From(http, AgentErrorCodes.RequestInvalid, argument.Message);
            default:
                http.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("Prism.Agents.Server")
                    .LogError(exception, "The request {Method} {Path} failed unexpectedly.", http.Request.Method, http.Request.Path);
                return ServerProblems.From(http, AgentErrorCodes.Unexpected);
        }
    }
}
