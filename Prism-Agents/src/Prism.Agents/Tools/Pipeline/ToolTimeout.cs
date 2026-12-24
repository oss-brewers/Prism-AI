namespace Prism.Agents.Tools.Pipeline;

/// <summary>The time limit of a call (design 06, section 4.2; TOOL-4): the tool's <see cref="ToolDescriptor.Timeout"/>, or the deployment's
/// <c>Prism:Agents:Tools:DefaultTimeout</c> where the tool leaves it at its default. At the limit the tool's cancellation token is cancelled; a
/// tool that ignores it is abandoned <see cref="Grace"/> later. Either way the call has timed out: the model is told so, with the limit, and
/// the call is recorded as failed with <c>tool.failed</c>. A tool that returns after its limit and before it is abandoned has returned.</summary>
internal static class ToolTimeout
{
    /// <summary>The timeout a descriptor has when its tool says nothing: 60 seconds.</summary>
    public static readonly TimeSpan DescriptorDefault = TimeSpan.FromSeconds(60);

    /// <summary>How long a tool that ignores its cancellation is waited for after its limit.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(5);

    /// <summary>The limit of a call of a tool.</summary>
    /// <param name="descriptor">The tool's descriptor; the deployment's default applies when null.</param>
    /// <param name="deploymentDefault">The deployment's default.</param>
    /// <returns>The limit.</returns>
    public static TimeSpan For(ToolDescriptor? descriptor, TimeSpan deploymentDefault)
    {
        var fallback = deploymentDefault > TimeSpan.Zero ? deploymentDefault : DescriptorDefault;
        return descriptor is null || descriptor.Timeout == DescriptorDefault || descriptor.Timeout <= TimeSpan.Zero ? fallback : descriptor.Timeout;
    }

    /// <summary>Runs one attempt of a call under its limit.</summary>
    /// <param name="work">The attempt, given the token that is cancelled at the limit or when the caller cancels.</param>
    /// <param name="limit">The limit.</param>
    /// <param name="time">The clock.</param>
    /// <param name="ct">The caller's cancellation, which is not a timeout.</param>
    /// <returns>What the attempt returned.</returns>
    /// <exception cref="ToolTimedOutException">The attempt did not return within its limit.</exception>
    public static async ValueTask<object?> RunAsync(Func<CancellationToken, ValueTask<object?>> work, TimeSpan limit, TimeProvider time, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(work);
        using var expiry = new CancellationTokenSource(limit, time);
        using var abandon = new CancellationTokenSource(limit + Grace, time);
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct, expiry.Token);
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct, abandon.Token);
        Task<object?> task;
        try
        {
            task = work(attempt.Token).AsTask();
        }
        catch (OperationCanceledException) when (expiry.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new ToolTimedOutException(limit);
        }

        try
        {
            return await task.WaitAsync(wait.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && expiry.IsCancellationRequested)
        {
            Observe(task);
            throw new ToolTimedOutException(limit);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Observe(task);
            throw;
        }
    }

    // A task that is abandoned may fail later; its failure is observed here, so that it is not an unobserved exception.
    private static void Observe(Task task) =>
        _ = task.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
}

/// <summary>A call did not return within its time limit. It is not transient: a call that timed out is not retried, since an abandoned attempt
/// may still be running.</summary>
internal sealed class ToolTimedOutException(TimeSpan limit) : Exception($"The tool did not return within {limit}.")
{
    /// <summary>The limit.</summary>
    public TimeSpan Limit { get; } = limit;
}
