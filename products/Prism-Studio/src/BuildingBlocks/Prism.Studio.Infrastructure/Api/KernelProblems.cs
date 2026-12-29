using Microsoft.AspNetCore.Http;
using KernelError = Prism.Studio.Kernel.Error;
using KernelKind = Prism.Studio.Kernel.ErrorKind;
using KernelResult = Prism.Studio.Kernel.Result;

namespace Prism.Studio.Infrastructure.Api;

/// <summary>The kernel's results, which the code received from Prism-RAG returns (the Identity module, T4.1), answered as Studio's problems
/// (L09, section 6): the same code and message, the kind mapped to Studio's, a validation error's failures as field errors.</summary>
public static class KernelProblems
{
    /// <summary>Studio's error for a kernel error.</summary>
    public static Error ToStudio(this KernelError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var fields = error is Kernel.ValidationError validation
            ? validation.Errors.SelectMany(field => field.Value.Select(message => new FieldError(field.Key, error.Code, message))).ToList()
            : [];
        return new Error(error.Code, error.Message, Map(error.Kind)) { Fields = fields, Retryable = error.Kind is KernelKind.RateLimited or KernelKind.DependencyFailed };
    }

    /// <summary>The problem of a kernel error.</summary>
    public static IResult ToProblem(this KernelError error) => error.ToStudio().ToProblem();

    /// <summary>200 with the value, or the problem.</summary>
    public static IResult ToHttpResult<T>(this Kernel.Result<T> result) => result.IsSuccess ? Results.Ok(result.Value) : result.Error.ToProblem();

    /// <summary>204, or the problem.</summary>
    public static IResult ToHttpResult(this KernelResult result) => result.IsSuccess ? Results.NoContent() : result.Error.ToProblem();

    /// <summary>Studio's kind for a kernel kind.</summary>
    public static ErrorKind Map(KernelKind kind) => kind switch
    {
        KernelKind.Validation => ErrorKind.Validation,
        KernelKind.Unauthenticated => ErrorKind.Unauthenticated,
        KernelKind.Forbidden => ErrorKind.Forbidden,
        KernelKind.NotFound => ErrorKind.NotFound,
        KernelKind.Conflict => ErrorKind.Conflict,
        KernelKind.PreconditionFailed => ErrorKind.PreconditionFailed,
        KernelKind.PayloadTooLarge => ErrorKind.TooLarge,
        KernelKind.Unprocessable => ErrorKind.Unprocessable,
        KernelKind.RateLimited => ErrorKind.Limit,
        KernelKind.NotImplemented => ErrorKind.NotSupported,
        KernelKind.DependencyFailed => ErrorKind.Unavailable,
        _ => ErrorKind.Unexpected,
    };
}
