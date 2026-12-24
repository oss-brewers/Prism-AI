using Microsoft.Extensions.AI;
using Prism.Agents.Storage;
using Prism.Gateway;

namespace Prism.Agents.Runtime;

/// <summary>The order in which the calls of one response run (design 04, section 9.3; AGT-8). With <c>RunLimits.MaxParallelToolCalls</c> above
/// one, the function-invoking client hands every call of a response at once (<c>AllowConcurrentInvocation</c>), and the model is asked for
/// several calls where every model of the route can make them (<c>ChatOptions.AllowMultipleToolCalls</c>). Calls of tools that are
/// <c>ParallelSafe</c> then run side by side; a call of any other tool waits until every call before it has finished, and every call after it
/// waits for it, so that it runs alone, in the order the model gave. How many run at once is the run's concurrency gate (design 06, section 4.4,
/// <c>ConcurrencyGate</c>), which every executing call passes. The function-invoking client returns the results in the order of the calls,
/// matched by call id. A call that does not execute (a recorded result, a denial, a rejection) holds nothing back.</summary>
internal sealed class ParallelToolGate
{
    private readonly Dictionary<string, Entry> _calls = new(StringComparer.Ordinal);

    /// <summary>The gate of a response, as the journal holds it.</summary>
    /// <param name="step">The step, with its screened calls.</param>
    /// <param name="agent">The agent, whose tools say which are parallel-safe.</param>
    public ParallelToolGate(StepRecord step, AgentDefinition agent)
    {
        foreach (var call in step.Calls.OrderBy(c => c.Ordinal))
        {
            var safe = agent.Tools.FirstOrDefault(t => string.Equals(t.Name, call.Tool, StringComparison.Ordinal)) is { Descriptor.IsParallelSafe: true };
            var entry = new Entry(call.Ordinal, safe);
            if (StepReplayPlanner.Plan(call) != CallAction.Execute)
            {
                entry.Done.TrySetResult();
            }

            _calls[call.CallId] = entry;
        }
    }

    /// <summary>Whether the calls of a response may be handed at once: the run lets more than one run at a time.</summary>
    /// <param name="limits">The run's limits.</param>
    /// <returns>True when they may.</returns>
    public static bool Concurrent(RunLimits limits)
    {
        return limits.MaxParallelToolCalls > 1;
    }

    /// <summary>Asks the model for several calls in one response, or for one, where every model of the route says whether it can; leaves the
    /// option unset otherwise, and for a replayed step, which reaches no model.</summary>
    /// <param name="options">The options of the step's model call.</param>
    /// <param name="limits">The run's limits.</param>
    /// <param name="route">The models the step could be answered from.</param>
    public static void Apply(ChatOptions options, RunLimits limits, IReadOnlyList<ModelDescriptor> route)
    {
        if (options.Tools is { Count: > 0 } && route.Count > 0 && route.All(m => m.Has(ModelCapabilities.ParallelToolCalls)))
        {
            options.AllowMultipleToolCalls = Concurrent(limits);
        }
    }

    /// <summary>Runs a call when its turn comes: at once for a parallel-safe call with no unsafe call before it; after every call before it for
    /// any other. The call is finished, for the calls that wait on it, when the work ends, whatever its outcome.</summary>
    /// <typeparam name="T">What the work returns.</typeparam>
    /// <param name="callId">The call.</param>
    /// <param name="work">Its execution.</param>
    /// <param name="ct">Cancels the wait.</param>
    /// <returns>What the work returned.</returns>
    public async ValueTask<T> RunAsync<T>(string callId, Func<ValueTask<T>> work, CancellationToken ct)
    {
        if (!_calls.TryGetValue(callId, out var entry))
        {
            return await work();
        }

        try
        {
            var before = _calls.Values.Where(c => c.Ordinal < entry.Ordinal && (!entry.Safe || !c.Safe)).Select(c => c.Done.Task).ToList();
            if (before.Count > 0)
            {
                await Task.WhenAll(before).WaitAsync(ct);
            }

            return await work();
        }
        finally
        {
            entry.Done.TrySetResult();
        }
    }

    private sealed record Entry(int Ordinal, bool Safe)
    {
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
