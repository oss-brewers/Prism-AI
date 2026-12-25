using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Prism.Agents;
using Prism.Agents.Definition;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;
using Prism.Gateway;
using Prism.Gateway.Testing;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces;
using Prism.Studio.Workspaces.Lifecycle;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Host.Tests;

/// <summary>T4.6, at run time: after a policy change that lowers the tool risk ceiling is projected, the real Prism-Agents refuses a run of an
/// agent with a tool above it; before it, the same tool runs.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Runtime")]
public sealed class ProjectionRuntimeTests(PostgreSqlFixture postgres)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task A_lowered_risk_ceiling_is_enforced_by_Prism_Agents()
    {
        var ct = TestContext.Current.CancellationToken;
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        var provider = new ScriptedModelProvider();
        provider.AddChatModel("chat", new ScriptedChatClient(
            ScriptedResponse.WithToolCall("delete_thing", new Dictionary<string, object?> { ["name"] = "first" }, "call-1"), ScriptedResponse.WithText("Done."),
            ScriptedResponse.WithToolCall("delete_thing", new Dictionary<string, object?> { ["name"] = "second" }, "call-2"), ScriptedResponse.WithText("Could not.")));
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
            .AddTool(AIFunctionFactory.Create((string name) => { lock (deleted) { deleted.Add(name); } return "deleted"; }, "delete_thing"), ToolRisk.Destructive)
            .Build()));
        await using var host = builder.Build();
        await host.StartAsync(ct);
        var agents = host.Services.GetRequiredService<IAgentPlane>();
        var models = host.Services.GetRequiredService<IModelPlane>();

        await using var data = NpgsqlDataSource.Create(app);
        var source = new StudioDataSource(data);
        var policies = new PostgreSqlPolicyStore(source, new DeploymentPolicy(), [new ProjectionVersions(TimeProvider.System)]);
        var projector = new SettingsProjector(agents, models, policies);
        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync(ct);
            await using var insert = new NpgsqlCommand("INSERT INTO prism_studio.workspaces (id, name, state, created_by, created_at, state_changed_at) VALUES ('acme', 'acme', 'active', gen_random_uuid(), now(), now())", connection);
            await insert.ExecuteNonQueryAsync(ct);
        }

        var acme = new WorkspaceId("acme");
        var ana = new Principal(acme, "user:ana", PrincipalKind.User).WithPermissions(PermissionMap.For(WorkspaceRole.Admin));

        // The default policy: the tool runs.
        await projector.ApplyAsync(acme, ProvisioningTargets.Agents, ct);
        await RunAsync(agents, ana, "Delete the first.", ct);
        deleted.Should().Equal("first");

        // The ceiling lowered to StateChanging and projected: Prism-Agents denies the call.
        (await policies.SaveAsync(acme, new WorkspacePolicy { Tools = new ToolPolicyRules { MaxRisk = Risks.StateChanging } }, null, "user:ana", DateTimeOffset.UtcNow, ct)).IsSuccess.Should().BeTrue();
        await projector.ApplyAsync(acme, ProvisioningTargets.Agents, ct);
        (await agents.GetTenantSettingsAsync(WorkspaceSaga.SystemPrincipal(acme, "provisioning"), ct)).Value.Tools.MaxRisk.Should().Be(Risks.StateChanging);
        var refused = await FluentActions.Awaiting(async () => await RunAsync(agents, ana, "Delete the second.", ct)).Should().ThrowAsync<PlaneException>();

        refused.Which.Message.Should().Contain("delete_thing", "Prism-Agents refuses an agent with a tool above the tenant's ceiling");
        deleted.Should().Equal(["first"], "the second call was above the workspace's ceiling");
        await host.StopAsync(ct);
    }

    private static async Task<RunId> RunAsync(IAgentPlane agents, Principal by, string text, CancellationToken ct)
    {
        var run = RunId.New(TimeProvider.System);
        await agents.StartRunAsync(by, new AgentRunStart("helper", "1", run) { Input = [new ChatMessage(ChatRole.User, text)] }, ct);
        var deadline = DateTimeOffset.UtcNow + Patience;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if ((await agents.GetRunAsync(by, run, ct))?.Status is "Completed" or "Failed")
            {
                return run;
            }

            await Task.Delay(100, ct);
        }

        throw new TimeoutException("The run did not end.");
    }

    private sealed class OneAgent(AgentDefinition definition) : IAgentDefinitionSource
    {
        public ValueTask<AgentDefinition?> FindAsync(string name, string? version, TenantId tenant, CancellationToken ct) =>
            ValueTask.FromResult(name == definition.Name && (version is null || version == definition.Version) ? definition : null);
    }
}
