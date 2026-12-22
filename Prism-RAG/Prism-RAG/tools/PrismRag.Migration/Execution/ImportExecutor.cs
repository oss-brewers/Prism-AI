using PrismRag.Migration.Planning;
using PrismRag.Migration.Reporting;

namespace PrismRag.Migration.Execution;

/// <summary>
/// Runs a plan against a target (FR-MIG-001, FR-MIG-003): each step in order, keyed by the source's id in the import
/// ledger. A step the ledger records is not made again: it is left as it is when its fingerprint is the same, and brought
/// up to date when the source changed. A step that fails is reported and the run goes on with every step that does not
/// need it; the steps that do are reported as blocked. A second run therefore makes nothing new, and a run after a
/// partial failure carries on with what is left.
/// </summary>
internal sealed class ImportExecutor(IImportTarget target, ImportLedger ledger, TimeProvider timeProvider)
{
    /// <summary>Runs the plan; its report gets the outcome of every step.</summary>
    /// <param name="plan">The plan.</param>
    /// <param name="options">The operator's options, with the credentials for provider instances.</param>
    /// <param name="cancellationToken">Stops the run between two steps, or during one; the ledger keeps what completed.</param>
    /// <returns>The plan's report, with the steps' outcomes.</returns>
    public async Task<MigrationReport> RunAsync(ImportPlan plan, ImportOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(options);
        var report = plan.Report;
        var context = new StepContext(plan, ledger, options, report);
        var failed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in plan.Steps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (step.DependsOn.FirstOrDefault(failed.Contains) is { } blocker)
            {
                failed.Add(step.Key);
                report.Record(new StepRecord(step.Key, step.Kind, step.Title, StepOutcome.Blocked, null));
                report.Add(FindingKind.Error, step.Kind, step.Title, $"Not tried: it needs {plan.Find(blocker)?.Title ?? blocker}, which did not complete.");
                continue;
            }

            try
            {
                await RunStepAsync(step, context, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is ImportTargetException or HttpRequestException or IOException or UnauthorizedAccessException or InvalidOperationException
                || (failure is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                // A resource an earlier run made is still there when its update fails: what needs it goes on.
                var existing = ledger.Find(step.Key);
                if (existing is null)
                {
                    failed.Add(step.Key);
                }

                report.Record(new StepRecord(step.Key, step.Kind, step.Title, StepOutcome.Failed, existing?.Target));
                report.Add(FindingKind.Error, step.Kind, step.Title, failure is OperationCanceledException ? "The deployment did not answer in time." : failure.Message);
            }
        }

        return report;
    }

    /// <summary>Records what a run would do, without a target: each step planned, or unchanged when the ledger has it as it is.</summary>
    /// <param name="plan">The plan.</param>
    /// <param name="ledger">The ledger of earlier runs, if there is one.</param>
    /// <returns>The plan's report, with the steps' outcomes.</returns>
    public static MigrationReport Preview(ImportPlan plan, ImportLedger ledger)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(ledger);
        foreach (var step in plan.Steps)
        {
            var entry = ledger.Find(step.Key);
            var outcome = entry is not null && entry.Fingerprint == step.Fingerprint ? StepOutcome.Unchanged : StepOutcome.Planned;
            plan.Report.Record(new StepRecord(step.Key, step.Kind, step.Title, outcome, entry?.Target));
        }

        return plan.Report;
    }

    private async Task RunStepAsync(PlanStep step, StepContext context, CancellationToken cancellationToken)
    {
        var report = context.Report;
        var fingerprint = step.Fingerprint;
        var entry = ledger.Find(step.Key);
        if (entry is null)
        {
            var created = await target.CreateAsync(step, context, cancellationToken).ConfigureAwait(false);
            ledger.Record(step.Key, new LedgerEntry(created, fingerprint, step.Kind, timeProvider.GetUtcNow()));
            report.Record(new StepRecord(step.Key, step.Kind, step.Title, StepOutcome.Created, created));
            return;
        }

        if (entry.Fingerprint == fingerprint)
        {
            report.Record(new StepRecord(step.Key, step.Kind, step.Title, StepOutcome.Unchanged, entry.Target));
            return;
        }

        if (await target.UpdateAsync(step, entry.Target, context, cancellationToken).ConfigureAwait(false))
        {
            ledger.Record(step.Key, entry with { Fingerprint = fingerprint, At = timeProvider.GetUtcNow() });
            report.Record(new StepRecord(step.Key, step.Kind, step.Title, StepOutcome.Updated, entry.Target));
            return;
        }

        report.Record(new StepRecord(step.Key, step.Kind, step.Title, StepOutcome.Unchanged, entry.Target));
        report.Add(FindingKind.Warning, step.Kind, step.Title, "It changed in the source since the run that imported it, and an import does not change this kind of resource: delete it in Prism-RAG and its entry in the ledger to import it again.");
    }
}
