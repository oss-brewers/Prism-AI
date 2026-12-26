using PrismRag.Abstractions.Access;
using System.Text.Json;
using Cronos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Messaging;
using PrismRag.Agents.Contracts;
using PrismRag.Agents.Domain;
using PrismRag.Agents.Infrastructure;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Application;

/// <summary>An agent's schedules (FR-AGT-052), which whoever may edit the agent manages, as the routes require.</summary>
internal sealed class AgentSchedules(AgentsDbContext context, IWorkspaceContext workspace, TimeProvider clock)
{
    public static readonly Error NotFound = Error.NotFound(AgentsErrors.ScheduleNotFound, "The agent has no schedule of this id.");

    /// <summary>An expression and its time zone, or why they cannot be read.</summary>
    public static Result<(CronExpression Expression, TimeZoneInfo Zone)> Parse(string? cron, string? timeZone)
    {
        var failures = new List<KeyValuePair<string, string>>();
        CronExpression? expression = null;
        try
        {
            expression = CronExpression.Parse(cron?.Trim() ?? string.Empty, CronFormat.Standard);
        }
        catch (CronFormatException failure)
        {
            failures.Add(new("cron", $"Give five cron fields, such as 0 9 * * 1-5: {failure.Message}"));
        }

        TimeZoneInfo? zone = null;
        try
        {
            zone = timeZone is { Length: > 0 } named ? TimeZoneInfo.FindSystemTimeZoneById(named.Trim()) : TimeZoneInfo.Utc;
        }
        catch (Exception failure) when (failure is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            failures.Add(new("timeZone", $"There is no time zone '{timeZone}'; name one such as Europe/London."));
        }

        return failures.Count > 0 || expression is null || zone is null ? new ValidationError(failures, AgentsErrors.ScheduleInvalid) : (expression, zone);
    }

    /// <summary>The first time after <paramref name="after"/> a schedule runs, read in its time zone and given in UTC, or null when it never does again.</summary>
    public static DateTimeOffset? NextAfter(AgentSchedule schedule, DateTimeOffset after)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        return Parse(schedule.Cron, schedule.TimeZone) is { IsSuccess: true } parsed ? parsed.Value.Expression.GetNextOccurrence(after, parsed.Value.Zone)?.ToUniversalTime() : null;
    }

    public async Task<IReadOnlyList<AgentScheduleDto>> ListAsync(AgentId agent, CancellationToken cancellationToken) =>
        [.. (await context.Schedules.AsNoTracking().Where(schedule => schedule.AgentId == agent).OrderBy(schedule => schedule.CreatedAt).ToListAsync(cancellationToken).ConfigureAwait(false)).Select(Dto)];

    public async Task<Result<AgentScheduleDto>> GetAsync(AgentId agent, Guid id, CancellationToken cancellationToken) =>
        await context.Schedules.AsNoTracking().FirstOrDefaultAsync(schedule => schedule.Id == id && schedule.AgentId == agent, cancellationToken).ConfigureAwait(false) is { } found ? Dto(found) : NotFound;

    public async Task<Result<AgentScheduleDto>> CreateAsync(AgentId agent, AgentScheduleRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (workspace.Current is not { } current || workspace.User is not { } user)
        {
            return Error.Forbidden(PermissionErrorCodes.Forbidden, "A schedule is made by a user in a workspace.");
        }

        var now = clock.GetUtcNow();
        var schedule = new AgentSchedule(new IdFactory(clock).NewGuid(), current, agent, user, now);
        var applied = Apply(schedule, request, now);
        if (applied.IsFailure)
        {
            return applied.Error;
        }

        context.Schedules.Add(schedule);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Dto(schedule);
    }

    public async Task<Result<AgentScheduleDto>> UpdateAsync(AgentId agent, Guid id, AgentScheduleRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await context.Schedules.FirstOrDefaultAsync(schedule => schedule.Id == id && schedule.AgentId == agent, cancellationToken).ConfigureAwait(false) is not { } schedule)
        {
            return NotFound;
        }

        var applied = Apply(schedule, request, clock.GetUtcNow());
        if (applied.IsFailure)
        {
            return applied.Error;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Dto(schedule);
    }

    public async Task<Result> DeleteAsync(AgentId agent, Guid id, CancellationToken cancellationToken)
    {
        var deleted = await context.Schedules.Where(schedule => schedule.Id == id && schedule.AgentId == agent).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        return deleted == 0 ? NotFound : Result.Success();
    }

    public static AgentScheduleDto Dto(AgentSchedule schedule)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        return new(schedule.Id, schedule.AgentId.ToString(), schedule.Cron, schedule.TimeZone, schedule.MissedRunPolicy, schedule.Enabled, schedule.CreatedAt, schedule.UpdatedAt)
        {
            Query = schedule.Query,
            Inputs = schedule.Inputs is { } inputs ? JsonElement.Parse(inputs).Clone() : null,
            NextRunAt = schedule.NextRunAt,
            LastRunAt = schedule.LastRunAt,
            LastRunId = schedule.LastRunId,
            LastError = schedule.LastError,
        };
    }

    // The request's settings, checked, with the next time the schedule runs after now.
    private static Result Apply(AgentSchedule schedule, AgentScheduleRequest request, DateTimeOffset now)
    {
        var parsed = Parse(request.Cron, request.TimeZone);
        var failures = parsed.IsFailure && parsed.Error is ValidationError invalid ? invalid.Errors.SelectMany(field => field.Value.Select(message => new KeyValuePair<string, string>(field.Key, message))).ToList() : [];
        var policy = request.MissedRunPolicy?.Trim() ?? schedule.MissedRunPolicy;
        if (policy is not (MissedRunPolicies.Skip or MissedRunPolicies.RunOnce))
        {
            failures.Add(new("missedRunPolicy", "A missed run is skipped (skip) or run once (run_once)."));
        }

        if (request.Inputs is { ValueKind: not (JsonValueKind.Object or JsonValueKind.Null or JsonValueKind.Undefined) })
        {
            failures.Add(new("inputs", "Begin's fields are an object."));
        }

        if (request.Query is { Length: > AgentSchedulesLimits.MaximumQueryLength })
        {
            failures.Add(new("query", $"The query is at most {AgentSchedulesLimits.MaximumQueryLength} characters."));
        }

        if (failures.Count > 0)
        {
            return new ValidationError(failures, AgentsErrors.ScheduleInvalid);
        }

        var (expression, zone) = parsed.Value;
        var enabled = request.Enabled ?? schedule.Enabled;
        schedule.Set(
            request.Cron.Trim(),
            request.TimeZone is { Length: > 0 } named ? named.Trim() : "UTC",
            string.IsNullOrWhiteSpace(request.Query) ? null : request.Query,
            request.Inputs is { ValueKind: JsonValueKind.Object } inputs ? inputs.GetRawText() : null,
            policy,
            enabled,
            expression.GetNextOccurrence(now, zone)?.ToUniversalTime(),
            now);
        return Result.Success();
    }
}

/// <summary>The limits of a schedule.</summary>
internal static class AgentSchedulesLimits
{
    public const int MaximumQueryLength = 32_000;
}

/// <summary>The schedule runner's settings (section <c>Prism:Rag:Agents:Schedules</c>).</summary>
internal sealed class ScheduleRunnerOptions
{
    public const string Section = "Prism:Rag:Agents:Schedules";

    /// <summary>How often the runner looks for due schedules; a run starts within this of its time.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>How late a run may start and still be the run that was due; a later one was missed.</summary>
    public TimeSpan Grace { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>How long the runner's lease lasts.</summary>
    public TimeSpan Lease { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>The most schedules started in one look.</summary>
    public int Batch { get; set; } = 100;
}

/// <summary>
/// Runs agents on their schedules (FR-AGT-052; role <c>scheduler</c>). Under a lease, every poll interval, each enabled
/// schedule that is due starts a detached run of its agent's published version, recorded under the agent's owner as a
/// webhook's is, so that a run starts within the interval of its time. A run due longer ago than the grace was missed
/// while no scheduler ran: it is skipped, or run once however many were missed, as the schedule says. The next time is
/// the first after now in the schedule's time zone, which is how daylight-saving changes are kept.
/// </summary>
internal sealed partial class ScheduleRunner(
    IServiceScopeFactory scopes,
    IServiceProvider services,
    SystemScope system,
    IOptions<ScheduleRunnerOptions> options,
    TimeProvider clock,
    ILogger<ScheduleRunner> logger,
    RoleGate? gate = null) : BackgroundService
{
    /// <summary>The lease's resource.</summary>
    public const string LeaseResource = "agents.schedules";

    /// <summary>Looks once: the schedules it started runs of, and those whose missed run it skipped.</summary>
    public async Task<(IReadOnlyList<Guid> Started, IReadOnlyList<Guid> Skipped)> TickAsync(CancellationToken cancellationToken)
    {
        // The lease provider is resolved when it is first needed, so that a host without one is refused by the plugin
        // validator, which names the first missing port, rather than when this service is made.
        var lease = await services.GetRequiredService<ILeaseProvider>().TryAcquireAsync(LeaseResource, options.Value.Lease, cancellationToken).ConfigureAwait(false);
        if (lease is null)
        {
            return ([], []);
        }

        try
        {
            var now = clock.GetUtcNow();
            List<(Guid Id, WorkspaceId Workspace)> due;
            using (system.Begin("The schedule runner finds the due agent schedules of every workspace."))
            {
                await using var scope = scopes.CreateAsyncScope();
                due = [.. (await scope.ServiceProvider.GetRequiredService<AgentsDbContext>().Schedules.AcrossWorkspaces().AsNoTracking()
                    .Where(schedule => schedule.Enabled && schedule.NextRunAt != null && schedule.NextRunAt <= now)
                    .OrderBy(schedule => schedule.NextRunAt).Take(options.Value.Batch)
                    .Select(schedule => new { schedule.Id, schedule.WorkspaceId })
                    .ToListAsync(cancellationToken).ConfigureAwait(false)).Select(schedule => (schedule.Id, schedule.WorkspaceId))];
            }

            var started = new List<Guid>();
            var skipped = new List<Guid>();
            foreach (var (id, workspace) in due)
            {
                if (!await lease.RenewAsync(options.Value.Lease, cancellationToken).ConfigureAwait(false))
                {
                    break;
                }

                switch (await RunAsync(id, workspace, now, cancellationToken).ConfigureAwait(false))
                {
                    case true:
                        started.Add(id);
                        break;
                    case false:
                        skipped.Add(id);
                        break;
                }
            }

            return (started, skipped);
        }
        finally
        {
            await lease.ReleaseAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (gate is not null && !gate.IsEnabled(HostRoles.Scheduler))
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await TickAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception);
            }

            try
            {
                await Task.Delay(options.Value.PollInterval, clock, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    // One schedule, in its workspace: true when it started a run, false when it skipped a missed one, null when it did neither.
    private async Task<bool?> RunAsync(Guid id, WorkspaceId workspace, DateTimeOffset now, CancellationToken cancellationToken)
    {
        using (WorkspaceScope.Begin(workspace))
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<AgentsDbContext>();
            if (await context.Schedules.FirstOrDefaultAsync(schedule => schedule.Id == id, cancellationToken).ConfigureAwait(false) is not { Enabled: true, NextRunAt: { } dueAt } schedule || dueAt > now)
            {
                return null;
            }

            var next = AgentSchedules.NextAfter(schedule, now);
            if (now - dueAt > options.Value.Grace && schedule.MissedRunPolicy == MissedRunPolicies.Skip)
            {
                schedule.Skipped(dueAt, next);
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return false;
            }

            var run = await StartAsync(schedule, cancellationToken).ConfigureAwait(false);
            schedule.Ran(now, run.IsSuccess ? run.Value : null, run.IsSuccess ? null : run.Error.Message, next);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return run.IsSuccess;
        }
    }

    // Starts a detached run of the agent's published version under its owner, in a scope its reader keeps until the run rests.
    private async Task<Result<string>> StartAsync(AgentSchedule schedule, CancellationToken cancellationToken)
    {
        UserId owner;
        await using (var lookup = scopes.CreateAsyncScope())
        {
            if (await Agents.FindAsync(lookup.ServiceProvider.GetRequiredService<AgentsDbContext>(), schedule.AgentId, cancellationToken).ConfigureAwait(false) is not { } agent)
            {
                return Agents.NotFound;
            }

            owner = agent.OwnerUserId;
        }

        using var asOwner = WorkspaceScope.Begin(schedule.WorkspaceId, owner, WorkspaceRole.Viewer);
        var scope = scopes.CreateAsyncScope();
        var runs = scope.ServiceProvider.GetRequiredService<AgentRuns>();
        var request = new StartRunRequest
        {
            Query = schedule.Query,
            Inputs = schedule.Inputs is { } inputs ? JsonElement.Parse(inputs).Clone() : null,
            Stream = false,
        };
        var started = await runs.StartAsync(schedule.WorkspaceId, schedule.AgentId, request, CancellationToken.None, new RunActor(owner, $"schedule:{schedule.Id:N}", RunTriggers.Schedule)).ConfigureAwait(false);
        if (started.IsFailure)
        {
            await scope.DisposeAsync().ConfigureAwait(false);
            return started.Error;
        }

        var run = started.Value.Run;
        var scheduleId = schedule.Id;
        _ = Task.Run(
            async () =>
            {
                try
                {
                    await foreach (var _ in started.Value.Events.ConfigureAwait(false))
                    {
                    }

                    await runs.RecordAsync(run, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception failure) when (failure is not OperationCanceledException)
                {
                    LogRunFailed(logger, scheduleId, failure);
                }
                finally
                {
                    await scope.DisposeAsync().ConfigureAwait(false);
                }
            },
            CancellationToken.None);
        return run.ToString();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A look for due agent schedules failed; the next one tries again")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The run of agent schedule {Schedule} failed while it was read")]
    private static partial void LogRunFailed(ILogger logger, Guid schedule, Exception exception);
}
