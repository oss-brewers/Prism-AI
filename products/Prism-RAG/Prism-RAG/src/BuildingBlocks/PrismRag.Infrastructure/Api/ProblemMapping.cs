using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using PrismRag.Infrastructure.Localization;
using PrismRag.SharedKernel;

namespace PrismRag.Infrastructure.Api;

/// <summary>
/// The one place that turns an <see cref="Error"/> into an RFC 9457 problem document. The kind of the error
/// decides the status; the code of the error is in the document, so that a client can act on it.
/// </summary>
public static class ProblemMapping
{
    /// <summary>The extension member that holds the stable code of the error.</summary>
    public const string CodeExtension = "code";

    /// <summary>The extension member that holds the trace id.</summary>
    public const string TraceIdExtension = "traceId";

    /// <summary>The extension member that holds the messages of a validation error by field.</summary>
    public const string ErrorsExtension = "errors";

    /// <summary>
    /// The extension that says whether the same request may succeed later (L10, section 7): true for a timeout, a rate
    /// limit and a dependency that does not answer; a problem passed through from Prism Gateway keeps its own.
    /// </summary>
    public const string RetryableExtension = "retryable";

    /// <summary>Whether a problem of the status is worth retrying unchanged.</summary>
    public static bool IsRetryable(int? status) => status is 408 or 429 or 502 or 503 or 504;

    /// <summary>The code of an error nobody foresaw.</summary>
    public const string UnexpectedCode = "internal.error";

    /// <summary>The title of an error nobody foresaw.</summary>
    public const string UnexpectedTitle = "An unexpected error occurred.";

    /// <summary>All a caller is told about an error nobody foresaw.</summary>
    public const string UnexpectedDetail = "The request could not be completed. Quote the trace id when you report this.";

    /// <summary>The titles of problems, and the detail of an unexpected one, in each language the platform speaks.</summary>
    public static ResourceStrings Texts { get; } = new(typeof(ProblemMapping).Assembly, "PrismRag.Infrastructure.Localization.problems");

    /// <summary>
    /// Writes a problem's title, and the detail of an unexpected error, in a language (FR-ADM-013). The document is
    /// built in English; a title or detail that is not one of the platform's own stays as it is. The code, which a
    /// client acts on, never changes.
    /// </summary>
    public static void Localise(ProblemDetails problem, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(problem);
        if (Texts.KeyOfEnglish(problem.Title) is { } title)
        {
            problem.Title = Texts.Get(title, culture);
        }

        if (Texts.KeyOfEnglish(problem.Detail) is { } detail)
        {
            problem.Detail = Texts.Get(detail, culture);
        }
    }

    /// <summary>The HTTP status of an error.</summary>
    public static int StatusCodeOf(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);

        return error.Kind switch
        {
            ErrorKind.Validation => StatusCodes.Status400BadRequest,
            ErrorKind.Unauthenticated => StatusCodes.Status401Unauthorized,
            ErrorKind.Forbidden => StatusCodes.Status403Forbidden,
            ErrorKind.NotFound => StatusCodes.Status404NotFound,
            ErrorKind.Conflict => StatusCodes.Status409Conflict,
            ErrorKind.PreconditionFailed => StatusCodes.Status412PreconditionFailed,
            ErrorKind.PayloadTooLarge => StatusCodes.Status413PayloadTooLarge,
            ErrorKind.Unprocessable => StatusCodes.Status422UnprocessableEntity,
            ErrorKind.RateLimited => StatusCodes.Status429TooManyRequests,
            ErrorKind.NotImplemented => StatusCodes.Status501NotImplemented,
            ErrorKind.Gone => StatusCodes.Status410Gone,

            // A dependency that did not answer in time is a gateway timeout; any other failure of one is "unavailable".
            ErrorKind.DependencyFailed => error.Code.EndsWith(".timeout", StringComparison.Ordinal)
                ? StatusCodes.Status504GatewayTimeout
                : StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status500InternalServerError,
        };
    }

    /// <summary>The problem document of an error. An unexpected error says nothing beyond its code.</summary>
    public static ProblemDetails ToProblemDetails(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);

        var unexpected = error.Kind == ErrorKind.Unexpected;
        var problem = new ProblemDetails
        {
            Status = StatusCodeOf(error),
            Title = unexpected ? UnexpectedTitle : TitleOf(error.Kind),
            Detail = unexpected ? UnexpectedDetail : error.Message,
        };
        problem.Extensions[CodeExtension] = unexpected ? UnexpectedCode : error.Code;

        if (error is ValidationError validation)
        {
            problem.Extensions[ErrorsExtension] = validation.Errors;
        }

        // What an error carries for the client (L10, section 7): a quota's kind, limit and use, a template's findings, the
        // current draft, whether a model failure is retryable. An unexpected error says nothing beyond its code.
        if (!unexpected)
        {
            foreach (var (key, value) in error.Metadata)
            {
                problem.Extensions.TryAdd(key, value);
            }
        }

        return problem;
    }

    /// <summary>The HTTP result of an error.</summary>
    public static IResult ToProblem(this Error error) => Results.Problem(ToProblemDetails(error));

    /// <summary>The HTTP result of a result: 200 with the value, or the problem of the error.</summary>
    public static IResult ToHttpResult<T>(this Result<T> result) => result.Match(value => Results.Ok(value), error => error.ToProblem());

    /// <summary>The HTTP result of a result without a value: 204, or the problem of the error.</summary>
    public static IResult ToHttpResult(this Result result) => result.Match(() => Results.NoContent(), error => error.ToProblem());

    private static string TitleOf(ErrorKind kind) => kind switch
    {
        ErrorKind.Validation => "The request is not valid.",
        ErrorKind.Unauthenticated => "Authentication is required.",
        ErrorKind.Forbidden => "The request is not allowed.",
        ErrorKind.NotFound => "The resource was not found.",
        ErrorKind.Conflict => "The request conflicts with the current state.",
        ErrorKind.PreconditionFailed => "The resource has changed since it was read.",
        ErrorKind.PayloadTooLarge => "The request is too large.",
        ErrorKind.Unprocessable => "The request cannot be carried out as it stands.",
        ErrorKind.RateLimited => "Too many requests.",
        ErrorKind.NotImplemented => "This is not supported.",
        ErrorKind.Gone => "The resource is gone.",
        ErrorKind.DependencyFailed => "A service this request depends on is not available.",
        _ => UnexpectedTitle,
    };
}
