using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Prism.Studio.Apps;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Artefacts;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Plans;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;
using Prism.Studio.Workspaces.Lifecycle;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Migrator;

/// <summary>A plan breaks rules of the policy in force.</summary>
public sealed class PolicyCheckException(IReadOnlyList<Finding> findings)
    : Exception($"The plan breaks {findings.Count} rule(s) of the workspace's policy.")
{
    /// <summary>The breaches.</summary>
    public IReadOnlyList<Finding> Findings { get; } = findings;
}

/// <summary><c>prism-studio dev publish-plan</c> (T3.1): validates a hand-written agent plan, writes it to the store as an artefact of the workspace
/// and makes it the live entry of an API app, for tests and the first milestone, before designs and the compiler exist (T5, T6). A workspace it
/// names that does not exist is created through the lifecycle and its saga, as the API creates one (T4.5): a host must run the saga before the
/// workspace serves requests.</summary>
public static class DevPublisher
{
    /// <summary>What was published.</summary>
    public sealed record Published(App App, ArtefactRef Artefact, bool NewApp);

    /// <summary>Publishes a plan file, once it passes the policy in force in the workspace (T4.4): the deployment's, from
    /// <paramref name="deployment"/>, combined with the workspace's stored one.</summary>
    /// <exception cref="PlanFormatException">The file is not a valid agent plan.</exception>
    /// <exception cref="PolicyCheckException">The plan breaks a rule of the policy.</exception>
    public static async Task<Published> PublishPlanAsync(string connection, WorkspaceId workspace, string file, string? appSlug, TimeProvider time, CancellationToken ct,
        DeploymentPolicy? deployment = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connection);
        ArgumentNullException.ThrowIfNull(time);
        var plan = AgentPlanReader.Read(await File.ReadAllBytesAsync(file, ct));
        await using (var check = NpgsqlDataSource.Create(connection))
        {
            var policy = await new PostgreSqlPolicyStore(new StudioDataSource(check), deployment ?? new DeploymentPolicy(), []).GetEffectiveAsync(workspace, ct);
            if (PolicyCheck.Check(plan, policy).Where(f => f.Severity == FindingSeverity.Error).ToList() is { Count: > 0 } breaches)
            {
                throw new PolicyCheckException(breaches);
            }
        }

        var content = AgentPlanWriter.Write(plan);
        var artefact = new PublishedArtefact(workspace, new ArtefactRef(ArtefactKind.Agent, plan.Name, AgentPlanVersion.Of(workspace, plan)))
        {
            Schema = AgentPlan.Schema,
            Content = content,
            ContentHash = Canonical.Hash(JsonNode.Parse(content)),
        };

        await using var data = NpgsqlDataSource.Create(connection);
        var source = new StudioDataSource(data);
        await EnsureWorkspaceAsync(source, workspace, time, ct);
        await new PostgreSqlArtifactWriter(source, time).AddAsync(artefact, ct);

        var apps = new PostgreSqlAppStore(source);
        var slug = appSlug ?? SlugOf(plan.Name);
        var entry = new AppEntry(ArtefactKind.Agent, artefact.Ref.Name, artefact.Ref.Version);
        if (await apps.FindBySlugAsync(workspace, slug, ct) is { } existing)
        {
            existing.PublishEntry(entry, time.GetUtcNow());
            await apps.UpdateAsync(existing, ct);
            return new Published(existing, artefact.Ref, NewApp: false);
        }

        var created = App.Create(Guid.CreateVersion7(time.GetUtcNow()), workspace, Guid.CreateVersion7(time.GetUtcNow()), Guid.CreateVersion7(time.GetUtcNow()),
            DesignKind.Agent, slug, plan.Name, AppKind.Api, Guid.Empty, time.GetUtcNow());
        if (created.IsFailure)
        {
            throw new InvalidOperationException(created.Error!.Message);
        }

        var app = created.Value;
        app.SetAccess(AppAccess.Key, time.GetUtcNow());
        app.PublishEntry(entry, time.GetUtcNow());
        await apps.AddAsync(app, ct);
        return new Published(app, artefact.Ref, NewApp: true);
    }

    /// <summary>Who the development command creates a workspace as: its operation's requester, as the saga's records name it.</summary>
    public const string RequestedBy = "system:dev-publish-plan";

    // A workspace that does not exist is created as the API creates one (T4.5; L08, section 2): by the lifecycle, in the state provisioning, with
    // the implicit owner as its member, the default policy, a provisioning row for each component and the operation create, and the saga's job.
    // The saga of a host that holds the planes carries it on and makes it active once Prism Gateway and Prism-Agents have it, recording
    // studio.workspace.created. A workspace that exists is left as it is, whatever its state.
    private static async Task EnsureWorkspaceAsync(StudioDataSource source, WorkspaceId workspace, TimeProvider time, CancellationToken ct)
    {
        var lifecycle = new WorkspaceLifecycle(source, new PostgreSqlJobQueue(source, time), new SystemScope(new LoggingSystemScopeAuditor(
            NullLogger<LoggingSystemScopeAuditor>.Instance), time), time);
        await lifecycle.CreateAsync(workspace, workspace.Value, StudioTenancyOptions.ImplicitOwnerId, RequestedBy, ct);
    }

    /// <summary>The text of a finding of the policy check: its code and its arguments.</summary>
    public static string Describe(Finding finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        return $"{finding.Pointer}: {finding.Code} ({string.Join(", ", finding.Arguments.Select(a => $"{a.Key}={a.Value}"))})";
    }

    /// <summary>The app's slug from an artefact name: its hyphens kept single, at most 40 characters.</summary>
    public static string SlugOf(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var slug = string.Join('-', name.Split('-', StringSplitOptions.RemoveEmptyEntries));
        return slug.Length <= 40 ? slug : slug[..40].TrimEnd('-');
    }
}
