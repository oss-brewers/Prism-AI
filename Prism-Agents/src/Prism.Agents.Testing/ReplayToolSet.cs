using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Prism.Agents.Testing;

/// <summary>Stands in for real tools with what a cassette recorded (design 13, section 4; EVL-2; WP-8.6): a call is matched by the tool's name
/// and its arguments, in canonical form, and gets the recorded result or failure, in the order recorded. A call the cassette does not hold fails,
/// and is kept in <see cref="Misses"/>, which <see cref="VerifyNoMisses"/> and the test host's <c>RunAsync</c> turn into a failure of the test
/// that names the call.</summary>
public sealed class ReplayToolSet
{
    private readonly Dictionary<string, AIFunction> _tools = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Tool, string Arguments), Queue<RecordedToolCall>> _calls = [];
    private readonly List<string> _misses = [];
    private readonly Lock _gate = new();

    /// <summary>Replays a cassette's tool calls.</summary>
    /// <param name="cassette">The cassette.</param>
    /// <param name="declarations">Tools whose name, description and schema the replayed tools take, for a tool the recording never called; the
    /// real tools may be given, and are never invoked.</param>
    public ReplayToolSet(AgentCassette cassette, IEnumerable<AIFunction>? declarations = null)
    {
        ArgumentNullException.ThrowIfNull(cassette);
        foreach (var call in cassette.ToolCalls)
        {
            var key = (call.Tool, call.Arguments);
            if (!_calls.TryGetValue(key, out var queue))
            {
                _calls[key] = queue = new Queue<RecordedToolCall>();
            }

            queue.Enqueue(call);
        }

        foreach (var tool in cassette.Tools)
        {
            _tools[tool.Name] = new Replayed(tool.Name, tool.Description, tool.Schema, this);
        }

        foreach (var tool in declarations ?? [])
        {
            ArgumentNullException.ThrowIfNull(tool, nameof(declarations));
            _tools.TryAdd(tool.Name, new Replayed(tool.Name, tool.Description, tool.JsonSchema, this));
        }
    }

    /// <summary>The replayed tools, to give to an agent in place of the real ones.</summary>
    public IReadOnlyList<AIFunction> Tools => [.. _tools.Values];

    /// <summary>The calls that the cassette did not hold, each described with its tool and arguments.</summary>
    public IReadOnlyList<string> Misses
    {
        get
        {
            lock (_gate)
            {
                return [.. _misses];
            }
        }
    }

    /// <summary>A replayed tool, by name.</summary>
    /// <param name="name">The tool's name.</param>
    /// <returns>The replayed tool.</returns>
    /// <exception cref="KeyNotFoundException">The cassette recorded no such tool, and none was declared.</exception>
    public AIFunction this[string name] => _tools.TryGetValue(name, out var tool)
        ? tool
        : throw new KeyNotFoundException($"The cassette recorded no call of a tool '{name}'; give the real tool as a declaration to replay a tool that was never called.");

    /// <summary>Fails when a call was not in the cassette.</summary>
    /// <exception cref="ToolReplayMissException">A call missed; the message names every call that did.</exception>
    public void VerifyNoMisses()
    {
        var misses = Misses;
        if (misses.Count > 0)
        {
            throw new ToolReplayMissException(string.Join(Environment.NewLine, misses));
        }
    }

    private object? Answer(string tool, AIFunctionArguments arguments)
    {
        var canonical = ToolArguments.Canonical(arguments);
        RecordedToolCall? call = null;
        lock (_gate)
        {
            if (_calls.TryGetValue((tool, canonical), out var queue) && queue.Count > 0)
            {
                call = queue.Dequeue();
            }
            else
            {
                var recorded = _calls.Where(c => c.Key.Tool == tool && c.Value.Count > 0).Select(c => c.Key.Arguments).ToList();
                var miss = $"The tool '{tool}' was called with {canonical}, which the cassette does not hold"
                    + (recorded.Count == 0 ? $"; it holds no call of '{tool}' left to replay." : $"; it holds calls of '{tool}' with {string.Join(", ", recorded)}.");
                _misses.Add(miss);
                throw new ToolReplayMissException(miss);
            }
        }

        if (call.Failure is { } failure)
        {
            throw new ReplayedToolFailure(failure);
        }

        return call.Result is { ValueKind: JsonValueKind.String } text ? text.GetString() : call.Result;
    }

    private sealed class Replayed(string name, string description, JsonElement schema, ReplayToolSet set) : AIFunction
    {
        public override string Name => name;

        public override string Description => description;

        public override JsonElement JsonSchema => schema;

        protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(set.Answer(name, arguments));
        }
    }

    /// <summary>The failure a recorded call ended with, thrown again.</summary>
    private sealed class ReplayedToolFailure(string message) : Exception(message);
}

/// <summary>A tool call that a cassette did not hold.</summary>
public sealed class ToolReplayMissException : InvalidOperationException
{
    /// <summary>Creates the exception.</summary>
    public ToolReplayMissException()
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">The call that missed, with its tool and arguments.</param>
    public ToolReplayMissException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="inner">The cause.</param>
    public ToolReplayMissException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
