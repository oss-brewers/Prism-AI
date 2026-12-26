using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Infrastructure.Health;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Operate.Health;

/// <summary>A component as the health page shows it (design 09, section 2.5): whether it answers, at which version, whether this Studio supports
/// that version, and what a person cannot do while it is unwell.</summary>
/// <param name="Name">The component: <c>prism-gateway</c>, <c>prism-agents</c>, <c>prism-workflow</c>, <c>prism-rag</c>.</param>
/// <param name="Status">How it stands.</param>
/// <param name="Reachable">Whether it answered.</param>
/// <param name="Supported">Whether its version is one this Studio was tested against.</param>
public sealed record HealthComponentView(string Name, HealthState Status, bool Reachable, bool Supported)
{
    /// <summary>Its version, when it answered.</summary>
    public string? Version { get; init; }

    /// <summary>Whether the host's readiness needs it: false for the context layer, which never does (STU-CTX-1).</summary>
    public bool Required { get; init; } = true;

    /// <summary>What it reported, in words; never a connection string or an exception's message.</summary>
    public string? Detail { get; init; }

    /// <summary>What a person cannot do while it is unwell.</summary>
    public IReadOnlyList<string> Affects { get; init; } = [];
}

/// <summary>The health page (design 09, section 2.5; L11, section 4).</summary>
/// <param name="Status">The worst of the required components and the checks; the context layer makes it degraded at worst.</param>
/// <param name="Components">Each plane's component.</param>
/// <param name="Checks">Provisioning, the audit outbox, the artefact reader, the scheduler where a host runs one.</param>
public sealed record SystemHealthView(HealthState Status, IReadOnlyList<HealthComponentView> Components, IReadOnlyList<HealthCheckView> Checks)
{
    /// <summary>When it was read.</summary>
    public DateTimeOffset CheckedAt { get; init; }
}

/// <summary>A component as <c>GET /system/components</c> lists it.</summary>
/// <param name="Id">The component.</param>
/// <param name="Name">Its name for people.</param>
/// <param name="Available">Whether this deployment has it at all.</param>
/// <param name="Reachable">Whether it answered.</param>
/// <param name="Supported">Whether its version is supported.</param>
public sealed record ComponentItem(string Id, string Name, bool Available, bool Reachable, bool Supported)
{
    /// <summary>Its version.</summary>
    public string? Version { get; init; }
}

/// <summary>Reads whether the product is well (L11, section 4): each plane's health, asked in parallel and bounded by <see cref="Timeout"/>, and
/// each module's checks. Any member reads it; a key does not.</summary>
public sealed class SystemHealthService(IServiceProvider services, IEnumerable<ISystemHealthContributor> contributors, IWorkspaceContext workspace, TimeProvider time)
{
    /// <summary>How long a plane may take to answer before it counts as not reachable.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    /// <summary>The page.</summary>
    public async Task<Result<SystemHealthView>> ReadAsync(CancellationToken ct)
    {
        var allowed = Member();
        if (allowed.IsFailure)
        {
            return allowed.Error!;
        }

        var ws = workspace.RequireWorkspace();
        var components = await ComponentsAsync(ct);
        var checks = new List<HealthCheckView>();
        foreach (var contributor in contributors)
        {
            checks.AddRange(await contributor.ReadAsync(ws, ct));
        }

        var status = HealthStates.Worst(components.Select(c => c.Required ? c.Status : Min(c.Status, HealthState.Degraded)).Concat(checks.Select(c => c.Status)));
        return new SystemHealthView(status, components, checks) { CheckedAt = time.GetUtcNow() };
    }

    /// <summary>The components of the deployment, with their versions.</summary>
    public async Task<Result<IReadOnlyList<ComponentItem>>> ListAsync(CancellationToken ct)
    {
        var allowed = Member();
        if (allowed.IsFailure)
        {
            return allowed.Error!;
        }

        var components = await ComponentsAsync(ct);
        return Result.Success<IReadOnlyList<ComponentItem>>([.. components.Select(c => new ComponentItem(c.Name, NameOf(c.Name), true, c.Reachable, c.Supported) { Version = c.Version })]);
    }

    /// <summary>What a person cannot do while a component is unwell.</summary>
    public static IReadOnlyList<string> AffectsOf(string component) => component switch
    {
        "prism-gateway" => ["Answers from models", "Test runs and the playground", "Drafting and improving prompts"],
        "prism-agents" => ["Apps' answers", "Runs and their traces", "The inbox's approvals", "The audit trail"],
        "prism-workflow" => ["Flows and their runs", "Approvals that flows wait for"],
        "prism-rag" => ["Knowledge and retrieval", "Context layers' datasets and documents"],
        _ => [],
    };

    private async Task<IReadOnlyList<HealthComponentView>> ComponentsAsync(CancellationToken ct)
    {
        IPlane?[] planes = [services.GetService<IModelPlane>(), services.GetService<IAgentPlane>(), services.GetService<IRunPlane>(), services.GetService<IContextPlane>()];
        var checks = planes.OfType<IPlane>().Where(p => p.IsAvailable).Select(p => CheckAsync(p, ct)).ToList();
        return await Task.WhenAll(checks);
    }

    private static async Task<HealthComponentView> CheckAsync(IPlane plane, CancellationToken ct)
    {
        var required = plane is not IContextPlane;
        PlaneHealth health;
        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bounded.CancelAfter(Timeout);
            health = await plane.CheckAsync(bounded.Token);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            health = new PlaneHealth(false, null, true) { Detail = "The component did not answer." };
        }

        var status = !health.Reachable ? HealthState.Unhealthy : health.Supported ? HealthState.Healthy : HealthState.Degraded;
        var detail = health.Detail ?? (health.Reachable && !health.Supported ? $"Version {health.Version} is not one this Studio was tested against." : null);
        return new HealthComponentView(plane.Component, required ? status : Min(status, HealthState.Degraded), health.Reachable, health.Supported)
        {
            Version = health.Version,
            Required = required,
            Detail = detail,
            Affects = status == HealthState.Healthy ? [] : AffectsOf(plane.Component),
        };
    }

    private Result<bool> Member()
    {
        if (workspace.Principal is null)
        {
            return StudioErrors.Create(StudioErrors.AuthRequired, "Sign in to read the health of the product.");
        }

        return workspace.IsKey || workspace.IsEmbed || workspace.Role is null
            ? StudioErrors.Create(StudioErrors.AuthForbidden, "The health page is for the workspace's members.")
            : true;
    }

    private static HealthState Min(HealthState a, HealthState b) => a < b ? a : b;

    private static string NameOf(string component) => component switch
    {
        "prism-gateway" => "Prism Gateway",
        "prism-agents" => "Prism-Agents",
        "prism-workflow" => "Prism AI Workflow",
        "prism-rag" => "Prism-RAG",
        _ => component,
    };
}
