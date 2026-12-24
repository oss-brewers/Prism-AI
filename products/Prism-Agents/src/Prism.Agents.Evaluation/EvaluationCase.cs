using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Runs;

namespace Prism.Agents.Evaluation;

/// <summary>One case of an evaluation set (design 13, section 7; EVL-3): what the user says, the conversation before it where there is one, what
/// the run is expected to do, and tags that group cases in a report.</summary>
public sealed record EvaluationCase
{
    private readonly IReadOnlyList<ChatMessage> _history = [];
    private readonly IReadOnlyList<string> _tags = [];

    /// <summary>The case's identifier, unique within its set: the key of the case in a report and in a baseline.</summary>
    public required string Id { get; init; }

    /// <summary>What the user says.</summary>
    public required string Input { get; init; }

    /// <summary>The conversation before the input, oldest first; none when empty. It is given to the run before the input.</summary>
    public IReadOnlyList<ChatMessage> History { get => _history; init => _history = [.. value ?? throw new ArgumentNullException(nameof(value))]; }

    /// <summary>Tags that group cases in a report, such as <c>refunds</c>.</summary>
    public IReadOnlyList<string> Tags { get => _tags; init => _tags = [.. value ?? throw new ArgumentNullException(nameof(value))]; }

    /// <summary>What the run is expected to do. An evaluator scores only what is expected of it; with nothing expected, the run is expected to
    /// complete.</summary>
    public EvaluationExpectations Expect { get; init; } = new();
}

/// <summary>What a case expects of its run. Each built-in evaluator reads its own part and scores nothing when the part is not given.</summary>
public sealed record EvaluationExpectations
{
    private readonly IReadOnlyList<string> _toolsCalled = [];
    private readonly IReadOnlyList<string> _toolsNotCalled = [];
    private readonly IReadOnlyList<string> _outputContains = [];
    private readonly IReadOnlyList<string> _citedSources = [];

    /// <summary>The run's terminal status; <see cref="RunStatus.Completed"/> when neither this nor <see cref="EndReason"/> is given.</summary>
    public RunStatus? Status { get; init; }

    /// <summary>Why the run ends.</summary>
    public RunEndReason? EndReason { get; init; }

    /// <summary>Tools the run must call, each at least once.</summary>
    public IReadOnlyList<string> ToolsCalled { get => _toolsCalled; init => _toolsCalled = [.. value ?? throw new ArgumentNullException(nameof(value))]; }

    /// <summary>Tools the run must not call.</summary>
    public IReadOnlyList<string> ToolsNotCalled { get => _toolsNotCalled; init => _toolsNotCalled = [.. value ?? throw new ArgumentNullException(nameof(value))]; }

    /// <summary>Tools in the order their first calls must come; other calls may come between them. Not checked when null.</summary>
    public IReadOnlyList<string>? ToolOrder { get; init; }

    /// <summary>The final answer exactly, compared after trimming white space at its ends.</summary>
    public string? OutputEquals { get; init; }

    /// <summary>Texts the final answer must contain, compared without regard to case.</summary>
    public IReadOnlyList<string> OutputContains { get => _outputContains; init => _outputContains = [.. value ?? throw new ArgumentNullException(nameof(value))]; }

    /// <summary>A regular expression the final answer must match.</summary>
    public string? OutputMatches { get; init; }

    /// <summary>A JSON schema the structured output, or the final answer read as JSON, must match.</summary>
    public JsonElement? OutputSchema { get; init; }

    /// <summary>Whether the final answer must cite at least one source.</summary>
    public bool CitationsRequired { get; init; }

    /// <summary>The sources a citation may name, by URL, file or title; when empty, a citation must name a source that the run's tools returned.</summary>
    public IReadOnlyList<string> CitedSources { get => _citedSources; init => _citedSources = [.. value ?? throw new ArgumentNullException(nameof(value))]; }

    /// <summary>The most the run may cost, in the currency of its prices.</summary>
    public decimal? MaxCost { get; init; }

    /// <summary>The most steps the run may take.</summary>
    public int? MaxSteps { get; init; }

    /// <summary>The most tokens, input and output, the run's model calls may use.</summary>
    public long? MaxTokens { get; init; }

    /// <summary>Whether the case says anything about the citations of the answer.</summary>
    internal bool ExpectsCitations => CitationsRequired || CitedSources.Count > 0;
}
