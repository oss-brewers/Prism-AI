namespace PrismRag.SharedKernel;

/// <summary>
/// Lets a chain continue from a result that is still being awaited, so that asynchronous steps compose
/// without unwrapping each task by hand.
/// </summary>
public static class ResultExtensions
{
    /// <summary>Transforms the value of the awaited result. A failure passes through unchanged.</summary>
    public static async Task<Result<TOut>> MapAsync<T, TOut>(this Task<Result<T>> task, Func<T, TOut> map)
    {
        ArgumentNullException.ThrowIfNull(task);
        return (await task.ConfigureAwait(false)).Map(map);
    }

    /// <summary>Continues the awaited result with an operation that can itself fail.</summary>
    public static async Task<Result<TOut>> BindAsync<T, TOut>(this Task<Result<T>> task, Func<T, Result<TOut>> bind)
    {
        ArgumentNullException.ThrowIfNull(task);
        return (await task.ConfigureAwait(false)).Bind(bind);
    }

    /// <summary>Continues the awaited result with an asynchronous operation that can itself fail.</summary>
    public static async Task<Result<TOut>> BindAsync<T, TOut>(this Task<Result<T>> task, Func<T, Task<Result<TOut>>> bind)
    {
        ArgumentNullException.ThrowIfNull(task);
        return await (await task.ConfigureAwait(false)).BindAsync(bind).ConfigureAwait(false);
    }

    /// <summary>Returns the outcome of the branch that matches the awaited result.</summary>
    public static async Task<TOut> MatchAsync<T, TOut>(this Task<Result<T>> task, Func<T, TOut> onSuccess, Func<Error, TOut> onFailure)
    {
        ArgumentNullException.ThrowIfNull(task);
        return (await task.ConfigureAwait(false)).Match(onSuccess, onFailure);
    }
}
