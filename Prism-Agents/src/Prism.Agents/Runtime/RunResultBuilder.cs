using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Knowledge;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Runtime;

/// <summary>Builds a run's result from its record and its journal (design 04, section 7.3; AGT-10), so that a result read later equals the one
/// returned when the run ended: the end and its reason, the output, every model call with its usage and cost, the totals, the messages the run
/// added to its session, its sources and the citations of its output (WP-5.7), and its stored events, read from the run host when enumerated.</summary>
internal sealed class RunResultBuilder(IRunStore runs, IStepJournal journal, ISessionStore sessions, IRunHost host)
{
    /// <summary>The source registries, from which the run's sources are read; none and no citation when null.</summary>
    public ISourceRegistries? Sources { get; init; }

    /// <summary>The result of a run that has ended.</summary>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="ct">Cancels the reads.</param>
    /// <returns>The result.</returns>
    /// <exception cref="AgentException"><c>run.not_found</c>; <c>run.not_ended</c>.</exception>
    public async ValueTask<RunResult> BuildAsync(TenantId tenant, RunId run, CancellationToken ct)
    {
        var record = await runs.GetAsync(tenant, run, ct)
            ?? throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.RunNotFound, $"The tenant '{tenant}' has no run '{run}'."));
        if (!record.IsTerminal)
        {
            throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.RunNotEnded, $"The run '{run}' is {record.Status}; it has no result yet."));
        }

        var usage = await RunUsage.ReadAsync(journal, tenant, run, record.NextStep, ct);
        var messages = new List<ChatMessage>();
        await foreach (var message in sessions.ReadMessagesAsync(tenant, record.Session, MessageRange.All, ct))
        {
            if (message.Run == run && message.Step is not null)
            {
                messages.Add(message.ToChatMessage());
            }
        }

        // The passages that reached the model, and the markers of the output checked against them (design 07, section 6.6): a run that was given
        // no passage has no citation, and its output is left as the model wrote it.
        var sources = Sources is null ? [] : await Sources.ReadAsync(tenant, run, ct);
        var cited = sources.Count == 0 ? null : CitationExtractor.Extract(record.Output, sources);
        var completion = RunEnder.Completion(record);
        return new RunResult
        {
            Run = run,
            Status = record.Status,
            EndReason = completion.Reason,
            Output = cited is null || record.Output is null ? record.Output : cited.Text,
            Sources = sources,
            Citations = cited?.Citations ?? [],
            InvalidCitations = cited?.Invalid ?? [],
            StructuredOutput = record.StructuredOutput,
            ModelCalls = usage.Calls,
            Usage = usage.Totals,
            EstimatedCost = usage.Cost,
            Currency = usage.Currency,
            Steps = record.StepCount,
            ActiveTime = record.ActiveTime,
            Messages = messages,
            Error = record.Error,
            DryRun = record.DryRun,
            Events = StoredEventsAsync(tenant, run, CancellationToken.None),
        };
    }

    private async IAsyncEnumerable<RunEvent> StoredEventsAsync(TenantId tenant, RunId run, [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var e in host.ReadEventsAsync(tenant, run, 0, follow: false, ct))
        {
            if (!e.Event.IsTransient)
            {
                yield return e.Event;
            }
        }
    }
}
