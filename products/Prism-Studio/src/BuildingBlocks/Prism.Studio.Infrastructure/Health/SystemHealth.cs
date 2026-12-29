namespace Prism.Studio.Infrastructure.Health;

/// <summary>How well a part of the system is.</summary>
public enum HealthState
{
    /// <summary>Well.</summary>
    Healthy,

    /// <summary>Working, with something a person should look at.</summary>
    Degraded,

    /// <summary>Not working.</summary>
    Unhealthy,
}

/// <summary>One check of the health page (design 09, section 2.5): what it is, how it stands, and what a person reads about it. A summary never
/// holds a connection string or an exception's message.</summary>
/// <param name="Name">The check: <c>provisioning</c>, <c>audit-outbox</c>, <c>artefact-reader</c>, <c>scheduler</c>.</param>
/// <param name="Status">How it stands.</param>
/// <param name="Summary">One sentence.</param>
public sealed record HealthCheckView(string Name, HealthState Status, string Summary)
{
    /// <summary>The figure the check measured, when it measured one: a count, or an age in seconds.</summary>
    public double? Value { get; init; }

    /// <summary>When the thing it reports last happened.</summary>
    public DateTimeOffset? At { get; init; }
}

/// <summary>A module's part of the health page (L11, section 4): each module that owns something the page shows says how it stands, so that the
/// Operate module that draws the page reads no other module's tables.</summary>
public interface ISystemHealthContributor
{
    /// <summary>The checks, as the given workspace's members see them.</summary>
    ValueTask<IReadOnlyList<HealthCheckView>> ReadAsync(WorkspaceId workspace, CancellationToken ct);
}

/// <summary>The worst of several states.</summary>
public static class HealthStates
{
    /// <summary>The worst; healthy for none.</summary>
    public static HealthState Worst(IEnumerable<HealthState> states)
    {
        ArgumentNullException.ThrowIfNull(states);
        var worst = HealthState.Healthy;
        foreach (var state in states)
        {
            if (state > worst)
            {
                worst = state;
            }
        }

        return worst;
    }
}
