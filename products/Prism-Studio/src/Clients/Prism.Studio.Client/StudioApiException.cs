using System.Globalization;
using System.Net;
using System.Text.Json;

namespace Prism.Studio.Client;

/// <summary>A field Studio refused, with why.</summary>
/// <param name="Field">The field, as a name or a JSON Pointer.</param>
/// <param name="Code">The reason's code.</param>
/// <param name="Message">The reason, for a person.</param>
public sealed record StudioFieldError(string Field, string Code, string Message);

/// <summary>A problem Studio answered (L09, section 6): its stable code, whether a retry may succeed, the fields it refused and the details that
/// go with the code. A caller decides by <see cref="Code"/> and <see cref="Retryable"/>, never by the text.</summary>
public sealed class StudioApiException : Exception
{
    /// <summary>A problem without a body Studio recognises.</summary>
    public StudioApiException()
        : this(HttpStatusCode.InternalServerError, "studio.internal", "Studio answered with an error.")
    {
    }

    /// <summary>A problem with a message.</summary>
    public StudioApiException(string message)
        : this(HttpStatusCode.InternalServerError, "studio.internal", message)
    {
    }

    /// <summary>A problem with a message and its cause.</summary>
    public StudioApiException(string message, Exception innerException)
        : base(message, innerException)
    {
        Code = "studio.internal";
    }

    /// <summary>A problem with its status, code and message.</summary>
    public StudioApiException(HttpStatusCode status, string code, string message)
        : base(message)
    {
        Status = status;
        Code = code;
    }

    /// <summary>The response's status.</summary>
    public HttpStatusCode Status { get; } = HttpStatusCode.InternalServerError;

    /// <summary>The stable code, such as <c>studio.design.invalid</c>.</summary>
    public string Code { get; }

    /// <summary>Whether the same request may succeed later.</summary>
    public bool Retryable { get; init; }

    /// <summary>The trace's identifier, for the operator.</summary>
    public string? TraceId { get; init; }

    /// <summary>The fields refused.</summary>
    public IReadOnlyList<StudioFieldError> Errors { get; init; } = [];

    /// <summary>The problem's details, by name, as text.</summary>
    public IReadOnlyDictionary<string, string> Details { get; init; } = new Dictionary<string, string>();

    /// <summary>The whole problem document, for a member this type does not name (such as <c>current</c> or <c>missing</c>).</summary>
    public JsonElement Body { get; init; }

    /// <summary>The wait <c>Retry-After</c> asked for.</summary>
    public TimeSpan? RetryAfter { get; init; }

    /// <summary>The problem in one line for a person: the message, the code and the trace.</summary>
    public string Describe() => TraceId is null ? $"{Message} ({Code})" : $"{Message} ({Code}, trace {TraceId})";

    /// <summary>Reads a response that is not a success.</summary>
    public static async Task<StudioApiException> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(response);
        var text = response.Content is null ? string.Empty : await response.Content.ReadAsStringAsync(ct);
        var retryAfter = response.Headers.RetryAfter?.Delta;
        JsonElement body = default;
        try
        {
            body = text.Length > 0 ? JsonElement.Parse(text) : default;
        }
        catch (JsonException)
        {
            // Not a problem document: the status alone.
        }

        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("code", out var code) || code.ValueKind != JsonValueKind.String)
        {
            return new StudioApiException(response.StatusCode, "studio.internal", $"Studio answered {(int)response.StatusCode} {response.ReasonPhrase}.")
            {
                RetryAfter = retryAfter,
                Retryable = (int)response.StatusCode is 502 or 503 or 504,
                Body = body,
            };
        }

        var message = Text(body, "detail") ?? Text(body, "title") ?? code.GetString()!;
        var errors = body.TryGetProperty("errors", out var list) && list.ValueKind == JsonValueKind.Array
            ? [.. list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).Select(e => new StudioFieldError(Text(e, "field") ?? string.Empty, Text(e, "code") ?? string.Empty, Text(e, "message") ?? string.Empty))]
            : new List<StudioFieldError>();
        var details = new Dictionary<string, string>(StringComparer.Ordinal);
        if (body.TryGetProperty("details", out var found) && found.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in found.EnumerateObject())
            {
                details[property.Name] = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString()! : property.Value.GetRawText();
            }
        }

        return new StudioApiException(response.StatusCode, code.GetString()!, message)
        {
            Retryable = body.TryGetProperty("retryable", out var retryable) && retryable.ValueKind == JsonValueKind.True,
            TraceId = Text(body, "traceId"),
            Errors = errors,
            Details = details,
            Body = body,
            RetryAfter = retryAfter ?? (body.TryGetProperty("retryAfterSeconds", out var seconds) && seconds.TryGetInt32(out var s) ? TimeSpan.FromSeconds(s) : null),
        };
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        } : null;

    /// <inheritdoc />
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Describe()} [{(int)Status}]");
}

/// <summary>Raises every response that is not a success as a <see cref="StudioApiException"/>, before the generated client reads it, so that a
/// caller sees one kind of error with Studio's code whatever the route declares.</summary>
internal sealed class ProblemHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            throw await StudioApiException.ReadAsync(response, cancellationToken);
        }
    }
}
