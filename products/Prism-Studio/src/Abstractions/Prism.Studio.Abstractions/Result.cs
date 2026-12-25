using System.Diagnostics.CodeAnalysis;

namespace Prism.Studio;

/// <summary>How a failure is reported: each kind is one HTTP status of Studio's API (L09, section 6).</summary>
public enum ErrorKind
{
    /// <summary>A failure nobody anticipated (500).</summary>
    Unexpected,

    /// <summary>The request is malformed (400).</summary>
    Validation,

    /// <summary>No credential, or a second factor is pending (401).</summary>
    Unauthenticated,

    /// <summary>The caller may not do this (403).</summary>
    Forbidden,

    /// <summary>Not found, or not visible to the caller (404).</summary>
    NotFound,

    /// <summary>The request conflicts with the current state (409).</summary>
    Conflict,

    /// <summary>The caller acted on a stale version (412).</summary>
    PreconditionFailed,

    /// <summary>A size limit (413).</summary>
    TooLarge,

    /// <summary>Well formed, but cannot be carried out: findings, an unresolved reference (422).</summary>
    Unprocessable,

    /// <summary>Another person holds a lock (423).</summary>
    Locked,

    /// <summary>A rate limit or quota (429).</summary>
    Limit,

    /// <summary>A binding cannot offer this member (501).</summary>
    NotSupported,

    /// <summary>A component or a dependency did not answer (503).</summary>
    Unavailable,
}

/// <summary>An error of a field of a request.</summary>
public sealed record FieldError(string Field, string Code, string Message);

/// <summary>A failure that code returns instead of throwing (L01, section 1): a stable code of the form <c>studio.&lt;area&gt;.&lt;reason&gt;</c>
/// (or a component's own code, passed through), a message for people, a kind, and whether a retry can succeed.</summary>
public sealed record Error(string Code, string Message, ErrorKind Kind)
{
    /// <summary>Whether the same request can succeed later.</summary>
    public bool Retryable { get; init; }

    /// <summary>The fields at fault.</summary>
    public IReadOnlyList<FieldError> Fields { get; init; } = [];

    /// <summary>Details for the caller: the component, the permission, the current version.</summary>
    public IReadOnlyDictionary<string, string> Details { get; init; } = new Dictionary<string, string>();
}

/// <summary>A value or an error.</summary>
public readonly struct Result<T> : IEquatable<Result<T>>
{
    private readonly T? _value;

    private Result(T? value, Error? error)
    {
        _value = value;
        Error = error;
    }

    /// <summary>Whether this is a value.</summary>
    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsSuccess => Error is null;

    /// <summary>Whether this is an error.</summary>
    [MemberNotNullWhen(true, nameof(Error))]
    public bool IsFailure => Error is not null;

    /// <summary>The value.</summary>
    /// <exception cref="InvalidOperationException">This is an error.</exception>
    public T Value => Error is null ? _value! : throw new InvalidOperationException($"The result is the error {Error.Code}: {Error.Message}");

    /// <summary>The error, or null for a value.</summary>
    public Error? Error { get; }

    internal static Result<T> FromValue(T value) => new(value, null);

    internal static Result<T> FromError(Error error) => new(default, error ?? throw new ArgumentNullException(nameof(error)));

    /// <summary>A value.</summary>
    public static implicit operator Result<T>(T value) => FromValue(value);

    /// <summary>An error.</summary>
    public static implicit operator Result<T>(Error error) => FromError(error);

    /// <inheritdoc />
    public bool Equals(Result<T> other) => Equals(Error, other.Error) && EqualityComparer<T?>.Default.Equals(_value, other._value);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is Result<T> other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(_value, Error);

    /// <summary>Equality.</summary>
    public static bool operator ==(Result<T> left, Result<T> right) => left.Equals(right);

    /// <summary>Inequality.</summary>
    public static bool operator !=(Result<T> left, Result<T> right) => !left.Equals(right);
}

/// <summary>Makes results.</summary>
public static class Result
{
    /// <summary>A value.</summary>
    public static Result<T> Success<T>(T value) => Result<T>.FromValue(value);

    /// <summary>An error.</summary>
    public static Result<T> Failure<T>(Error error) => Result<T>.FromError(error);
}
