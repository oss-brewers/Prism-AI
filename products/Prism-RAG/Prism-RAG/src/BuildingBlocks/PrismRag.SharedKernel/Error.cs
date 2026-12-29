using System.Collections.ObjectModel;

namespace PrismRag.SharedKernel;

/// <summary>
/// A failure that application code returns instead of throwing. It has a stable machine-readable
/// <see cref="Code"/>, a <see cref="Kind"/> that decides how it is reported, a message for people and
/// optional metadata. Two errors are equal when all four are equal.
/// </summary>
public record Error
{
    private static readonly ReadOnlyDictionary<string, object?> _noMetadata = new(new Dictionary<string, object?>());

    /// <summary>Creates an error. The metadata is copied, so later changes to the caller's dictionary do not reach the error.</summary>
    /// <param name="code">Stable code such as <c>dataset.not_found</c>.</param>
    /// <param name="kind">The category of the failure.</param>
    /// <param name="message">A message for people. It may be shown to the caller.</param>
    /// <param name="metadata">Optional details, for example the id that was not found.</param>
    public Error(string code, ErrorKind kind, string message, IReadOnlyDictionary<string, object?>? metadata = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentNullException.ThrowIfNull(message);

        Code = code;
        Kind = kind;
        Message = message;
        Metadata = Copy(metadata);
    }

    /// <summary>Stable, machine-readable code. Callers branch on it; it never changes once published.</summary>
    public string Code { get; }

    /// <summary>The category of the failure.</summary>
    public ErrorKind Kind { get; }

    /// <summary>A message for people.</summary>
    public string Message { get; }

    /// <summary>Details that accompany the error. Never null; empty when there are none.</summary>
    public IReadOnlyDictionary<string, object?> Metadata { get; private init; }

    /// <summary>Creates a <see cref="ErrorKind.Validation"/> error.</summary>
    public static Error Validation(string code, string message) => new(code, ErrorKind.Validation, message);

    /// <summary>Creates an <see cref="ErrorKind.Unauthenticated"/> error.</summary>
    public static Error Unauthenticated(string code, string message) => new(code, ErrorKind.Unauthenticated, message);

    /// <summary>Creates a <see cref="ErrorKind.Forbidden"/> error.</summary>
    public static Error Forbidden(string code, string message) => new(code, ErrorKind.Forbidden, message);

    /// <summary>Creates a <see cref="ErrorKind.NotFound"/> error.</summary>
    public static Error NotFound(string code, string message) => new(code, ErrorKind.NotFound, message);

    /// <summary>Creates a <see cref="ErrorKind.Conflict"/> error.</summary>
    public static Error Conflict(string code, string message) => new(code, ErrorKind.Conflict, message);

    /// <summary>Creates a <see cref="ErrorKind.PreconditionFailed"/> error.</summary>
    public static Error PreconditionFailed(string code, string message) => new(code, ErrorKind.PreconditionFailed, message);

    /// <summary>Creates a <see cref="ErrorKind.PayloadTooLarge"/> error.</summary>
    public static Error PayloadTooLarge(string code, string message) => new(code, ErrorKind.PayloadTooLarge, message);

    /// <summary>Creates an <see cref="ErrorKind.Unprocessable"/> error.</summary>
    public static Error Unprocessable(string code, string message) => new(code, ErrorKind.Unprocessable, message);

    /// <summary>Creates a <see cref="ErrorKind.RateLimited"/> error.</summary>
    public static Error RateLimited(string code, string message) => new(code, ErrorKind.RateLimited, message);

    /// <summary>Creates a <see cref="ErrorKind.NotImplemented"/> error.</summary>
    public static Error NotImplemented(string code, string message) => new(code, ErrorKind.NotImplemented, message);

    /// <summary>Creates a <see cref="ErrorKind.DependencyFailed"/> error.</summary>
    public static Error DependencyFailed(string code, string message) => new(code, ErrorKind.DependencyFailed, message);

    /// <summary>Creates a <see cref="ErrorKind.Gone"/> error.</summary>
    public static Error Gone(string code, string message) => new(code, ErrorKind.Gone, message);

    /// <summary>Creates an <see cref="ErrorKind.Unexpected"/> error.</summary>
    public static Error Unexpected(string code, string message) => new(code, ErrorKind.Unexpected, message);

    /// <summary>Returns a copy of this error with one more metadata entry. An existing entry with the same key is replaced.</summary>
    public Error WithMetadata(string key, object? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var metadata = new Dictionary<string, object?>(Metadata, StringComparer.Ordinal) { [key] = value };
        return this with { Metadata = new ReadOnlyDictionary<string, object?>(metadata) };
    }

    /// <inheritdoc />
    public virtual bool Equals(Error? other) =>
        other is not null
        && EqualityContract == other.EqualityContract
        && string.Equals(Code, other.Code, StringComparison.Ordinal)
        && Kind == other.Kind
        && string.Equals(Message, other.Message, StringComparison.Ordinal)
        && MetadataEquals(Metadata, other.Metadata);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(EqualityContract, Code, Kind, Message, Metadata.Count);

    private static ReadOnlyDictionary<string, object?> Copy(IReadOnlyDictionary<string, object?>? metadata) =>
        metadata is null || metadata.Count == 0
            ? _noMetadata
            : new ReadOnlyDictionary<string, object?>(new Dictionary<string, object?>(metadata, StringComparer.Ordinal));

    private static bool MetadataEquals(IReadOnlyDictionary<string, object?> left, IReadOnlyDictionary<string, object?> right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left.Count != right.Count)
        {
            return false;
        }

        foreach (var (key, value) in left)
        {
            if (!right.TryGetValue(key, out var other) || !Equals(value, other))
            {
                return false;
            }
        }

        return true;
    }
}
