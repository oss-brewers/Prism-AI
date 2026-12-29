using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Prism.Studio.Infrastructure.Localization;

namespace Prism.Studio.Infrastructure.Api;

/// <summary>The one place that turns an <see cref="Error"/> into an RFC 9457 problem (L09, section 6): the kind decides the status, the code is in
/// the document for a client to act on, with <c>retryable</c> and the trace identifier.</summary>
public static class ProblemMapping
{
    /// <summary>The base of a problem's <c>type</c>.</summary>
    public const string TypeBase = "https://prism.example/errors/";

    /// <summary>The code of an error nobody foresaw.</summary>
    public const string UnexpectedCode = "studio.internal";

    /// <summary>The problem document of an error. An unexpected error says nothing beyond its code and the trace.</summary>
    public static ProblemDetails ToProblemDetails(Error error, string? traceId = null)
    {
        ArgumentNullException.ThrowIfNull(error);
        var unexpected = error.Kind == ErrorKind.Unexpected;
        var code = unexpected ? UnexpectedCode : error.Code;
        var problem = new ProblemDetails
        {
            Type = TypeBase + code,
            Status = StudioErrors.StatusOf(error.Kind),
            // The code's own title in the caller's language (ProblemTexts, T12.6); a component's code passed through has its kind's.
            Title = ProblemTexts.Title(code) ?? TitleOf(error.Kind),
            Detail = unexpected ? "The request could not be completed. Quote the trace identifier when you report this." : error.Message,
        };
        problem.Extensions["code"] = code;
        problem.Extensions["retryable"] = error.Retryable;
        problem.Extensions["traceId"] = traceId ?? Activity.Current?.TraceId.ToString();
        if (error.Fields.Count > 0)
        {
            problem.Extensions["errors"] = error.Fields.Select(f => new { field = f.Field, code = f.Code, message = f.Message }).ToArray();
        }

        if (!unexpected && error.Details.Count > 0)
        {
            problem.Extensions["details"] = error.Details;
        }

        return problem;
    }

    /// <summary>The HTTP result of an error; a rate limit carries <c>Retry-After</c> when the error names one.</summary>
    public static IResult ToProblem(this Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var problem = Results.Problem(ToProblemDetails(error));
        return error.Details.TryGetValue("retryAfter", out var seconds) ? new WithHeader(problem, "Retry-After", seconds) : problem;
    }

    /// <summary>The HTTP result of a result: <c>200</c> with the value, or the problem of the error.</summary>
    public static IResult ToHttpResult<T>(this Result<T> result) => result.IsSuccess ? Results.Ok(result.Value) : result.Error!.ToProblem();

    /// <summary>The title of an error's kind, for a code that has no words of its own in <see cref="ProblemTexts"/>: for a person, in English.</summary>
    public static string TitleOf(ErrorKind kind) => kind switch
    {
        ErrorKind.Validation => "The request is not valid.",
        ErrorKind.Unauthenticated => "Authentication is required.",
        ErrorKind.Forbidden => "The request is not allowed.",
        ErrorKind.NotFound => "The resource was not found.",
        ErrorKind.Conflict => "The request conflicts with the current state.",
        ErrorKind.PreconditionFailed => "The resource has changed since it was read.",
        ErrorKind.TooLarge => "The request is too large.",
        ErrorKind.Unprocessable => "The request cannot be carried out as it stands.",
        ErrorKind.Locked => "The resource is locked.",
        ErrorKind.Limit => "Too many requests.",
        ErrorKind.NotSupported => "This is not supported.",
        ErrorKind.Unavailable => "A service this request depends on is not available.",
        _ => "An unexpected error occurred.",
    };

    private sealed class WithHeader(IResult inner, string name, string value) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            ArgumentNullException.ThrowIfNull(httpContext);
            httpContext.Response.Headers[name] = value;
            return inner.ExecuteAsync(httpContext);
        }
    }
}
