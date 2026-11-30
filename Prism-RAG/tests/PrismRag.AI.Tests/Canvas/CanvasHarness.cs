using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using PrismRag.AI.Canvas;

namespace PrismRag.AI.Tests.Canvas;

/// <summary>
/// A workflow context for unit tests of what reads and writes state: an update is seen at once, unlike in a workflow,
/// where it is seen from the next superstep. Events and messages are recorded.
/// </summary>
internal sealed class FakeWorkflowContext : IWorkflowContext
{
    private readonly ConcurrentDictionary<(string Scope, string Key), object?> _state = new();

    public List<WorkflowEvent> Events { get; } = [];

    public List<object> Messages { get; } = [];

    public IReadOnlyDictionary<string, string>? TraceContext => null;

    public bool ConcurrentRunsEnabled => false;

    /// <summary>Sets a value as a node of the run would, through the variable store's envelope.</summary>
    public async Task SetAsync(string scope, string key, object? value) =>
        await new VariableStore(this).SetAsync(scope, key, JsonSerializer.SerializeToElement(value), TestContext.Current.CancellationToken);

    /// <summary>Everything kept in state, as JSON, to look for what must not be there.</summary>
    public string Serialised() => JsonSerializer.Serialize(_state.ToDictionary(pair => $"{pair.Key.Scope}/{pair.Key.Key}", pair => pair.Value));

    public ValueTask AddEventAsync(WorkflowEvent workflowEvent, CancellationToken cancellationToken = default)
    {
        Events.Add(workflowEvent);
        return ValueTask.CompletedTask;
    }

    public ValueTask SendMessageAsync(object message, string? targetId, CancellationToken cancellationToken = default)
    {
        Messages.Add(message);
        return ValueTask.CompletedTask;
    }

    public ValueTask YieldOutputAsync(object output, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

    public ValueTask RequestHaltAsync() => ValueTask.CompletedTask;

    public ValueTask<T?> ReadStateAsync<T>(string key, string? scopeName = null, CancellationToken cancellationToken = default) =>
        new(_state.TryGetValue((scopeName ?? string.Empty, key), out var value) && value is T typed ? typed : default);

    public ValueTask<T> ReadOrInitStateAsync<T>(string key, Func<T> initialStateFactory, string? scopeName = null, CancellationToken cancellationToken = default) =>
        new((T)_state.GetOrAdd((scopeName ?? string.Empty, key), _ => initialStateFactory())!);

    public ValueTask<HashSet<string>> ReadStateKeysAsync(string? scopeName = null, CancellationToken cancellationToken = default) =>
        new(_state.Keys.Where(entry => entry.Scope == (scopeName ?? string.Empty)).Select(entry => entry.Key).ToHashSet(StringComparer.Ordinal));

    public ValueTask QueueStateUpdateAsync<T>(string key, T? value, string? scopeName = null, CancellationToken cancellationToken = default)
    {
        _state[(scopeName ?? string.Empty, key)] = value;
        return ValueTask.CompletedTask;
    }

    public ValueTask QueueClearScopeAsync(string? scopeName = null, CancellationToken cancellationToken = default)
    {
        foreach (var entry in _state.Keys.Where(entry => entry.Scope == (scopeName ?? string.Empty)))
        {
            _state.TryRemove(entry, out _);
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>Runs a chain of steps as a workflow in lockstep, one executor per step, each step in a superstep of its own.</summary>
internal static class Lockstep
{
    public static async Task RunAsync(params Func<IWorkflowContext, CancellationToken, ValueTask>[] steps)
    {
        var bindings = steps.Select((step, index) =>
        {
            Func<string, IWorkflowContext, CancellationToken, ValueTask<string>> handler = async (message, context, cancellationToken) =>
            {
                await step(context, cancellationToken);
                return message;
            };
            return handler.BindAsExecutor($"step{index}");
        }).ToList();
        var builder = new WorkflowBuilder(bindings[0]);
        for (var index = 1; index < bindings.Count; index++)
        {
            builder.AddEdge(bindings[index - 1], bindings[index]);
        }

        var workflow = builder.WithOutputFrom(bindings[^1]).Build();
        await using var run = await InProcessExecution.Lockstep.RunStreamingAsync(workflow, "go", cancellationToken: TestContext.Current.CancellationToken);
        await foreach (var workflowEvent in run.WatchStreamAsync(TestContext.Current.CancellationToken))
        {
            if (workflowEvent is WorkflowErrorEvent or ExecutorFailedEvent)
            {
                throw new InvalidOperationException($"A step failed: {workflowEvent.Data}");
            }
        }
    }
}

/// <summary>JSON values for the tests.</summary>
internal static class J
{
    public static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    public static JsonElement Of(object? value) => JsonSerializer.SerializeToElement(value);
}
