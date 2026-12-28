using System.Text.Json;
using Prism.Studio.Apps;

namespace Prism.Studio.Operate.Evaluation;

/// <summary>An evaluation set as the routes give it.</summary>
public sealed record EvaluationSetView
{
    /// <summary>The set.</summary>
    public required Guid Id { get; init; }

    /// <summary>Its slug.</summary>
    public required string Slug { get; init; }

    /// <summary>Its name.</summary>
    public required string Name { get; init; }

    /// <summary>The design it evaluates, by slug.</summary>
    public required string Design { get; init; }

    /// <summary>The design's identifier.</summary>
    public required Guid DesignId { get; init; }

    /// <summary>The design's solution, by slug.</summary>
    public required string Solution { get; init; }

    /// <summary>How many cases it has.</summary>
    public required int Cases { get; init; }

    /// <summary>The quality graders it asks the model grader for.</summary>
    public IReadOnlyList<string> Graders { get; init; } = [];

    /// <summary>The share of cases a run must pass, 0 to 1.</summary>
    public required decimal MinPassRate { get; init; }

    /// <summary>The agent the component's files name.</summary>
    public string? Agent { get; init; }

    /// <summary>When it was made.</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>Its latest run.</summary>
    public EvaluationLastRunView? LastRun { get; init; }
}

/// <summary>A set's latest run, in brief.</summary>
public sealed record EvaluationLastRunView
{
    /// <summary>The run.</summary>
    public required Guid Id { get; init; }

    /// <summary>The version it ran; absent for a draft.</summary>
    public int? Version { get; init; }

    /// <summary>Its state.</summary>
    public required string State { get; init; }

    /// <summary>The cases that passed.</summary>
    public required int Passed { get; init; }

    /// <summary>The cases it runs.</summary>
    public required int Total { get; init; }

    /// <summary>When it was started.</summary>
    public required DateTimeOffset At { get; init; }
}

/// <summary>A case of a set, in the component's form with Studio's identifier.</summary>
public sealed record EvaluationCaseView
{
    /// <summary>The case.</summary>
    public required Guid Id { get; init; }

    /// <summary>Its identifier within the set: the component's <c>id</c>.</summary>
    public required string Key { get; init; }

    /// <summary>What the user says.</summary>
    public required string Input { get; init; }

    /// <summary>The conversation before it.</summary>
    public IReadOnlyList<EvaluationTurn> History { get; init; } = [];

    /// <summary>Its tags.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>What is expected, as the component's <c>expect</c> object.</summary>
    public JsonElement? Expect { get; init; }

    /// <summary>Whether a run of the set runs it.</summary>
    public required bool Enabled { get; init; }

    /// <summary>The run it was saved from.</summary>
    public string? SourceRun { get; init; }
}

/// <summary>A run of a set, with its results case by case when one run is read.</summary>
public sealed record EvaluationRunView
{
    /// <summary>The run.</summary>
    public required Guid Id { get; init; }

    /// <summary>The set, by slug.</summary>
    public required string Set { get; init; }

    /// <summary>The version it runs; absent for a draft.</summary>
    public int? Version { get; init; }

    /// <summary>The hash of the draft it runs; absent for a version.</summary>
    public string? DraftHash { get; init; }

    /// <summary><c>queued</c>, <c>running</c>, <c>passed</c>, <c>failed</c> or <c>cancelled</c>.</summary>
    public required string State { get; init; }

    /// <summary>The share of its cases that have a result, 0 to 1.</summary>
    public required double Progress { get; init; }

    /// <summary>The cases that passed.</summary>
    public required int Passed { get; init; }

    /// <summary>The cases that failed or ended in an error.</summary>
    public required int Failed { get; init; }

    /// <summary>The cases that could not be graded.</summary>
    public required int NotGraded { get; init; }

    /// <summary>The cases it runs.</summary>
    public required int Total { get; init; }

    /// <summary>The share of cases it must pass.</summary>
    public required decimal MinPassRate { get; init; }

    /// <summary>What its cases cost, as a decimal string; absent when not known.</summary>
    public string? Cost { get; init; }

    /// <summary>Its result in words, once it has ended.</summary>
    public string? Result { get; init; }

    /// <summary>Why it could not run.</summary>
    public string? Error { get; init; }

    /// <summary>Who started it.</summary>
    public required string StartedBy { get; init; }

    /// <summary>When it was started.</summary>
    public required DateTimeOffset StartedAt { get; init; }

    /// <summary>When it ended.</summary>
    public DateTimeOffset? FinishedAt { get; init; }

    /// <summary>Its results case by case, in the set's order; given when one run is read.</summary>
    public IReadOnlyList<EvaluationResultView>? Cases { get; init; }
}

/// <summary>A case's result in a run.</summary>
public sealed record EvaluationResultView
{
    /// <summary>The case's identifier within its set.</summary>
    public required string Id { get; init; }

    /// <summary>The case.</summary>
    public required Guid Case { get; init; }

    /// <summary>What the user said.</summary>
    public required string Input { get; init; }

    /// <summary><c>passed</c>, <c>failed</c>, <c>not_graded</c> or <c>error</c>.</summary>
    public required string Outcome { get; init; }

    /// <summary>Whether it passed.</summary>
    public required bool Passed { get; init; }

    /// <summary>Why it did not pass, in a line.</summary>
    public string? Note { get; init; }

    /// <summary>The run's answer, for a caller who may read the content of runs.</summary>
    public string? Output { get; init; }

    /// <summary>The checks, in order.</summary>
    public IReadOnlyList<EvaluationCheck> Checks { get; init; } = [];

    /// <summary>The case's run, to open on its canvas.</summary>
    public string? Run { get; init; }

    /// <summary>Its cost, as a decimal string.</summary>
    public string? Cost { get; init; }

    /// <summary>How long it took, in milliseconds.</summary>
    public int? DurationMs { get; init; }

    /// <summary>The model grader's mean score, 1 to 5, where it graded.</summary>
    public double? Score { get; init; }
}

/// <summary>Two runs of one set, case by case.</summary>
/// <param name="From">The earlier run.</param>
/// <param name="To">The later run.</param>
/// <param name="Cases">The cases: those that passed and now fail first.</param>
public sealed record EvaluationComparisonView(Guid From, Guid To, IReadOnlyList<ComparedCase> Cases);

/// <summary>The body of <c>POST …/evaluation-sets</c>.</summary>
public sealed record CreateEvaluationSetBody
{
    /// <summary>Its name.</summary>
    public string? Name { get; init; }

    /// <summary>Its slug; made from the name when absent.</summary>
    public string? Slug { get; init; }

    /// <summary>The design's solution, by slug; or give the design as <c>solution/design</c>.</summary>
    public string? Solution { get; init; }

    /// <summary>The design it evaluates: its slug in the solution, or <c>solution/design</c>.</summary>
    public string? Design { get; init; }

    /// <summary>The share of cases a run must pass, 0 to 1; all when absent.</summary>
    public decimal? MinPassRate { get; init; }

    /// <summary>The quality graders: <c>relevance</c>, <c>coherence</c>, <c>fluency</c>.</summary>
    public IReadOnlyList<string>? Graders { get; init; }
}

/// <summary>The body of <c>PATCH …/evaluation-sets/{set}</c>: what is sent changes.</summary>
public sealed record UpdateEvaluationSetBody
{
    /// <summary>A new name.</summary>
    public string? Name { get; init; }

    /// <summary>A new threshold.</summary>
    public decimal? MinPassRate { get; init; }

    /// <summary>The quality graders.</summary>
    public IReadOnlyList<string>? Graders { get; init; }
}

/// <summary>The body of <c>POST …/cases:import</c>: the text of the component's <c>.json</c> or <c>.jsonl</c> file.</summary>
public sealed record ImportEvaluationCasesBody
{
    /// <summary>The file's text.</summary>
    public string? Text { get; init; }

    /// <summary>Whether its cases take the place of the set's; otherwise they are added after them.</summary>
    public bool Replace { get; init; }
}

/// <summary>What an import did.</summary>
/// <param name="Imported">How many cases it added.</param>
/// <param name="Cases">How many cases the set has now.</param>
public sealed record EvaluationImportView(int Imported, int Cases);

/// <summary>The body of <c>POST …/cases:from-run</c>, "save as a case": a run, and the builder's correction of what was expected.</summary>
public sealed record SaveRunAsCaseBody
{
    /// <summary>The run.</summary>
    public string? Run { get; init; }

    /// <summary>The case's identifier within the set; made from the run when absent.</summary>
    public string? Key { get; init; }

    /// <summary>What the user said, where Studio does not keep the run's input, or to correct it.</summary>
    public string? Input { get; init; }

    /// <summary>What is expected, as the component's <c>expect</c> object; absent, the run's own end and tool calls are expected.</summary>
    public JsonElement? Expect { get; init; }

    /// <summary>Tags of the case.</summary>
    public IReadOnlyList<string>? Tags { get; init; }
}

/// <summary>The body of <c>POST …/runs</c>: a version, or the hash of a draft.</summary>
public sealed record StartEvaluationRunBody
{
    /// <summary>The version of the set's design to run.</summary>
    public int? Version { get; init; }

    /// <summary>The hash of the draft to run, published as a test.</summary>
    public string? DraftHash { get; init; }
}
