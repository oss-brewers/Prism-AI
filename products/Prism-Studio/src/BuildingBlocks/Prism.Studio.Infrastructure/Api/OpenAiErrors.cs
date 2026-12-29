using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;

namespace Prism.Studio.Infrastructure.Api;

/// <summary>Studio's errors in OpenAI's error object (L07, section 9; T9.5), for the routes under <c>/openai/v1</c>: <c>{ "error": { message, type,
/// param, code } }</c> with the status Studio's kind gives, Studio's code as <c>code</c>, <c>Retry-After</c> on a rate limit, and the trace
/// identifier in <c>X-Trace-Id</c>. A program written for OpenAI's interface reads it as it reads OpenAI's own.</summary>
public static class OpenAiErrors
{
    /// <summary>The base path of the OpenAI form.</summary>
    public const string BasePath = "/openai/v1";

    /// <summary>OpenAI's type of an error of a status.</summary>
    public static string TypeOf(int status) => status switch
    {
        StatusCodes.Status401Unauthorized => "authentication_error",
        StatusCodes.Status403Forbidden => "permission_error",
        StatusCodes.Status404NotFound => "not_found_error",
        StatusCodes.Status409Conflict => "conflict_error",
        StatusCodes.Status429TooManyRequests => "rate_limit_error",
        >= 500 => "api_error",
        _ => "invalid_request_error",
    };

    /// <summary>The error object of a status, a message, a code and the field at fault.</summary>
    public static JsonObject Body(int status, string message, string? code, string? param = null) => new()
    {
        ["error"] = new JsonObject
        {
            ["message"] = message,
            ["type"] = TypeOf(status),
            ["param"] = param,
            ["code"] = code,
        },
    };

    /// <summary>The error object of Studio's error: an unexpected one says nothing beyond its code, as a problem does.</summary>
    public static JsonObject Body(Error error, string? param = null)
    {
        ArgumentNullException.ThrowIfNull(error);
        var unexpected = error.Kind == ErrorKind.Unexpected;
        return Body(StudioErrors.StatusOf(error.Kind), unexpected ? "The request could not be completed. Quote the trace identifier when you report this." : error.Message,
            unexpected ? ProblemMapping.UnexpectedCode : error.Code, param ?? (error.Fields.Count > 0 ? error.Fields[0].Field : null));
    }

    /// <summary>The HTTP result of Studio's error in OpenAI's shape.</summary>
    public static IResult Result(Error error, string? param = null)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new ErrorResult(StudioErrors.StatusOf(error.Kind), Body(error, param), error.Details.TryGetValue("retryAfter", out var seconds) ? seconds : null);
    }

    /// <summary>The HTTP result of a status, a message, a code and the field at fault.</summary>
    public static IResult Result(int status, string message, string? code, string? param = null) => new ErrorResult(status, Body(status, message, code, param), null);

    /// <summary>Writes Studio's error in OpenAI's shape, for a middleware that answers before an endpoint runs.</summary>
    public static Task WriteAsync(HttpContext context, Error error)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Result(error).ExecuteAsync(context);
    }

    private sealed class ErrorResult(int status, JsonObject body, string? retryAfter) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            ArgumentNullException.ThrowIfNull(httpContext);
            httpContext.Response.StatusCode = status;
            if (retryAfter is not null)
            {
                httpContext.Response.Headers.RetryAfter = retryAfter;
            }

            if (Activity.Current?.TraceId.ToString() is { } trace)
            {
                httpContext.Response.Headers["X-Trace-Id"] = trace;
            }

            httpContext.Response.ContentType = "application/json";
            await httpContext.Response.WriteAsync(body.ToJsonString(Json), httpContext.RequestAborted);
        }
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}
