using System.Diagnostics.CodeAnalysis;

namespace Prism.Studio.Kernel;

/// <summary>
/// The outcome of an operation that returns a <typeparamref name="T"/>: a value, or a failure with an
/// <see cref="Error"/>. Create one with <see cref="Result.Success{T}(T)"/> and
/// <see cref="Result.Failure{T}(Error)"/>, or simply return the value or the error.
/// </summary>
/// <typeparam name="T">The type of the value of a successful result.</typeparam>
public readonly struct Result<T> : IEquatable<Result<T>>
{
    private readonly T? _value;

    internal Result(T value)
    {
        IsSuccess = true;
        _value = value;
        Error = null;
    }

    internal Result(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);

        IsSuccess = false;
        _value = default;
        Error = error;
    }

    /// <summary>True when the operation succeeded.</summary>
    public bool IsSuccess { get; }

    /// <summary>True when the operation failed.</summary>
    public bool IsFailure => !IsSuccess;

    /// <summary>The value of a successful result.</summary>
    /// <exception cref="InvalidOperationException">The result is a failure.</exception>
    public T Value => IsSuccess
        ? _value!
        : throw new InvalidOperationException($"The result is a failure ({Error.Code}) and has no value.");

    /// <summary>The error of a failed result.</summary>
    /// <exception cref="InvalidOperationException">The result is a success.</exception>
    [AllowNull]
    public Error Error => IsSuccess
        ? throw new InvalidOperationException("A successful result has no error.")
        : field ?? Result.Uninitialised;

    /// <summary>Converts a value to a successful result, so that a method can simply <c>return value;</c>.</summary>
    public static implicit operator Result<T>(T value) => new(value);

    /// <summary>Converts an error to a failed result, so that a method can simply <c>return error;</c>.</summary>
    public static implicit operator Result<T>(Error error) => new(error);

    /// <summary>Compares two results.</summary>
    public static bool operator ==(Result<T> left, Result<T> right) => left.Equals(right);

    /// <summary>Compares two results.</summary>
    public static bool operator !=(Result<T> left, Result<T> right) => !left.Equals(right);

    /// <summary>Transforms the value of a successful result. A failure passes through unchanged.</summary>
    public Result<TOut> Map<TOut>(Func<T, TOut> map) =>
        IsSuccess ? new Result<TOut>(map(_value!)) : new Result<TOut>(Error);

    /// <summary>Continues with an operation that can itself fail. A failure short-circuits: <paramref name="bind"/> is not called.</summary>
    public Result<TOut> Bind<TOut>(Func<T, Result<TOut>> bind) =>
        IsSuccess ? bind(_value!) : new Result<TOut>(Error);

    /// <summary>Returns the outcome of the branch that matches this result.</summary>
    public TOut Match<TOut>(Func<T, TOut> onSuccess, Func<Error, TOut> onFailure) =>
        IsSuccess ? onSuccess(_value!) : onFailure(Error);

    /// <summary>Turns a success into a failure when the value does not satisfy <paramref name="predicate"/>.</summary>
    public Result<T> Ensure(Func<T, bool> predicate, Error error) =>
        IsSuccess && !predicate(_value!) ? new Result<T>(error) : this;

    /// <summary>Turns a success into a failure, built from the value, when the value does not satisfy <paramref name="predicate"/>.</summary>
    public Result<T> Ensure(Func<T, bool> predicate, Func<T, Error> error) =>
        IsSuccess && !predicate(_value!) ? new Result<T>(error(_value!)) : this;

    /// <summary>Transforms the value of a successful result with an asynchronous function.</summary>
    public async Task<Result<TOut>> MapAsync<TOut>(Func<T, Task<TOut>> map) =>
        IsSuccess ? new Result<TOut>(await map(_value!).ConfigureAwait(false)) : new Result<TOut>(Error);

    /// <summary>Continues with an asynchronous operation that can itself fail. A failure short-circuits.</summary>
    public async Task<Result<TOut>> BindAsync<TOut>(Func<T, Task<Result<TOut>>> bind) =>
        IsSuccess ? await bind(_value!).ConfigureAwait(false) : new Result<TOut>(Error);

    /// <summary>Drops the value and keeps only whether the operation succeeded.</summary>
    public Result ToResult() => IsSuccess ? Result.Success() : Result.Failure(Error);

    /// <inheritdoc />
    public bool Equals(Result<T> other) =>
        IsSuccess == other.IsSuccess
        && (IsSuccess ? EqualityComparer<T>.Default.Equals(_value, other._value) : Error.Equals(other.Error));

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is Result<T> other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => IsSuccess ? HashCode.Combine(true, _value) : Error.GetHashCode();

    /// <inheritdoc />
    public override string ToString() => IsSuccess ? $"Success({_value})" : $"Failure({Error.Code})";
}
