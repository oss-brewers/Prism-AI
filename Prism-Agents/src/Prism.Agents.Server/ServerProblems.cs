using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;

namespace Prism.Agents.Server;

/// <summary>The JSON of the server's bodies: the web defaults, enumerations by name, and Microsoft.Extensions.AI's content types.</summary>
internal static class ServerJson
{
    public static JsonSerializerOptions Options { get; } = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            TypeInfoResolver = JsonTypeInfoResolver.Combine(AIJsonUtilities.DefaultOptions.TypeInfoResolver, new DefaultJsonTypeInfoResolver()),
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        options.MakeReadOnly();
        return options;
    }
}

/// <summary>Every refusal of the server as problem details (design 11, section 9; the suite contract's error shape): the status of the code's kind,
/// the stable <c>code</c>, whether a retry can succeed (<c>retryable</c>), and the trace identifier (<c>traceId</c>). The detail is the error's own
/// message, which carries no content of a run and no secret; an unexpected failure says nothing of its cause.</summary>
internal static class ServerProblems
{
    public static IResult From(HttpContext http, AgentError error) => Problem(http, StatusOf(error), error.Code, error.Message, error.Retryable, error.RetryAfter);

    public static IResult From(HttpContext http, string code, string? message = null) => From(http, AgentErrorCatalogue.Create(code, message));

    public static IResult Problem(HttpContext http, int status, string code, string detail, bool retryable, TimeSpan? retryAfter = null)
    {
        if (status == StatusCodes.Status429TooManyRequests || retryAfter is not null)
        {
            var seconds = Math.Max(1, (long)Math.Ceiling((retryAfter ?? TimeSpan.FromSeconds(1)).TotalSeconds));
            http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        }

        return Results.Problem(detail: detail, statusCode: status, title: Title(status), type: "urn:prism:agents:error:" + code, extensions: new Dictionary<string, object?>
        {
            ["code"] = code,
            ["retryable"] = retryable,
            ["traceId"] = Activity.Current?.Id ?? http.TraceIdentifier,
        });
    }

    /// <summary>The HTTP status of an error, by its code where the code says more than its kind, otherwise by its kind.</summary>
    public static int StatusOf(AgentError error) => error.Code switch
    {
        AgentErrorCodes.TenantUnresolved => StatusCodes.Status403Forbidden,
        AgentErrorCodes.RequestTooLarge or AgentErrorCodes.FileLimitExceeded => StatusCodes.Status413PayloadTooLarge,
        AgentErrorCodes.HostNotSupported => StatusCodes.Status501NotImplemented,
        AgentErrorCodes.SettingsVersionConflict => StatusCodes.Status412PreconditionFailed,
        AgentErrorCodes.TenantSuspended or AgentErrorCodes.TenantDeleting => StatusCodes.Status409Conflict,
        _ => error.Kind switch
        {
            ErrorKind.Validation => StatusCodes.Status400BadRequest,
            ErrorKind.Forbidden or ErrorKind.PolicyDenied => StatusCodes.Status403Forbidden,
            ErrorKind.NotFound => StatusCodes.Status404NotFound,
            ErrorKind.Conflict or ErrorKind.Cancelled => StatusCodes.Status409Conflict,
            ErrorKind.Unprocessable => StatusCodes.Status422UnprocessableEntity,
            ErrorKind.RateLimited or ErrorKind.LimitExceeded => StatusCodes.Status429TooManyRequests,
            ErrorKind.DependencyFailed => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status500InternalServerError,
        },
    };

    private static string Title(int status) => status switch
    {
        StatusCodes.Status400BadRequest => "The request is not valid.",
        StatusCodes.Status401Unauthorized => "The caller is not authenticated.",
        StatusCodes.Status403Forbidden => "The caller may not do this.",
        StatusCodes.Status404NotFound => "Not found.",
        StatusCodes.Status409Conflict => "The request conflicts with the current state.",
        StatusCodes.Status412PreconditionFailed => "The version given is not the current one.",
        StatusCodes.Status413PayloadTooLarge => "The request is too large.",
        StatusCodes.Status422UnprocessableEntity => "The request cannot be carried out.",
        StatusCodes.Status429TooManyRequests => "Too many requests.",
        StatusCodes.Status501NotImplemented => "Not supported by this deployment.",
        StatusCodes.Status503ServiceUnavailable => "A dependency is unavailable.",
        _ => "An unexpected error occurred.",
    };
}
