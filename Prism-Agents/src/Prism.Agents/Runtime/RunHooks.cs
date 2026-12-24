using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Agents.Events;
using Prism.Agents.Hooks;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;

namespace Prism.Agents.Runtime;

/// <summary>The after-run hooks in the stepper (design 04, section 8; WP-1.10): what they are told of a run and of its result as it stands before
/// the last commit, and the observation of a run that ends without an answer, whose decisions are ignored and whose failures are logged.</summary>
internal static class RunHooks
{
    /// <summary>The context of a run's hooks, with the run's input read from its session.</summary>
    /// <param name="run">The run.</param>
    /// <param name="agent">The run's agent.</param>
    /// <param name="services">The host's services.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The context.</returns>
    public static async ValueTask<RunHookContext> ContextAsync(RunRecord run, AgentDefinition agent, IServiceProvider services, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        var history = await PrismAgentSession.Of(run).ReadStoredAsync(services.GetRequiredService<ISessionStore>(), ct);
        return new RunHookContext
        {
            Tenant = run.Tenant,
            Run = run.Id,
            Session = run.Session,
            User = run.User,
            Agent = agent,
            Input = [.. history.Where(m => m.Run == run.Id && m.Step is null).Select(m => m.ToChatMessage())],
            DryRun = run.DryRun,
            Services = services,
        };
    }

    /// <summary>A run's result as it stands before its last commit: its end, its output and what its steps so far spent. Its events and messages
    /// are not filled in.</summary>
    /// <param name="run">The run.</param>
    /// <param name="completion">How it ends.</param>
    /// <param name="steps">The steps it has, the one ending it included.</param>
    /// <param name="journal">The run's journal.</param>
    /// <param name="ct">Cancels the reads.</param>
    /// <returns>The result.</returns>
    public static async ValueTask<RunResult> ResultAsync(RunRecord run, RunCompletion completion, int steps, IStepJournal journal, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(completion);
        var usage = await RunUsage.ReadAsync(journal, run.Tenant, run.Id, Math.Max(0, steps - 1), ct);
        return new RunResult
        {
            Run = run.Id,
            Status = completion.Status,
            EndReason = completion.Reason,
            Output = completion.Output,
            StructuredOutput = completion.StructuredOutput,
            ModelCalls = usage.Calls,
            Usage = usage.Totals,
            EstimatedCost = usage.Cost,
            Currency = usage.Currency,
            Steps = steps,
            ActiveTime = run.ActiveTime,
            Error = completion.Error,
            DryRun = run.DryRun,
            Events = AsyncEnumerable.Empty<RunEvent>(),
        };
    }

    /// <summary>Tells the after-run hooks how a run without an answer ended. Nothing they do changes the end.</summary>
    /// <param name="hooks">The hooks.</param>
    /// <param name="record">The run's record.</param>
    /// <param name="agent">The run's agent.</param>
    /// <param name="completion">How it ended.</param>
    /// <param name="services">The host's services.</param>
    /// <param name="journal">The run's journal.</param>
    /// <param name="ct">Cancels the hooks.</param>
    /// <returns>A task that completes when every hook has been told.</returns>
    public static async ValueTask ObserveAsync(HookPipeline hooks, RunRecord record, AgentDefinition agent, RunCompletion completion, IServiceProvider services,
        IStepJournal journal, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(hooks);
        ArgumentNullException.ThrowIfNull(record);
        try
        {
            var context = await ContextAsync(record, agent, services, ct);
            await hooks.ObserveRunAsync(context, await ResultAsync(record, completion, record.NextStep, journal, ct), ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var logger = services.GetService<ILoggerFactory>()?.CreateLogger(typeof(RunHooks).FullName!) ?? NullLogger.Instance;
            logger.LogWarning(exception, "The after-run hooks of the run {Run} could not be told how it ended.", record.Id);
        }
    }
}
