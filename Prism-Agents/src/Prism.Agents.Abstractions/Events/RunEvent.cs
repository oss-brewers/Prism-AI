using System.Globalization;

namespace Prism.Agents.Events;

/// <summary>An event of a run (design 04, section 7.1; AGT-5): what a caller receives while the run is running, and what a host stores as its
/// history. Every event names the run, its root, the agent that produced it and that agent's parent (ORC-6). A stored event has the host's
/// gap-free sequence and is delivered at least once; a transient event, a text delta, is delivered live, never stored, and has the sequence 0.
/// Events carry identifiers and hashes, never tool arguments or results, which are in the journal.</summary>
public abstract record RunEvent
{
    private protected RunEvent()
    {
    }

    /// <summary>The wire name of the event's type, such as <c>step.started</c>.</summary>
    public abstract string Type { get; }

    /// <summary>The event's stable identifier, <c>&lt;run id&gt;:&lt;sequence&gt;</c>, for a stored event; empty for a transient one.</summary>
    public string Id => Sequence > 0 ? string.Create(CultureInfo.InvariantCulture, $"{Run}:{Sequence}") : string.Empty;

    /// <summary>The run.</summary>
    public required RunId Run { get; init; }

    /// <summary>The root of the run's tree; the run itself for a root run.</summary>
    public required RunId RootRun { get; init; }

    /// <summary>The run that started this one, for a child run.</summary>
    public RunId? ParentRun { get; init; }

    /// <summary>The agent that produced the event.</summary>
    public required string Agent { get; init; }

    /// <summary>The agent of the parent run, for a child run.</summary>
    public string? ParentAgent { get; init; }

    /// <summary>The parent's tool call that started the run, for a child run.</summary>
    public string? ParentCallId { get; init; }

    /// <summary>The step the event belongs to, where it belongs to one.</summary>
    public int? Step { get; init; }

    /// <summary>The host's sequence: gap-free from 1 among a run's stored events; 0 for a transient event, and before the host sets it.</summary>
    public long Sequence { get; init; }

    /// <summary>When the event happened.</summary>
    public required DateTimeOffset At { get; init; }

    /// <summary>Whether the event is of a dry run, whose tools with side effects are not executed (design 04, section 9.5; AGT-17), so that it is
    /// never mistaken for an event of a real run.</summary>
    public bool DryRun { get; init; }

    /// <summary>The version of the event's schema.</summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>Whether the event is delivered live and never stored: a text delta.</summary>
    public virtual bool IsTransient => false;
}
