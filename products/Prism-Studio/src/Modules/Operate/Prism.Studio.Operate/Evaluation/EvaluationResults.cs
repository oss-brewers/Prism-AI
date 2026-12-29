using System.Globalization;
using Prism.Studio.Apps;

namespace Prism.Studio.Operate.Evaluation;

/// <summary>The gate of T9.3, now real (T11.5; design 09, section 1.4): an app's live version cannot be set to a version whose latest finished run of a
/// named set failed or is missing. A run that is queued, running or cancelled is no result: the latest that passed or failed decides.</summary>
/// <param name="store">The tables of evaluation.</param>
public sealed class EvaluationResults(EvaluationStore store) : IEvaluationResults
{
    /// <inheritdoc />
    public async ValueTask<EvaluationOutcome?> LatestAsync(WorkspaceId workspace, Guid set, Guid app, int version, CancellationToken ct)
    {
        var run = await store.LatestFinishedAsync(workspace, set, version, ct);
        return run is null ? null : new EvaluationOutcome(run.State == EvaluationRunStates.Passed, ResultOf(run)) { Run = run.Id.ToString("D") };
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<EvaluationSetRef>> FindSetsAsync(WorkspaceId workspace, IReadOnlyCollection<string> sets, CancellationToken ct) =>
        store.FindSetsAsync(workspace, sets, ct);

    /// <summary>A run's result in words: <c>38 of 40 cases passed (95%); 100% required</c>.</summary>
    public static string ResultOf(EvaluationRunRow run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var rate = run.Total == 0 ? 0m : (decimal)run.Passed / run.Total;
        var text = string.Create(CultureInfo.InvariantCulture, $"{run.Passed} of {run.Total} cases passed ({EvaluationStore.Percent(rate)}); {EvaluationStore.Percent(run.MinPassRate)} required");
        return run.Error is { } error ? $"{text}; {error}" : text;
    }
}
