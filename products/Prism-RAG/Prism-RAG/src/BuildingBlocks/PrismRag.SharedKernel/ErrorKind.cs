namespace PrismRag.SharedKernel;

/// <summary>
/// The category of an <see cref="Error"/>. The API layer maps each kind to one HTTP status code, so a kind
/// says how the caller should react, while the error's code says what exactly went wrong.
/// </summary>
public enum ErrorKind
{
    /// <summary>A failure nobody anticipated. It is the default so that an unset kind is never mistaken for a caller's mistake.</summary>
    Unexpected = 0,

    /// <summary>The request is malformed or a value is not acceptable.</summary>
    Validation = 1,

    /// <summary>The caller has not proved who they are.</summary>
    Unauthenticated = 2,

    /// <summary>The caller is known but may not do this.</summary>
    Forbidden = 3,

    /// <summary>The resource does not exist, or the caller may not know that it exists.</summary>
    NotFound = 4,

    /// <summary>The request conflicts with the current state of the resource.</summary>
    Conflict = 5,

    /// <summary>The caller acted on a stale version of the resource.</summary>
    PreconditionFailed = 6,

    /// <summary>The payload exceeds a size limit.</summary>
    PayloadTooLarge = 7,

    /// <summary>The request is well formed but cannot be carried out as configured.</summary>
    Unprocessable = 8,

    /// <summary>A rate limit or quota was exceeded.</summary>
    RateLimited = 9,

    /// <summary>The capability is not implemented.</summary>
    NotImplemented = 10,

    /// <summary>Something the platform depends on failed or timed out.</summary>
    DependencyFailed = 11,

    /// <summary>The resource is gone for good, such as a tenant that is being erased.</summary>
    Gone = 12,
}
