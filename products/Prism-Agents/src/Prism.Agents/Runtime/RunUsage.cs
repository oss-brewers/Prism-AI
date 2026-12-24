using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Runtime;

/// <summary>The model calls of a run and their totals, read from its journal step by step (design 04, section 7.3): every step that has a
/// recorded response, committed or the one in flight when the run ended, so that a failed run keeps what it spent. A cost the gateway did not
/// report makes the run's cost unknown (design 05, section 6); unknown is not free.</summary>
/// <param name="Calls">The model calls, in order of their steps.</param>
/// <param name="Totals">Their tokens, summed.</param>
/// <param name="Cost">Their cost; null when one had no cost, or when there was none.</param>
/// <param name="Currency">The currency of the cost.</param>
internal sealed record RunUsage(IReadOnlyList<RunModelCall> Calls, UsageTotals Totals, decimal? Cost, string? Currency)
{
    /// <summary>Reads a run's model calls from its journal.</summary>
    /// <param name="journal">The journal.</param>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="nextStep">The run's next step: the steps before it are committed, and it may hold a response of its own.</param>
    /// <param name="ct">Cancels the reads.</param>
    /// <returns>The usage.</returns>
    public static async ValueTask<RunUsage> ReadAsync(IStepJournal journal, TenantId tenant, RunId run, int nextStep, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(journal);
        var calls = new List<RunModelCall>();
        for (var step = 0; step <= nextStep; step++)
        {
            if ((await journal.ReadAsync(tenant, run, step, ct)).Step is not { } record)
            {
                continue;
            }

            var response = record.Response;
            calls.Add(new RunModelCall
            {
                Step = step,
                Agent = response.AgentName,
                Model = response.Model,
                Attempts = response.Attempts,
                FailedOver = response.FailedOver,
                FinishReason = response.FinishReason,
                Usage = response.Usage,
                StartedAt = response.StartedAt,
                RespondedAt = response.RespondedAt,
            });
        }

        return Of(calls);
    }

    /// <summary>The totals of model calls.</summary>
    /// <param name="calls">The calls.</param>
    /// <returns>The usage.</returns>
    public static RunUsage Of(IReadOnlyList<RunModelCall> calls)
    {
        ArgumentNullException.ThrowIfNull(calls);
        var totals = new UsageTotals
        {
            ModelCalls = calls.Count,
            UnreportedCalls = calls.Count(c => c.Usage.InputTokens is null && c.Usage.OutputTokens is null),
            InputTokens = calls.Sum(c => c.Usage.InputTokens ?? 0),
            OutputTokens = calls.Sum(c => c.Usage.OutputTokens ?? 0),
            CachedTokens = calls.Sum(c => c.Usage.CachedTokens ?? 0),
            CacheWriteTokens = calls.Sum(c => c.Usage.CacheWriteTokens ?? 0),
            ReasoningTokens = calls.Sum(c => c.Usage.ReasoningTokens ?? 0),
        };
        decimal? cost = calls.Count > 0 && calls.All(c => c.Usage.Cost is not null) ? calls.Sum(c => c.Usage.Cost!.Value) : null;
        return new RunUsage(calls, totals, cost, calls.Select(c => c.Usage.Currency).FirstOrDefault(c => c is not null));
    }
}
