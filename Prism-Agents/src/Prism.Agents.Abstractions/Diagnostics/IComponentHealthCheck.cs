using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Prism.Agents.Diagnostics;

/// <summary>A health check that a component of Prism-Agents contributes, such as a store or a provider (design 11, section 7; OBS-7). A component
/// registers it in the container; <c>AddPrismAgentsHealthChecks</c> adds it to the host's health checks with a time limit, tagged
/// <see cref="PrismAgentsHealthTags.Ready"/> when it is <see cref="Required"/>, otherwise <see cref="PrismAgentsHealthTags.Optional"/> and never worse
/// than degraded. A check never calls a model, never reads a tenant's data, and puts no secret or connection string in its description.</summary>
public interface IComponentHealthCheck : IHealthCheck
{
    /// <summary>The check's name, such as <c>prism-agents-stores</c>. A component's check of a name replaces the engine's check of that name.</summary>
    string Name { get; }

    /// <summary>Whether readiness depends on it: a required check that fails takes the instance out of rotation; an optional one degrades it.</summary>
    bool Required { get; }
}

/// <summary>The tags of Prism-Agents' health checks (design 11, section 7): a host's <c>/health/live</c> selects <see cref="Live"/>, and its
/// <c>/health/ready</c> selects <see cref="Ready"/>.</summary>
public static class PrismAgentsHealthTags
{
    /// <summary><c>live</c>: the process runs; it depends on no other service, so an orchestrator restarts only a process that is stuck.</summary>
    public const string Live = "live";

    /// <summary><c>ready</c>: a dependency that the instance cannot serve without, such as the stores.</summary>
    public const string Ready = "ready";

    /// <summary><c>optional</c>: a dependency whose outage takes away one capability and nothing else, such as the sandbox; degraded only.</summary>
    public const string Optional = "optional";
}
