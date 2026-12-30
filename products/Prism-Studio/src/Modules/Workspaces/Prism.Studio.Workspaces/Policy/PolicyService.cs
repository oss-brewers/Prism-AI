using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;

namespace Prism.Studio.Workspaces.Policy;

/// <summary>A workspace's policy as the API shows it (L09, section 3.8).</summary>
public sealed record PolicyView
{
    /// <summary>The version; 0 for a workspace that has never saved one.</summary>
    public int Version { get; init; }

    /// <summary>The workspace's own policy.</summary>
    public required WorkspacePolicy Policy { get; init; }

    /// <summary>The policy in force: the deployment's and the workspace's combined.</summary>
    public required EffectivePolicy Effective { get; init; }

    /// <summary>The deployment's bounds alone (the deployment's policy combined with an empty one): no field of the workspace's may go beyond
    /// them, and the editor shows each beside its field (design 12, section 6.12).</summary>
    public required EffectivePolicy Deployment { get; init; }

    /// <summary>Where each component stands with it: a target that is not <c>applied</c> is "not yet in effect" (T4.6).</summary>
    public IReadOnlyList<ProjectionStateView> Projection { get; init; } = [];
}

/// <summary>Where one component stands with a workspace's settings.</summary>
/// <param name="Target"><c>agents</c>, <c>agents-approvals</c>, <c>workflow</c>.</param>
/// <param name="State"><c>pending</c>, <c>applied</c> or <c>failed</c>.</param>
public sealed record ProjectionStateView(string Target, string State)
{
    /// <summary>The last error, when it failed.</summary>
    public string? LastError { get; init; }
}

/// <summary>Reads the projection's state for the policy view (T4.6).</summary>
public interface IProjectionStateReader
{
    /// <summary>The state of each target of the ambient workspace.</summary>
    ValueTask<IReadOnlyList<ProjectionStateView>> ReadAsync(CancellationToken ct);
}

/// <summary>Reads and changes a workspace's policy (L08, section 4.2): a change is stored only when it fits the deployment's, and each one rises
/// the version and joins the history. Changing it and reading its history need <c>ManagePolicy</c> (L08, section 3.2).</summary>
public sealed class PolicyService(PostgreSqlPolicyStore store, IWorkspaceContext workspace, TimeProvider time, IEnumerable<IProjectionStateReader> projection,
    IEnumerable<Lifecycle.IProjectionTrigger> triggers, Infrastructure.Audit.IStudioAuditor audit)
{
    /// <summary>The policy, its version, the policy in force and the projection's state.</summary>
    public async Task<Result<PolicyView>> GetAsync(CancellationToken ct)
    {
        if (workspace.Principal is null)
        {
            return StudioErrors.Create(StudioErrors.AuthRequired, "Sign in to read the workspace's policy.");
        }

        var (policy, version) = await store.GetWorkspacePolicyAsync(ct);
        var states = new List<ProjectionStateView>();
        foreach (var reader in projection)
        {
            states.AddRange(await reader.ReadAsync(ct));
        }

        return new PolicyView
        {
            Version = version,
            Policy = policy,
            Effective = PolicyCombiner.Combine(store.Deployment, policy, version),
            Deployment = PolicyCombiner.Combine(store.Deployment, new WorkspacePolicy(), version),
            Projection = states,
        };
    }

    /// <summary>Saves a new version: refused when the caller may not manage the policy, when a value is malformed, when it is wider than the
    /// deployment's (<c>studio.policy.exceeds_deployment</c>, each rule named), or when <paramref name="expectedVersion"/> is stale.</summary>
    public async Task<Result<PolicyView>> PutAsync(WorkspacePolicy? policy, int? expectedVersion, CancellationToken ct)
    {
        if (Check(policy) is { } refused)
        {
            return refused;
        }

        // The check refuses a missing policy and a caller who is no person.
        ArgumentNullException.ThrowIfNull(policy);
        var principal = workspace.RequirePrincipal();

        var (before, _) = await store.GetWorkspacePolicyAsync(ct);
        var saved = await store.SaveAsync(principal.Workspace, policy, expectedVersion, principal.Subject, time.GetUtcNow(), ct);
        if (saved.IsFailure)
        {
            return saved.Error!;
        }

        // The record of the change: the version and a JSON Patch of the policy, which holds no secret (L08, section 7; T4.8).
        var (actorKind, actorId) = Infrastructure.Audit.AuditActors.Of(principal);
        var patch = PolicyPatch.Diff(System.Text.Json.JsonSerializer.SerializeToNode(before, PolicyJson.Options), System.Text.Json.JsonSerializer.SerializeToNode(policy, PolicyJson.Options));
        await audit.RecordAsync(principal.Workspace, new AuditEntry(actorKind, actorId, "studio.policy.changed", "workspace", principal.Workspace.Value, "success", time.GetUtcNow())
        {
            Details = new Dictionary<string, string> { ["version"] = saved.Value.ToString(CultureInfo.InvariantCulture), ["patch"] = patch.ToJsonString() },
        }, ct);

        // The components are told after the commit; one that fails is left to the retry, and the view says it is not yet in effect (T4.6).
        foreach (var trigger in triggers)
        {
            await trigger.ApplyAsync(principal.Workspace, Lifecycle.ProjectionVersions.PolicyTargets, ct);
        }

        return await GetAsync(ct);
    }

    /// <summary>Why the caller may not save a policy, without saving it: who they are, the policy's own rules and the deployment's ceiling, as
    /// <see cref="PutAsync"/> refuses them. Null when it would be saved, unless another change comes first.</summary>
    public Error? Check(WorkspacePolicy? policy)
    {
        if (workspace.Principal is null || !workspace.Holds(Permission.ManagePolicy))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner changes the workspace's policy.");
        }

        if (policy is null)
        {
            return new Error("studio.validation", "The body is the workspace's policy.", ErrorKind.Validation);
        }

        if (PolicyValidation.Validate(policy) is { Count: > 0 } invalid)
        {
            return new Error("studio.validation", "The policy has values that are not valid.", ErrorKind.Validation) { Fields = invalid };
        }

        if (PolicyCombiner.Exceeds(store.Deployment, policy) is { Count: > 0 } excess)
        {
            return StudioErrors.Create(StudioErrors.PolicyExceedsDeployment,
                    $"The policy allows more than the deployment does: {string.Join("; ", excess.Select(e => $"{e.Rule} allows {e.Allowed}, not {e.Asked}"))}.") with
            {
                Fields = [.. excess.Select(e => new FieldError(e.Rule, "exceeds_deployment", $"The deployment allows {e.Allowed}; the policy asks {e.Asked}."))],
                Details = new Dictionary<string, string> { ["rule"] = excess[0].Rule, ["allowed"] = excess[0].Allowed, ["asked"] = excess[0].Asked },
            };
        }

        return null;
    }

    /// <summary>Every version, newest first; administrators and the owner only.</summary>
    public async Task<Result<IReadOnlyList<PolicyVersion>>> HistoryAsync(int limit, CancellationToken ct)
    {
        if (!workspace.Holds(Permission.ManagePolicy))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner reads the policy's history.");
        }

        return Result.Success(await store.HistoryAsync(Math.Clamp(limit, 1, 200), ct));
    }

    /// <summary>The version an <c>If-Match</c> header names: <c>"3"</c> or <c>3</c>; null when there is none.</summary>
    public static int? VersionOf(string? ifMatch) =>
        ifMatch is { Length: > 0 } text && int.TryParse(text.Trim().Trim('"'), NumberStyles.None, CultureInfo.InvariantCulture, out var version) ? version : null;
}

/// <summary>The policy routes of a workspace (L09, section 3.8).</summary>
public sealed class PolicyEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var policy = endpoints.MapWorkspaceGroup("policy", "Policy");
        policy.MapGet("/", async (PolicyService service, HttpContext http, CancellationToken ct) => WithVersion(http, await service.GetAsync(ct)))
            .WithName("GetPolicy").WithSummary("The workspace's policy, the policy in force, and whether each component has it yet.")
            .Produces<PolicyView>().ProducesProblem(StatusCodes.Status401Unauthorized);
        policy.MapPut("/", async (PolicyService service, HttpContext http, [FromBody] WorkspacePolicy? body, CancellationToken ct) =>
                WithVersion(http, await service.PutAsync(body, PolicyService.VersionOf(http.Request.Headers.IfMatch), ct)))
            .WithName("PutPolicy").WithSummary("Changes the workspace's policy, which can only narrow the deployment's.")
            .Produces<PolicyView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed).ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        policy.MapGet("/history", async (PolicyService service, int? limit, CancellationToken ct) => (await service.HistoryAsync(limit ?? 50, ct)).ToHttpResult())
            .WithName("GetPolicyHistory").WithSummary("Every version of the workspace's policy, newest first.")
            .Produces<IReadOnlyList<PolicyVersion>>().ProducesProblem(StatusCodes.Status403Forbidden);
        endpoints.MapWorkspaceGroup("policy:preview", "Policy").MapPost("/", async (PolicyPreview preview, [FromBody] WorkspacePolicy? body, CancellationToken ct) =>
                (await preview.PreviewAsync(body, ct)).ToHttpResult())
            .WithName("PreviewPolicy").WithSummary("The apps whose live version a policy about to be saved would refuse, with the findings over what each runs.")
            .Produces<PolicyPreviewView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);
    }

    private static IResult WithVersion(HttpContext http, Result<PolicyView> result)
    {
        if (result.IsSuccess)
        {
            http.Response.Headers.ETag = $"\"{result.Value.Version.ToString(CultureInfo.InvariantCulture)}\"";
        }

        return result.ToHttpResult();
    }
}
