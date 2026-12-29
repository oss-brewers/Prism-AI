using System.Text.Json;

namespace Prism.Studio.Server.Runs;

/// <summary>The body of <c>POST …/apps/{app}/runs</c> (L09, section 3.2).</summary>
public sealed record StartRunBody
{
    /// <summary>What the run is given.</summary>
    public RunInputBody? Input { get; init; }

    /// <summary>The session to continue; a new one when left out.</summary>
    public Guid? Session { get; init; }

    /// <summary>Whether the answer is the run's event stream.</summary>
    public bool Stream { get; init; }

    /// <summary>How long to wait for the run to end, as an ISO 8601 duration of at most two minutes; the answer is <c>202</c> when it has not.</summary>
    public string? Wait { get; init; }

    /// <summary>Whether the run is a dry run.</summary>
    public bool DryRun { get; init; }
}

/// <summary>A run's input.</summary>
public sealed record RunInputBody
{
    /// <summary>The text.</summary>
    public string? Text { get; init; }

    /// <summary>The fields, an object.</summary>
    public JsonElement? Fields { get; init; }
}

/// <summary>The body of a control: <c>cancel</c>, <c>suspend</c>, <c>resume</c>.</summary>
public sealed record ControlBody
{
    /// <summary>Why.</summary>
    public string? Reason { get; init; }
}

/// <summary>The body of an answer to a run's question.</summary>
public sealed record AnswerBody
{
    /// <summary>The answer.</summary>
    public JsonElement Values { get; init; }
}

/// <summary>A run, as <c>GET /runs/{run}</c> answers it (L09, section 3.3).</summary>
public sealed record RunView
{
    /// <summary>The run's identifier.</summary>
    public required string Id { get; init; }

    /// <summary><c>queued</c>, <c>running</c>, <c>waiting</c>, <c>suspended</c>, <c>completed</c>, <c>failed</c>, <c>cancelled</c> or <c>expired</c>.</summary>
    public required string Status { get; init; }

    /// <summary><c>agents</c> or <c>workflow</c>.</summary>
    public required string Component { get; init; }

    /// <summary>The app.</summary>
    public AppView? App { get; init; }

    /// <summary>The design it ran.</summary>
    public RunDesignView? Design { get; init; }

    /// <summary>The number of the design's version it ran; absent for a test of a draft.</summary>
    public int? Version { get; init; }

    /// <summary><c>live</c>, <c>test</c> or <c>evaluation</c>.</summary>
    public required string Mode { get; init; }

    /// <summary>What started it.</summary>
    public required string Trigger { get; init; }

    /// <summary>Who started it.</summary>
    public required StartedByView StartedBy { get; init; }

    /// <summary>The session.</summary>
    public Guid? SessionId { get; init; }

    /// <summary>When it started.</summary>
    public DateTimeOffset StartedAt { get; init; }

    /// <summary>When it ended.</summary>
    public DateTimeOffset? FinishedAt { get; init; }

    /// <summary>What waits for a person, by inbox identifier.</summary>
    public IReadOnlyList<WaitingView>? WaitingFor { get; init; }

    /// <summary>What it cost.</summary>
    public UsageView? Usage { get; init; }

    /// <summary>The passages that reached the model, in order of number, once the run has ended (T10.5): what its answer may cite.</summary>
    public IReadOnlyList<RunSourceView>? Sources { get; init; }

    /// <summary>Where to read more.</summary>
    public required RunLinksView Links { get; init; }
}

/// <summary>A passage that reached a run's model (T10.5): its number, which the answer cites it by, and where it comes from.</summary>
/// <param name="Number">Its number in the run.</param>
/// <param name="Document">Its document.</param>
public sealed record RunSourceView(int Number, string Document)
{
    /// <summary>The document's name.</summary>
    public string? DocumentName { get; init; }

    /// <summary>The dataset.</summary>
    public string? Dataset { get; init; }

    /// <summary>The chunk, which the source viewer opens the document at.</summary>
    public string? Chunk { get; init; }

    /// <summary>The pages it comes from.</summary>
    public IReadOnlyList<int> Pages { get; init; } = [];

    /// <summary>Its relevance as the knowledge source ranked it.</summary>
    public double Score { get; init; }

    /// <summary>The step whose provider or tool supplied it first.</summary>
    public int Step { get; init; }

    /// <summary>What supplied it: a provider's key or a tool's name.</summary>
    public string? Origin { get; init; }
}

/// <summary>An app, as a run names it.</summary>
public sealed record AppView(Guid Id, string Slug);

/// <summary>Who started a run.</summary>
public sealed record StartedByView(string Kind, string Id);

/// <summary>Something a run waits for.</summary>
public sealed record WaitingView(string Id, string Kind, string RequestId);

/// <summary>What a run cost: a decimal string with its currency.</summary>
public sealed record UsageView(string Cost, string Currency);

/// <summary>A design, as a run names it.</summary>
/// <param name="Id">The design.</param>
/// <param name="Slug">Its slug.</param>
/// <param name="Kind">Its kind: agent, team, flow or context.</param>
public sealed record RunDesignView(Guid Id, string? Slug, string? Kind)
{
    /// <summary>Its solution's slug.</summary>
    public string? Solution { get; init; }
}

/// <summary>A run's links.</summary>
/// <param name="Events">Its event stream.</param>
public sealed record RunLinksView(string Events)
{
    /// <summary>The run.</summary>
    public string Self { get; init; } = string.Empty;

    /// <summary>Its trace.</summary>
    public string? Trace { get; init; }

    /// <summary>The version of the design it ran, whose canvas shows it.</summary>
    public string? Canvas { get; init; }
}

/// <summary>A run's output.</summary>
public sealed record RunOutputView
{
    /// <summary>The text.</summary>
    public string? Text { get; init; }

    /// <summary>The structured output.</summary>
    public JsonElement? Structured { get; init; }
}

/// <summary>The answer of a start: the run and, when it ended within the wait, its output.</summary>
public sealed record RunResult(RunView Run)
{
    /// <summary>The output, when the run completed.</summary>
    public RunOutputView? Output { get; init; }

    /// <summary>The address of the run's event stream.</summary>
    public required string Events { get; init; }
}
