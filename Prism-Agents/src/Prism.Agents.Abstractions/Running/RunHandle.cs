using Prism.Agents.Tenancy;

namespace Prism.Agents;

/// <summary>A run that has been started (design 04, section 4): its identifier, its tenant and its session.</summary>
/// <remarks>The run's events, its completion and the decisions and answers that steer it join the handle with the run host (WP-1.8 and
/// WP-1.9; STATUS.md, section 4).</remarks>
public sealed class RunHandle
{
    /// <summary>Creates a handle.</summary>
    /// <param name="id">The run.</param>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="session">The run's session.</param>
    public RunHandle(RunId id, TenantId tenant, SessionId session)
    {
        Id = id;
        Tenant = tenant;
        Session = session;
    }

    /// <summary>The run.</summary>
    public RunId Id { get; }

    /// <summary>The run's tenant, fixed for the run.</summary>
    public TenantId Tenant { get; }

    /// <summary>The run's session.</summary>
    public SessionId Session { get; }
}
