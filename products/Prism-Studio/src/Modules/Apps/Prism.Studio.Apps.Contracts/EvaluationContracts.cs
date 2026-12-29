using System.Text.Json;
using Prism.Studio.Artefacts;

namespace Prism.Studio.Apps;

/// <summary>The latest run of an evaluation set against an app's version: whether it passed, and its result in words.</summary>
/// <param name="Passed">Whether the run passed the set's threshold.</param>
/// <param name="Result">Its result, such as <c>38 of 40 cases passed (95%); 100% required</c>.</param>
public sealed record EvaluationOutcome(bool Passed, string Result)
{
    /// <summary>The evaluation run.</summary>
    public string? Run { get; init; }
}

/// <summary>An evaluation set as an app names it in its gate: its identifier, its slug and the design it evaluates.</summary>
/// <param name="Id">The set.</param>
/// <param name="Slug">Its slug.</param>
/// <param name="Design">The design it evaluates.</param>
public sealed record EvaluationSetRef(Guid Id, string Slug, Guid Design);

/// <summary>The results of evaluation sets, as the gate of a live version reads them (T9.3, T11.5): the Operate module keeps the sets and their runs;
/// the Apps module reads them through this contract.</summary>
public interface IEvaluationResults
{
    /// <summary>The latest finished run of a set against a version of an app's design; null when there is none.</summary>
    ValueTask<EvaluationOutcome?> LatestAsync(WorkspaceId workspace, Guid set, Guid app, int version, CancellationToken ct);

    /// <summary>The sets among those named, by identifier or slug, that the workspace has; a name that is none of its sets is left out.</summary>
    ValueTask<IReadOnlyList<EvaluationSetRef>> FindSetsAsync(WorkspaceId workspace, IReadOnlyCollection<string> sets, CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<EvaluationSetRef>>([]);
}

/// <summary>No evaluation sets, for a host without the Operate module: a set an app names has no run against any version, so it holds the gate shut.</summary>
public sealed class NoEvaluationResults : IEvaluationResults
{
    /// <inheritdoc />
    public ValueTask<EvaluationOutcome?> LatestAsync(WorkspaceId workspace, Guid set, Guid app, int version, CancellationToken ct) => ValueTask.FromResult<EvaluationOutcome?>(null);
}

/// <summary>A turn of the conversation before a case's input.</summary>
/// <param name="Role"><c>user</c>, <c>assistant</c> or <c>system</c>.</param>
/// <param name="Text">What was said.</param>
public sealed record EvaluationTurn(string Role, string Text);

/// <summary>One case of an evaluation set, run as a run of a design's entry (T11.5; design 09, section 1.4): a test run as the person who started
/// the evaluation, with the mode and the trigger <c>evaluation</c>, no app and no session.</summary>
/// <param name="Principal">Who the run carries: the person who started the evaluation, with the permissions of an evaluation.</param>
/// <param name="Design">The design.</param>
/// <param name="Entry">The entry artefact: a version's, or a draft's test publication.</param>
/// <param name="Input">What the user says.</param>
public sealed record EvaluationCaseRun(Principal Principal, Guid Design, ArtefactRef Entry, string Input)
{
    /// <summary>The conversation before the input, oldest first.</summary>
    public IReadOnlyList<EvaluationTurn> History { get; init; } = [];

    /// <summary>The design's version, for a run of a version; null for a draft.</summary>
    public Guid? DesignVersion { get; init; }

    /// <summary>The version's number, for a run of a version.</summary>
    public int? Version { get; init; }

    /// <summary>The key of the case's run: a run started with it before is followed again rather than started anew, so that an evaluation taken up
    /// after a restart repeats no run.</summary>
    public string? IdempotencyKey { get; init; }

    /// <summary>The longest the case's run may take before it is cancelled and recorded as ended by the time limit.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(10);
}

/// <summary>A source the run's tools or context returned, by its identifiers.</summary>
/// <param name="Number">Its number, as the answer's markers name it.</param>
/// <param name="Identifiers">What names it: its URL, document, document's name or dataset.</param>
public sealed record EvaluationSource(int Number, IReadOnlyList<string> Identifiers);

/// <summary>What a case's run did, as the components recorded it: how it ended, its answer, the tools it called, what it cited, and what it took.</summary>
/// <param name="Run">The run, once it started.</param>
/// <param name="Status">The run's status in the component's words: <c>Completed</c>, <c>Failed</c>, <c>Cancelled</c>, <c>WaitingForApproval</c>,
/// <c>WaitingForInput</c>, <c>Suspended</c>.</param>
public sealed record EvaluationObservation(RunId? Run, string Status)
{
    /// <summary>Why the run ended, as a member of the component's end reasons (<c>Completed</c>, <c>StepLimit</c>, …); null when not known.</summary>
    public string? EndReason { get; init; }

    /// <summary>The code of the error a run that did not complete ended with.</summary>
    public string? ErrorCode { get; init; }

    /// <summary>The error's message, for a person.</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>The final answer's text.</summary>
    public string? Output { get; init; }

    /// <summary>The final answer's structured output.</summary>
    public JsonElement? StructuredOutput { get; init; }

    /// <summary>The tools the run called, in the order of their calls.</summary>
    public IReadOnlyList<string> ToolsCalled { get; init; } = [];

    /// <summary>What the run's tools returned, as text, for a citation that names a source by URL or title.</summary>
    public IReadOnlyList<string> ToolResults { get; init; } = [];

    /// <summary>The passages that reached the model.</summary>
    public IReadOnlyList<EvaluationSource> Sources { get; init; } = [];

    /// <summary>The numbers of the passages the answer cites, in order; a number without a passage is a citation that does not resolve.</summary>
    public IReadOnlyList<int> Cited { get; init; } = [];

    /// <summary>The cost; null when a model had no price.</summary>
    public decimal? Cost { get; init; }

    /// <summary>The currency of the cost.</summary>
    public string? Currency { get; init; }

    /// <summary>The steps the run took.</summary>
    public int Steps { get; init; }

    /// <summary>The tokens of its model calls, input and output.</summary>
    public long Tokens { get; init; }

    /// <summary>How long the run took.</summary>
    public TimeSpan Duration { get; init; }
}

/// <summary>Runs the cases of evaluation sets through the app runner (T11.5): starts the case's run, follows it to its end, and reads what it did
/// from the components. A run that waits for a person is cancelled once seen waiting, and its observation says what it waited for.</summary>
public interface IEvaluationCaseRunner
{
    /// <summary>Runs a case to its end; a failure to start is Studio's or the component's error. Cancelling <paramref name="ct"/> cancels the run in
    /// its component.</summary>
    Task<Result<EvaluationObservation>> RunAsync(EvaluationCaseRun request, CancellationToken ct);
}

/// <summary>What a run gives a new case (T11.5, "save as a case"): its input, the conversation before it, and what it did.</summary>
/// <param name="Run">The run.</param>
/// <param name="Design">The design it ran.</param>
public sealed record RunCaseSource(RunId Run, Guid Design)
{
    /// <summary>The user's message; null when Studio does not keep it, as for a test run from the canvas.</summary>
    public string? Input { get; init; }

    /// <summary>The conversation before it, oldest first.</summary>
    public IReadOnlyList<EvaluationTurn> History { get; init; } = [];

    /// <summary>The run's final status, in the component's words; null while it goes.</summary>
    public string? Status { get; init; }

    /// <summary>The tools it called, in order.</summary>
    public IReadOnlyList<string> ToolsCalled { get; init; } = [];

    /// <summary>Its answer.</summary>
    public string? Output { get; init; }
}

/// <summary>Reads what a run of the workspace gives a new case; null when the workspace has no such run, or the caller may not read it.</summary>
public interface IRunCaseSources
{
    /// <summary>The run's input and what it did.</summary>
    ValueTask<RunCaseSource?> FindAsync(Principal by, RunId run, CancellationToken ct);
}

/// <summary>The apps whose live version an evaluation set gates (T11.5): a set an app's gate names is not deleted, since the gate would stay shut.</summary>
public interface IEvaluationGateUsers
{
    /// <summary>The slugs of the workspace's apps whose gate names the set, in order.</summary>
    ValueTask<IReadOnlyList<string>> AppsGatedByAsync(WorkspaceId workspace, Guid set, CancellationToken ct);
}
