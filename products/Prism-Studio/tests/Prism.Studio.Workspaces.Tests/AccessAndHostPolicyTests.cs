using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Prism.Studio.Infrastructure.Health;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces.Lifecycle;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Workspaces.Tests;

/// <summary>The policy's rule that a person reaches a workspace only with a second factor (L08, section 4): it holds when either level asks
/// it, a workspace that does not ask it exceeds nothing, and a policy stored before the rule existed reads as not asking it.</summary>
public sealed class AccessRuleTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void The_rule_holds_when_the_deployment_or_the_workspace_asks_it(bool deployment, bool workspace, bool expected) =>
        PolicyCombiner.Combine(new DeploymentPolicy { Access = new AccessRules { RequireSecondFactor = deployment } },
            new WorkspacePolicy { Access = new AccessRules { RequireSecondFactor = workspace } }, 1).RequireSecondFactor.Should().Be(expected);

    [Fact]
    public void A_workspace_that_does_not_ask_it_exceeds_nothing_and_is_valid()
    {
        var deployment = new DeploymentPolicy { Access = new AccessRules { RequireSecondFactor = true } };

        PolicyCombiner.Exceeds(deployment, new WorkspacePolicy()).Should().BeEmpty("the deployment's rule holds whatever the workspace says");
        PolicyCombiner.Exceeds(deployment, new WorkspacePolicy { Access = new AccessRules { RequireSecondFactor = true } }).Should().BeEmpty();
        PolicyValidation.Validate(new WorkspacePolicy { Access = new AccessRules { RequireSecondFactor = true } }).Should().BeEmpty();
    }

    [Fact]
    public void A_policy_stored_before_the_rule_reads_as_not_asking_it_and_the_rule_is_written_as_access()
    {
        var stored = JsonSerializer.Deserialize<WorkspacePolicy>("""{"tools":{"maxRisk":"ReadOnly"},"captureContent":false,"testsObeyPolicy":true}""", PolicyJson.Options)!;
        stored.Access.RequireSecondFactor.Should().BeFalse();

        var written = JsonSerializer.SerializeToElement(new WorkspacePolicy { Access = new AccessRules { RequireSecondFactor = true } }, PolicyJson.Options);
        written.GetProperty("access").GetProperty("requireSecondFactor").GetBoolean().Should().BeTrue();
        JsonSerializer.SerializeToElement(PolicyCombiner.Combine(new DeploymentPolicy(), new WorkspacePolicy(), 0), PolicyJson.Options)
            .GetProperty("requireSecondFactor").GetBoolean().Should().BeFalse("the policy in force always says whether it asks it");
    }

    [Fact]
    public void The_deployments_section_binds_the_rule()
    {
        var (policy, problems) = PolicyValidation.Read(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Prism:Studio:Policy:Access:RequireSecondFactor"] = "true" }).Build());

        problems.Should().BeEmpty();
        policy.Access.RequireSecondFactor.Should().BeTrue();
    }
}

/// <summary>The hosts a workspace's policy in force allows at run time (L08, section 4.4): the judgement of publication (CNV-608) over the
/// deployment's policy and the workspace's stored one, kept for a minute; and over the deployment's alone where no workspace's can be read.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class WorkspaceHostPolicyTests(PostgreSqlFixture postgres)
{
    private static readonly WorkspaceId Acme = new("acme"), Globex = new("globex");

    private static readonly DeploymentPolicy Deployment = new() { Tools = new ToolPolicyRules { AllowedHosts = ["*.example.com", "partner.test"] } };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_host_is_allowed_when_the_deployment_and_the_workspace_both_allow_it()
    {
        var (store, time, data) = await StoreAsync();
        await using var _ = data;
        (await store.SaveAsync(Acme, new WorkspacePolicy { Tools = new ToolPolicyRules { AllowedHosts = ["api.example.com"] } }, null, "user:ada", time.GetUtcNow(), Ct)).IsSuccess.Should().BeTrue();
        var hosts = new WorkspaceHostPolicy(store, time);

        (await hosts.AllowsAsync(Acme, "api.example.com", Ct)).Should().BeTrue();
        (await hosts.AllowsAsync(Acme, "API.Example.com", Ct)).Should().BeTrue("a host's name has no case");
        (await hosts.AllowsAsync(Acme, "files.example.com", Ct)).Should().BeFalse("the workspace narrowed the deployment's hosts to one");
        (await hosts.AllowsAsync(Acme, "partner.test", Ct)).Should().BeFalse();
        (await hosts.AllowsAsync(Acme, "evil.test", Ct)).Should().BeFalse();

        // A workspace that saved no policy has the deployment's hosts, and no other workspace's.
        (await hosts.AllowsAsync(Globex, "files.example.com", Ct)).Should().BeTrue();
        (await hosts.AllowsAsync(Globex, "partner.test", Ct)).Should().BeTrue();
        (await hosts.AllowsAsync(Globex, "evil.test", Ct)).Should().BeFalse();
    }

    [Fact]
    public async Task A_change_of_the_policy_holds_within_a_minute()
    {
        var (store, time, data) = await StoreAsync();
        await using var _ = data;
        var hosts = new WorkspaceHostPolicy(store, time);
        (await hosts.AllowsAsync(Acme, "files.example.com", Ct)).Should().BeTrue();

        await store.SaveAsync(Acme, new WorkspacePolicy { Tools = new ToolPolicyRules { AllowedHosts = [] } }, null, "user:ada", time.GetUtcNow(), Ct);
        time.Advance(WorkspaceHostPolicy.Refresh - TimeSpan.FromSeconds(1));
        (await hosts.AllowsAsync(Acme, "files.example.com", Ct)).Should().BeTrue("the policy read is kept for a minute");

        time.Advance(TimeSpan.FromSeconds(2));
        (await hosts.AllowsAsync(Acme, "files.example.com", Ct)).Should().BeFalse("an empty list allows nothing");
    }

    [Fact]
    public async Task Without_a_workspaces_policy_to_read_the_deployments_alone_holds()
    {
        var hosts = new WorkspaceHostPolicy(Deployment);

        (await hosts.AllowsAsync(Acme, "api.example.com", Ct)).Should().BeTrue();
        (await hosts.AllowsAsync(Acme, "evil.test", Ct)).Should().BeFalse();
        (await new WorkspaceHostPolicy(new DeploymentPolicy()).AllowsAsync(Acme, "anything.test", Ct)).Should().BeTrue("a deployment that names no hosts allows every one");
    }

    private async Task<(PostgreSqlPolicyStore Store, FakeTimeProvider Time, NpgsqlDataSource Data)> StoreAsync()
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        await WorkspaceRows(owner, "acme", "globex");
        var data = NpgsqlDataSource.Create(app);
        return (new PostgreSqlPolicyStore(new StudioDataSource(data), Deployment, []), new FakeTimeProvider(DateTimeOffset.UtcNow), data);
    }

    internal static async Task WorkspaceRows(string owner, params string[] ids)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        foreach (var id in ids)
        {
            await using var insert = new NpgsqlCommand("INSERT INTO prism_studio.workspaces (id, name, state, created_by, created_at, state_changed_at) VALUES (@id, @id, 'active', gen_random_uuid(), now(), now())", connection);
            insert.Parameters.AddWithValue("id", id);
            await insert.ExecuteNonQueryAsync(Ct);
        }
    }
}

/// <summary>The operator's provisioning check (<c>GET /api/v1/admin/health</c>): each workspace's own check, summed over the deployment.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class DeploymentProvisioningHealthTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task It_counts_the_workspaces_a_component_refused_or_keeps_waiting_and_names_the_longest_waiting()
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        await WorkspaceHostPolicyTests.WorkspaceRows(owner, "acme", "globex", "initech", "umbrella", "hooli", "soylent");
        var now = DateTimeOffset.UtcNow;
        await using var data = NpgsqlDataSource.Create(app);
        var health = new DeploymentProvisioningHealth(new StudioDataSource(data), new SystemScope(new NoAuditor(), TimeProvider.System), new FakeTimeProvider(now));

        (await health.ReadAsync(Ct)).Should().ContainSingle().Which.Should().BeEquivalentTo(
            new HealthCheckView(DeploymentProvisioningHealth.Name, HealthState.Healthy, "Every component has every workspace's settings.") { Value = 0 });

        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync(Ct);
            foreach (var (workspace, target, state, age) in new[]
                     {
                         ("acme", "agents", "applied", 60), ("acme", "workflow", "applied", 60),           // well
                         ("globex", "agents", "failed", 30), ("globex", "workflow", "applied", 60),          // refused
                         ("initech", "gateway", "pending", 1),                                              // being taken now: not counted
                         ("umbrella", "agents", "pending", 45),                                             // waits beyond patience
                         ("hooli", "agents", "failed", 90), ("hooli", "workflow", "failed", 10),            // refused twice, the longest waiting
                         ("soylent", "workflow", "failed", 20),
                     })
            {
                await using var insert = new NpgsqlCommand("""
                    INSERT INTO prism_studio.workspace_provisioning (workspace_id, target, state, next_attempt_at, updated_at) VALUES (@w, @t, @s, @at, @at)
                    """, connection);
                insert.Parameters.AddWithValue("w", workspace);
                insert.Parameters.AddWithValue("t", target);
                insert.Parameters.AddWithValue("s", state);
                insert.Parameters.AddWithValue("at", now.AddMinutes(-age));
                await insert.ExecuteNonQueryAsync(Ct);
            }

            // A workspace being deleted is not the operator's to mend.
            await using var deleting = new NpgsqlCommand("UPDATE prism_studio.workspaces SET state = 'deleting' WHERE id = 'soylent'", connection);
            await deleting.ExecuteNonQueryAsync(Ct);
        }

        var check = (await health.ReadAsync(Ct)).Should().ContainSingle().Subject;

        check.Name.Should().Be("workspace-provisioning");
        check.Status.Should().Be(HealthState.Degraded);
        check.Value.Should().Be(3, "globex, umbrella and hooli; acme is well, initech is being served, soylent is being deleted");
        check.Summary.Should().Be("3 workspace(s) have settings a component has refused or not yet taken (2 refused): hooli, umbrella, globex.");
        check.At.Should().BeCloseTo(now.AddMinutes(-90), TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task It_names_a_few_and_counts_the_rest()
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        var ids = Enumerable.Range(1, 5).Select(i => $"ws-{i}").ToArray();
        await WorkspaceHostPolicyTests.WorkspaceRows(owner, ids);
        var now = DateTimeOffset.UtcNow;
        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync(Ct);
            foreach (var (id, i) in ids.Select((id, i) => (id, i)))
            {
                await using var insert = new NpgsqlCommand("""
                    INSERT INTO prism_studio.workspace_provisioning (workspace_id, target, state, next_attempt_at, updated_at) VALUES (@w, 'agents', 'failed', @at, @at)
                    """, connection);
                insert.Parameters.AddWithValue("w", id);
                insert.Parameters.AddWithValue("at", now.AddMinutes(-60 + i));
                await insert.ExecuteNonQueryAsync(Ct);
            }
        }

        await using var data = NpgsqlDataSource.Create(app);
        var check = (await new DeploymentProvisioningHealth(new StudioDataSource(data), new SystemScope(new NoAuditor(), TimeProvider.System), new FakeTimeProvider(now)).ReadAsync(Ct)).Single();

        check.Value.Should().Be(5);
        check.Summary.Should().EndWith(": ws-1, ws-2, ws-3 and 2 more.");
    }

    private sealed class NoAuditor : ISystemScopeAuditor
    {
        public void Opened(string reason, WorkspaceId? workspace, Kernel.Ids.UserId? user, DateTimeOffset at)
        {
        }
    }
}
