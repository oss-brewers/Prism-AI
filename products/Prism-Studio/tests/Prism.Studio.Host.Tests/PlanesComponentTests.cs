using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents;
using Prism.Agents.Definition;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;
using Prism.Gateway;
using Prism.Gateway.Testing;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Host.Tests;

/// <summary>T1.6's exit: as a workspace's principal, through the planes only, the gateway's settings are read, an agent registered in code is
/// started, its events are read and its approval is decided; a second workspace sees none of it. The three components are the real ones, on
/// PostgreSQL, composed by the host's runtime role.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class PlanesComponentTests(PostgreSqlFixture postgres)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private static Principal Member(string workspace, WorkspaceRole role, params string[] groups) =>
        new Principal(new WorkspaceId(workspace), "user:ana", PrincipalKind.User) { Groups = groups }.WithPermissions(PermissionMap.For(role));

    private static Principal Provisioning(string workspace) =>
        new Principal(new WorkspaceId(workspace), "system:provisioning", PrincipalKind.System)
            .WithPermissions(PermissionMap.Components.SelectMany(c => PermissionMap.ForSystem("provisioning", c)));

    [Fact]
    public async Task A_workspace_principal_runs_an_agent_and_decides_its_approval_through_the_planes_alone()
    {
        var ct = TestContext.Current.CancellationToken;
        var (_, app) = await postgres.CreateMigratedDatabaseAsync();
        var provider = new ScriptedModelProvider();
        provider.AddChatModel("chat", new ScriptedChatClient(
            ScriptedResponse.WithToolCall("delete_thing", new Dictionary<string, object?> { ["name"] = "report" }, "call-1"),
            ScriptedResponse.WithText("Deleted.")));
        var deleted = new List<string>();

        var builder = HostCompositionTests.Builder(
            ("Prism:Studio:Host:Roles", "runtime"),
            ("Prism:Studio:Stores:PostgreSql:ConnectionString", app),
            ("Prism:Gateway:Stores:PostgreSql:AllowInsecureTransport", "true"),
            ("Prism:Agents:Stores:PostgreSql:AllowInsecureTransport", "true"));
        builder.AddPrismStudioHost();
        new PrismGatewayBuilder(builder.Services).AddModelProvider(provider).AddDefaultConnection(new DefaultConnectionRegistration("scripted", provider.Id));
        builder.Services.AddSingleton<IAgentDefinitionSource>(new OneAgent(new AgentBuilder("helper")
            .WithVersion("1")
            .WithInstructions("Delete what the user names.")
            .UseModel("scripted/chat")
            .AddTool(AIFunctionFactory.Create((string name) => { deleted.Add(name); return "deleted"; }, "delete_thing"), ToolRisk.Destructive)
            .RequireApproval(rule => rule.ForTool("delete_thing").AssignTo("group:approvers"))
            .Build()));
        await using var host = builder.Build();
        host.MapPrismStudioHost();
        await host.StartAsync(ct);

        var models = host.Services.GetRequiredService<IModelPlane>();
        var agents = host.Services.GetRequiredService<IAgentPlane>();
        var ana = Member("acme", WorkspaceRole.Admin, "approvers");
        var other = Member("globex", WorkspaceRole.Owner, "approvers");
        await agents.EnsureTenantAsync(Provisioning("acme"), ct);
        await agents.EnsureTenantAsync(Provisioning("globex"), ct);

        // The gateway's settings, read as the workspace: none yet, and no refusal.
        (await models.GetSettingsAsync(ana, ct)).Should().BeNull();

        var run = RunId.New(TimeProvider.System);
        var started = await agents.StartRunAsync(ana, new AgentRunStart("helper", "1", run) { Input = [new ChatMessage(ChatRole.User, "Delete the report.")] }, ct);
        started.Run.Should().Be(run);

        var waiting = await WaitForAsync(agents, ana, run, "WaitingForApproval", ct);
        var approval = waiting.Pending.Should().ContainSingle().Subject;
        approval.Kind.Should().Be(PendingKind.ToolApproval);
        approval.Assignees.Should().Equal("group:approvers");

        var events = await agents.ReadEventsAsync(ana, run, 0, follow: false, includeTree: false, ct).ToListAsync(ct);
        events.Select(e => e.Type).Should().Contain(["run.started", "approval.requested"]);
        events.Where(e => e.Sequence is not null).Select(e => e.Sequence!.Value).Should().BeInAscendingOrder();

        // The second workspace sees none of it.
        (await agents.GetRunAsync(other, run, ct)).Should().BeNull();
        (await agents.ListApprovalsAsync(other, new ApprovalQuery(), ct)).Should().BeEmpty();
        (await agents.ListApprovalsAsync(ana, new ApprovalQuery(), ct)).Select(p => p.Id).Should().Equal(approval.Id);
        await FluentActions.Awaiting(async () => await agents.ReadEventsAsync(other, run, 0, follow: false, includeTree: false, ct).ToListAsync(ct))
            .Should().ThrowAsync<PlaneException>();

        await agents.DecideAsync(ana, run, approval.Id, new Planes.ApprovalDecision(ApprovalVerdict.Approve, ana.Subject) { Reason = "fine" }, ct);
        await WaitForAsync(agents, ana, run, "Completed", ct);
        deleted.Should().Equal("report");

        // A second decision is refused by Prism-Agents, in Studio's terms.
        await FluentActions.Awaiting(async () => await agents.DecideAsync(ana, run, approval.Id, new Planes.ApprovalDecision(ApprovalVerdict.Reject, ana.Subject), ct))
            .Should().ThrowAsync<PlaneException>();

        await host.StopAsync(ct);
    }

    [Fact]
    public async Task Settings_are_written_through_the_planes_with_their_versions_and_stay_in_their_workspace()
    {
        var ct = TestContext.Current.CancellationToken;
        var (_, app) = await postgres.CreateMigratedDatabaseAsync();
        var builder = HostCompositionTests.Builder(
            ("Prism:Studio:Host:Roles", "runtime"),
            ("Prism:Studio:Stores:PostgreSql:ConnectionString", app),
            ("Prism:Gateway:Stores:PostgreSql:AllowInsecureTransport", "true"),
            ("Prism:Agents:Stores:PostgreSql:AllowInsecureTransport", "true"));
        builder.AddPrismStudioHost();
        await using var host = builder.Build();
        await host.StartAsync(ct);
        var models = host.Services.GetRequiredService<IModelPlane>();
        var agents = host.Services.GetRequiredService<IAgentPlane>();
        var runs = host.Services.GetRequiredService<IRunPlane>();
        var ana = Member("acme", WorkspaceRole.Admin);
        var other = Member("globex", WorkspaceRole.Owner);
        var viewer = Member("acme", WorkspaceRole.Viewer);

        // The model settings: an edit, a stale write refused as a conflict, a viewer refused by the gateway, another workspace sees nothing.
        var edited = await SettingsEdit.EditAsync(
            c => models.GetSettingsAsync(ana, c), (s, v, c) => models.UpdateSettingsAsync(ana, s, v, c),
            s => Result.Success(s with { PermittedConnections = ["ollama"] }), new ModelSettings(), ct);
        edited.Value.Version.Should().Be(1);
        (await models.GetSettingsAsync(ana, ct))!.Value.PermittedConnections.Should().Equal("ollama");
        await FluentActions.Awaiting(async () => await models.UpdateSettingsAsync(ana, new ModelSettings { RetentionDays = 100_000 }, 1, ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.PolicyExceedsDeployment);
        await FluentActions.Awaiting(async () => await models.UpdateSettingsAsync(ana, new ModelSettings(), 0, ct)).Should().ThrowAsync<PlaneConflictException>();
        await FluentActions.Awaiting(async () => await models.UpdateSettingsAsync(viewer, new ModelSettings(), 1, ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.AuthComponentRefused);
        (await models.GetSettingsAsync(other, ct)).Should().BeNull();

        // The agent tenant's settings: Studio's fields written, the version moving on.
        await agents.EnsureTenantAsync(Provisioning("acme"), ct);
        var settings = await agents.GetTenantSettingsAsync(ana, ct);
        var written = await agents.UpdateTenantSettingsAsync(ana, settings.Value with { AllowUriInput = false, Retention = new AgentRetention(TimeSpan.FromDays(10)) }, settings.Version, ct);
        written.Version.Should().BeGreaterThan(settings.Version);
        written.Value.Retention.Runs.Should().Be(TimeSpan.FromDays(10));

        // The run plane: an unknown workflow is Prism AI Workflow's not-found, an instance of nobody's is null, and no approval waits.
        await FluentActions.Awaiting(async () => await runs.StartAsync(ana, new FlowRunStart("nothing", "1", RunId.New(TimeProvider.System)), ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Kind == ErrorKind.NotFound);
        (await runs.GetAsync(ana, "no-such-instance", ct)).Should().BeNull();
        (await runs.ListApprovalsAsync(ana, new ApprovalQuery(), ct)).Should().BeEmpty();

        // Each plane says what it is bound to.
        foreach (var plane in new IPlane[] { models, agents, runs })
        {
            var health = await plane.CheckAsync(ct);
            health.Reachable.Should().BeTrue();
            health.Supported.Should().BeTrue(plane.Component);
        }

        await host.StopAsync(ct);
    }

    private static async Task<AgentRunInfo> WaitForAsync(IAgentPlane agents, Principal by, RunId run, string status, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + Patience;
        AgentRunInfo? info = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            info = await agents.GetRunAsync(by, run, ct);
            if (info?.Status == status && (status != "WaitingForApproval" || info.Pending.Count > 0))
            {
                return info;
            }

            await Task.Delay(100, ct);
        }

        throw new TimeoutException($"The run is {info?.Status ?? "unknown"}, not {status}.");
    }

    private sealed class OneAgent(AgentDefinition definition) : IAgentDefinitionSource
    {
        public ValueTask<AgentDefinition?> FindAsync(string name, string? version, TenantId tenant, CancellationToken ct) =>
            ValueTask.FromResult(name == definition.Name && (version is null || version == definition.Version) ? definition : null);
    }
}
