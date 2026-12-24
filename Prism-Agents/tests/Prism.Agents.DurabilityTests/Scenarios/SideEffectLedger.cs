using System.Collections.Concurrent;
using Microsoft.Extensions.AI;
using Prism.Agents.DurabilityTests.Rig;
using Prism.Agents.Tools;

namespace Prism.Agents.DurabilityTests.Scenarios;

/// <summary>One execution of a tool: what ran, for which call, in which process.</summary>
public sealed record SideEffect(string Tool, string CallId, string Run, string Process);

/// <summary>Records every execution of the scenarios' tools outside the database (plan 05, WP-4.13), so that a side effect that is repeated is
/// seen, whatever the journal says. A tool of a dead process does not run.</summary>
public sealed class SideEffectLedger
{
    private readonly ConcurrentQueue<SideEffect> _effects = new();

    public IReadOnlyList<SideEffect> Effects => [.. _effects];

    /// <summary>A tool that records its executions here, for the process behind <paramref name="gate"/>.</summary>
    public AIFunction Tool(string name, string description, string result, ProcessGate gate) =>
        ToolFunctions.Create((string number, ToolContext context) =>
        {
            gate.ThrowIfDead();
            _effects.Enqueue(new SideEffect(name, context.CallId, context.Run.ToString(), gate.Process));
            return $"{result} ({number})";
        }, name, description);
}
