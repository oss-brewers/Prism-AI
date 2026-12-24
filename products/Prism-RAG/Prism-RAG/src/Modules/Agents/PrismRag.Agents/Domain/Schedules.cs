using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Domain;

/// <summary>What a run a schedule missed becomes (FR-AGT-052).</summary>
internal static class MissedRunPolicies
{
    /// <summary>A missed run is not made up; the schedule waits for its next time.</summary>
    public const string Skip = "skip";

    /// <summary>One run makes up for any number missed.</summary>
    public const string RunOnce = "run_once";
}

/// <summary>
/// A schedule that runs an agent (FR-AGT-052): a five-field cron expression read in a time zone, the run's query and
/// Begin's fields, what a run missed while no scheduler ran becomes, the time it runs next, and how its last run went.
/// </summary>
internal sealed class AgentSchedule : IWorkspaceOwned
{
    public AgentSchedule(Guid id, WorkspaceId workspaceId, AgentId agentId, UserId createdBy, DateTimeOffset now)
    {
        Id = id;
        WorkspaceId = workspaceId;
        AgentId = agentId;
        CreatedBy = createdBy;
        CreatedAt = Agent.Stored(now);
        UpdatedAt = CreatedAt;
    }

    private AgentSchedule()
    {
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public AgentId AgentId { get; private set; }

    /// <summary>When it runs: five cron fields.</summary>
    public string Cron { get; private set; } = string.Empty;

    /// <summary>The time zone its expression is read in, an IANA id such as <c>Europe/London</c>.</summary>
    public string TimeZone { get; private set; } = "UTC";

    public string? Query { get; private set; }

    /// <summary>The values of Begin's fields, a JSON object.</summary>
    public string? Inputs { get; private set; }

    public string MissedRunPolicy { get; private set; } = MissedRunPolicies.Skip;

    public bool Enabled { get; private set; } = true;

    /// <summary>When it runs next; null while it is disabled, or when its expression never comes round again.</summary>
    public DateTimeOffset? NextRunAt { get; private set; }

    public DateTimeOffset? LastRunAt { get; private set; }

    public string? LastRunId { get; private set; }

    public string? LastError { get; private set; }

    public UserId CreatedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public void Set(string cron, string timeZone, string? query, string? inputs, string missedRunPolicy, bool enabled, DateTimeOffset? next, DateTimeOffset now)
    {
        Cron = cron;
        TimeZone = timeZone;
        Query = query;
        Inputs = inputs;
        MissedRunPolicy = missedRunPolicy;
        Enabled = enabled;
        NextRunAt = enabled && next is { } time ? Agent.Stored(time) : null;
        UpdatedAt = Agent.Stored(now);
    }

    /// <summary>A due run was missed and skipped; it runs next at <paramref name="next"/>.</summary>
    public void Skipped(DateTimeOffset due, DateTimeOffset? next)
    {
        NextRunAt = next is { } time ? Agent.Stored(time) : null;
        LastError = $"The run due at {due:u} was missed and skipped.";
    }

    /// <summary>A run was started, or could not be; it runs next at <paramref name="next"/>.</summary>
    public void Ran(DateTimeOffset now, string? run, string? error, DateTimeOffset? next)
    {
        NextRunAt = next is { } time ? Agent.Stored(time) : null;
        LastRunAt = Agent.Stored(now);
        LastRunId = run;
        LastError = error;
    }
}
