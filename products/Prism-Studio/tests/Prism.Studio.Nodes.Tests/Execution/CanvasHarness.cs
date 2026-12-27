using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;

using Prism.Studio.Canvas;
using Prism.Studio.Canvas.References;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Nodes.Types;

namespace Prism.Studio.Nodes.Tests;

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

    /// <summary>A comparison of a rule (L03, section 4).</summary>
    public static object Condition(string left, string op, object? right = null)
    {
        // The moved tests' operator names, as L03's rules have them.
        var name = op switch
        {
            "not_empty" => "is_not_empty",
            "empty" => "is_empty",
            "greater_than" => "gt",
            "greater_or_equal" => "gte",
            "less_than" => "lt",
            "less_or_equal" => "lte",
            "not_equal" => "not_equals",
            _ => op,
        };
        return right is null ? new { left, @operator = name } : new { left, @operator = name, right };
    }

    /// <summary>A group of a rule: <c>and</c> is all of them, <c>or</c> any.</summary>
    public static object Group(string logic, params object[] conditions) => logic == "or" ? new { any = conditions } : new { all = conditions };
}

/// <summary>A node run without the host's services.</summary>
internal sealed class EmptyServices : IServiceProvider
{
    public static EmptyServices Instance { get; } = new();

    public object? GetService(Type serviceType) => null;
}

/// <summary>Blobs in memory, by workspace and key.</summary>
internal sealed class InMemoryBlobStore : IRunBlobStore
{
    public Dictionary<(WorkspaceId, string), byte[]> Blobs { get; } = [];

    public int Count => Blobs.Count;

    public ValueTask PutAsync(WorkspaceId workspace, string key, ReadOnlyMemory<byte> content, string mediaType, CancellationToken cancellationToken)
    {
        Blobs[(workspace, key)] = content.ToArray();
        return ValueTask.CompletedTask;
    }

    public ValueTask<byte[]?> ReadAsync(WorkspaceId workspace, string key, CancellationToken cancellationToken) =>
        ValueTask.FromResult(Blobs.TryGetValue((workspace, key), out var bytes) ? bytes : null);
}

