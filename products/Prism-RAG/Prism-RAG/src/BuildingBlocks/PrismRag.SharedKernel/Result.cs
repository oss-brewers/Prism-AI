namespace PrismRag.SharedKernel;

/// <summary>
/// The outcome of an operation that returns no value: success, or a failure with an <see cref="SharedKernel.Error"/>.
/// It is also the home of the factories for <see cref="Result{T}"/>.
/// </summary>
/// <remarks>
/// A result that was never assigned (<c>default</c>) is a failure with the code <c>result.uninitialised</c>,
/// so that forgetting to return one can never be read as success.
/// </remarks>
public readonly struct Result : IEquatable<Result>
{
    internal static readonly Error Uninitialised = Error.Unexpected("result.uninitialised", "The result was never assigned.");

    private readonly bool _isSuccess;
    private readonly Error? _error;

    private Result(bool isSuccess, Error? error)
    {
        _isSuccess = isSuccess;
        _error = error;
    }

    /// <summary>True when the operation succeeded.</summary>
    public bool IsSuccess => _isSuccess;

    /// <summary>True when the operation failed.</summary>
    public bool IsFailure => !_isSuccess;

    /// <summary>The error of a failed result.</summary>
    /// <exception cref="InvalidOperationException">The result is a success.</exception>
    public Error Error => _isSuccess
        ? throw new InvalidOperationException("A successful result has no error.")
        : _error ?? Uninitialised;

    /// <summary>Converts an error to a failed result, so that a method can simply <c>return error;</c>.</summary>
    public static implicit operator Result(Error error) => Failure(error);

    /// <summary>Compares two results.</summary>
    public static bool operator ==(Result left, Result right) => left.Equals(right);

    /// <summary>Compares two results.</summary>
    public static bool operator !=(Result left, Result right) => !left.Equals(right);

    /// <summary>A successful result without a value.</summary>
    public static Result Success() => new(true, null);

    /// <summary>A failed result.</summary>
    public static Result Failure(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new Result(false, error);
    }

    /// <summary>A successful result that carries <paramref name="value"/>.</summary>
    public static Result<T> Success<T>(T value) => new(value);

    /// <summary>A failed result of the given value type.</summary>
    public static Result<T> Failure<T>(Error error) => new(error);

    /// <summary>Returns the outcome of the branch that matches this result.</summary>
    public TOut Match<TOut>(Func<TOut> onSuccess, Func<Error, TOut> onFailure) =>
        _isSuccess ? onSuccess() : onFailure(Error);

    /// <inheritdoc />
    public bool Equals(Result other) =>
        _isSuccess == other._isSuccess && (_isSuccess || Error.Equals(other.Error));

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is Result other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => _isSuccess ? 1 : Error.GetHashCode();

    /// <inheritdoc />
    public override string ToString() => _isSuccess ? "Success" : $"Failure({Error.Code})";
}
