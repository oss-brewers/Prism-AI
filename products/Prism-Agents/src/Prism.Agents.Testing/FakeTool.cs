using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Prism.Agents.Testing;

/// <summary>A tool for tests (design 13, section 4; EVL-5): it returns scripted results in order, fails on demand, waits on a clock, or
/// blocks until it is released, and records every call it receives.</summary>
public sealed class FakeTool : AIFunction
{
    // An object that lists no property takes any argument: screening refuses an argument that a schema with properties does not list (WP-2.2).
    private static readonly JsonElement AnyObjectSchema = JsonElement.Parse("""{"type":"object"}""");
    private readonly ConcurrentQueue<object?> _results = new();
    private readonly ConcurrentQueue<FakeToolCall> _calls = new();
    private readonly Lock _gate = new();
    private object? _last = "ok";
    private Exception? _failure;
    private int _failuresLeft;
    private TimeSpan _delay;
    private TaskCompletionSource? _block;

    /// <summary>Creates a tool that answers <c>ok</c> until it is scripted.</summary>
    /// <param name="name">The tool's name.</param>
    /// <param name="description">What the model is told it does.</param>
    /// <param name="jsonSchema">The schema of its arguments; an object that takes any argument when null.</param>
    /// <param name="time">The clock of its delays and of its calls' times; the system clock when null.</param>
    public FakeTool(string name, string? description = null, JsonElement? jsonSchema = null, TimeProvider? time = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        Description = description ?? $"The fake tool {name}.";
        JsonSchema = jsonSchema ?? AnyObjectSchema;
        Time = time ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public override string Name { get; }

    /// <inheritdoc />
    public override string Description { get; }

    /// <inheritdoc />
    public override JsonElement JsonSchema { get; }

    /// <summary>The clock of the tool's delays and of its calls' times.</summary>
    public TimeProvider Time { get; set; }

    /// <summary>The calls received, in order.</summary>
    public IReadOnlyList<FakeToolCall> Calls => [.. _calls];

    /// <summary>Scripts the results, returned in order; the last is returned again once the others are used.</summary>
    /// <param name="results">The results.</param>
    /// <returns>This tool.</returns>
    public FakeTool Returns(params object?[] results)
    {
        ArgumentNullException.ThrowIfNull(results);
        foreach (var result in results)
        {
            _results.Enqueue(result);
        }

        return this;
    }

    /// <summary>Makes the tool throw instead of answering.</summary>
    /// <param name="failure">The exception to throw.</param>
    /// <param name="times">How many calls fail before it answers again; every call when null.</param>
    /// <returns>This tool.</returns>
    public FakeTool Fails(Exception failure, int? times = null)
    {
        ArgumentNullException.ThrowIfNull(failure);
        lock (_gate)
        {
            _failure = failure;
            _failuresLeft = times ?? int.MaxValue;
        }

        return this;
    }

    /// <summary>Makes the tool wait before it answers, on its clock, so that a fake clock drives a timeout without a real delay.</summary>
    /// <param name="delay">The wait.</param>
    /// <returns>This tool.</returns>
    public FakeTool Delays(TimeSpan delay)
    {
        _delay = delay;
        return this;
    }

    /// <summary>Makes every call wait until <see cref="Release"/> is called, or the call is cancelled.</summary>
    /// <returns>This tool.</returns>
    public FakeTool Blocks()
    {
        lock (_gate)
        {
            _block ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        return this;
    }

    /// <summary>Releases the calls that <see cref="Blocks"/> holds, and the calls to come.</summary>
    public void Release()
    {
        TaskCompletionSource? block;
        lock (_gate)
        {
            block = _block;
            _block = null;
        }

        block?.TrySetResult();
    }

    /// <inheritdoc />
    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        _calls.Enqueue(new FakeToolCall(new Dictionary<string, object?>(arguments, StringComparer.Ordinal), Time.GetUtcNow()));
        Task? block;
        lock (_gate)
        {
            block = _block?.Task;
        }

        if (block is not null)
        {
            await block.WaitAsync(cancellationToken);
        }

        if (_delay > TimeSpan.Zero)
        {
            await Task.Delay(_delay, Time, cancellationToken);
        }

        lock (_gate)
        {
            if (_failure is not null && _failuresLeft > 0)
            {
                _failuresLeft--;
                throw _failure;
            }
        }

        if (_results.TryDequeue(out var result))
        {
            _last = result;
        }

        return _last;
    }
}
