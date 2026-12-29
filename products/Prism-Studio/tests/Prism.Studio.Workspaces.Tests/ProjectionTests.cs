using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Prism.Studio.Canvas;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces.Lifecycle;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Workspaces.Tests;

/// <summary>T4.6: for a table of policies, the tenant settings and the approval policy that must result (L06, section 5).</summary>
public sealed class DesiredTests
{
    public static TheoryData<string, WorkspacePolicy, Action<AgentsProjection>> Policies() => new()
    {
        { "default", new WorkspacePolicy(), p => p.Should().BeEquivalentTo(new AgentsProjection { MaxRisk = Risks.Destructive }) },
        { "risk", new WorkspacePolicy { Tools = new ToolPolicyRules { MaxRisk = Risks.ReadOnly } }, p => p.MaxRisk.Should().Be(Risks.ReadOnly) },
        { "tools", new WorkspacePolicy { Tools = new ToolPolicyRules { AllowedTools = ["lookup"], AllowedHosts = ["*.example.com"] } },
            p => (p.AllowedTools, p.HttpFetchHosts).Should().BeEquivalentTo((new[] { "lookup" }, new[] { "*.example.com" })) },
        { "isolation", new WorkspacePolicy { Sandbox = new SandboxPolicyRules { MinimumIsolation = Isolations.VirtualMachine, WidestLimits = new SandboxLimitSettings { MemoryBytes = 512 } } },
            p => (p.MinimumIsolation, p.SandboxLimits.MemoryBytes).Should().Be((Isolations.VirtualMachine, 512L)) },
        { "lowestIsolation", new WorkspacePolicy { Sandbox = new SandboxPolicyRules { MinimumIsolation = Isolations.SharedKernel } }, p => p.MinimumIsolation.Should().BeNull("the deployment's applies") },
        { "ceiling", new WorkspacePolicy { LimitCeiling = new LimitSettings { MaxSteps = 12 } }, p => p.LimitCeiling!.MaxSteps.Should().Be(12) },
        { "capture", new WorkspacePolicy { CaptureContent = true }, p => p.CaptureContent.Should().BeFalse("the deployment does not allow it") },
    };

    [Theory]
    [MemberData(nameof(Policies))]
    public void A_policy_decides_the_tenants_fields(string name, WorkspacePolicy policy, Action<AgentsProjection> expect)
    {
        _ = name;
        expect(Desired.Agents(PolicyCombiner.Combine(new DeploymentPolicy(), policy, 1)));
    }

    [Fact]
    public void The_sandbox_ceiling_is_the_profiles_within_the_policy()
    {
        var policy = PolicyCombiner.Combine(new DeploymentPolicy(), new WorkspacePolicy
        {
            Sandbox = new SandboxPolicyRules { MinimumIsolation = Isolations.UserSpaceKernel, WidestLimits = new SandboxLimitSettings { MemoryBytes = 1024 } },
        }, 1);

        var withProfiles = Desired.Agents(policy, new Catalogue.SandboxCeiling(Isolations.VirtualMachine) { MemoryBytes = 2048, Processors = 2 });
        var withLooseProfiles = Desired.Agents(policy, new Catalogue.SandboxCeiling(Isolations.SharedKernel) { MemoryBytes = 512 });

        withProfiles.MinimumIsolation.Should().Be(Isolations.VirtualMachine, "the profiles ask for more than the policy");
        withProfiles.SandboxLimits.Should().BeEquivalentTo(new SandboxLimitSettings { MemoryBytes = 1024, Processors = 2 });
        withLooseProfiles.MinimumIsolation.Should().Be(Isolations.UserSpaceKernel, "the policy's floor holds");
        withLooseProfiles.SandboxLimits.MemoryBytes.Should().Be(512);
        Desired.Agents(policy).SandboxLimits.MemoryBytes.Should().Be(1024, "without a profile, the policy's");
    }

    [Fact]
    public void Each_risk_class_that_needs_approval_is_a_rule_of_the_tenant()
    {
        var policy = PolicyCombiner.Combine(new DeploymentPolicy(), new WorkspacePolicy
        {
            Approvals = new ApprovalRules
            {
                ByRisk = new Dictionary<string, ApprovalRule>
                {
                    [Risks.Destructive] = new(true) { RequireApprovers = 2, ExpiresAfter = TimeSpan.FromHours(4) },
                    [Risks.StateChanging] = new(true) { AssignTo = ["group:ops", "role:admin"] },
                    [Risks.ReadOnly] = new(false),
                },
            },
        }, 1);

        var rules = Desired.Approvals(policy).Rules;

        rules.Select(r => r.Subject).Should().Equal("risk:state_changing", "risk:destructive");
        rules[0].Assignees.Should().Equal(["group:ops", "group:role:admin"], "a role is the group its members carry, which Prism-Agents matches by role claims");
        rules[1].Should().Match<AgentApprovalRule>(r => r.Assignees.Single() == Desired.DefaultAssignee && r.RequiredApprovers == 2 && r.ExpiresAfter == TimeSpan.FromHours(4));
        Desired.Approvals(PolicyCombiner.Combine(new DeploymentPolicy(), new WorkspacePolicy(), 1)).Rules.Should().BeEmpty();
    }

    [Fact]
    public void The_merge_replaces_the_projected_fields_and_keeps_the_others()
    {
        var current = new AgentTenantSettings
        {
            Tools = new AgentToolPolicy { MaxRisk = Risks.Destructive, McpServers = [new AgentMcpServer("crm", new Uri("https://crm.example/mcp"))], HostedTools = ["WebSearch"] },
            Retention = new AgentRetention(TimeSpan.FromDays(30)),
            PrismRag = new AgentPrismRagSettings { Workspace = "acme" },
            Sandbox = new AgentSandboxPolicy { NetworkDestinations = ["api.example.com:443"] },
            AllowUriInput = true,
        };

        var merged = Desired.Merge(current, new AgentsProjection { MaxRisk = Risks.ReadOnly, AllowedTools = ["lookup"], CaptureContent = true });

        merged.Tools.MaxRisk.Should().Be(Risks.ReadOnly);
        merged.Tools.Allowed.Should().Equal("lookup");
        merged.CaptureContent.Should().BeTrue();
        merged.Tools.McpServers.Should().ContainSingle(m => m.Name == "crm");
        merged.Tools.HostedTools.Should().Equal("WebSearch");
        merged.Retention.Runs.Should().Be(TimeSpan.FromDays(30));
        merged.PrismRag.Workspace.Should().Be("acme");
        merged.Sandbox.NetworkDestinations.Should().Equal("api.example.com:443");
        merged.AllowUriInput.Should().BeTrue();
    }
}

/// <summary>T4.6: the projector (L06, section 5): a change is applied once; a change that arrives during an apply leaves the row pending for the
/// next pass; the fields Studio does not project are left alone; a component that is down leaves the row failed, and the retry applies it.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ProjectorTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Principal Reader(WorkspaceId workspace) => WorkspaceSaga.SystemPrincipal(workspace, "provisioning");

    private static async Task<(SagaRig Rig, PostgreSqlPolicyStore Policies)> ActiveAsync(PostgreSqlFixture postgres)
    {
        var rig = await SagaRig.CreateAsync(postgres, projecting: true);
        await rig.CreateAsync(SagaRig.Acme);
        await rig.SettleAsync(SagaRig.Acme);
        return (rig, rig.Policies);
    }

    private static Task<Result<int>> SaveAsync(SagaRig rig, WorkspacePolicy policy) =>
        rig.Policies.SaveAsync(SagaRig.Acme, policy, null, "user:ada", rig.Time.GetUtcNow(), Ct).AsTask();

    [Fact]
    public async Task Creation_projects_the_default_policy_and_a_change_is_applied_once()
    {
        var (rig, _) = await ActiveAsync(postgres);
        await using var _r = rig;
        var created = await rig.Agents.GetTenantSettingsAsync(Reader(SagaRig.Acme), Ct);
        created.Value.Tools.MaxRisk.Should().Be(Risks.Destructive);

        await SaveAsync(rig, new WorkspacePolicy { Tools = new ToolPolicyRules { MaxRisk = Risks.ReadOnly } });
        (await rig.ScalarAsync<string>("SELECT state FROM prism_studio.workspace_provisioning WHERE workspace_id = 'acme' AND target = 'agents'")).Should().Be("pending");
        await rig.Saga.ApplyAsync(SagaRig.Acme, ProvisioningTargets.Agents, Ct);
        var applied = await rig.Agents.GetTenantSettingsAsync(Reader(SagaRig.Acme), Ct);
        await rig.Saga.ApplyAsync(SagaRig.Acme, ProvisioningTargets.Agents, Ct);

        applied.Value.Tools.MaxRisk.Should().Be(Risks.ReadOnly);
        (await rig.Agents.GetTenantSettingsAsync(Reader(SagaRig.Acme), Ct)).Version.Should().Be(applied.Version, "an applied row is not applied again");
        (await rig.ScalarAsync<string>("SELECT state || ':' || applied_version || ':' || component_version FROM prism_studio.workspace_provisioning WHERE workspace_id = 'acme' AND target = 'agents'"))
            .Should().Be($"applied:2:{applied.Version}");
    }

    [Fact]
    public async Task A_change_that_arrives_during_an_apply_leaves_the_row_pending_for_the_next_pass()
    {
        var rig = await SagaRig.CreateAsync(postgres, projecting: true);
        await using var _r = rig;
        await rig.CreateAsync(SagaRig.Acme);
        await rig.SettleAsync(SagaRig.Acme);
        Task? bump = null;
        rig.BeforeApply = target =>
        {
            if (target == ProvisioningTargets.Agents && bump is null)
            {
                bump = Task.Run(() => SaveAsync(rig, new WorkspacePolicy { Tools = new ToolPolicyRules { MaxRisk = Risks.StateChanging } }), Ct);
            }
        };
        await SaveAsync(rig, new WorkspacePolicy { Tools = new ToolPolicyRules { MaxRisk = Risks.ReadOnly } });

        await rig.Saga.ApplyAsync(SagaRig.Acme, ProvisioningTargets.Agents, Ct);
        await bump!;

        (await rig.ScalarAsync<string>("SELECT state || ':' || wanted_version || ':' || applied_version FROM prism_studio.workspace_provisioning WHERE workspace_id = 'acme' AND target = 'agents'"))
            .Should().Be("pending:3:2");
        await rig.Saga.ApplyAsync(SagaRig.Acme, ProvisioningTargets.Agents, Ct);
        (await rig.Agents.GetTenantSettingsAsync(Reader(SagaRig.Acme), Ct)).Value.Tools.MaxRisk.Should().Be(Risks.StateChanging);
        (await rig.ScalarAsync<string>("SELECT state || ':' || applied_version FROM prism_studio.workspace_provisioning WHERE workspace_id = 'acme' AND target = 'agents'")).Should().Be("applied:3");
    }

    [Fact]
    public async Task The_fields_Studio_does_not_project_are_left_as_the_component_has_them()
    {
        var (rig, _) = await ActiveAsync(postgres);
        await using var _r = rig;
        var admin = Reader(SagaRig.Acme);
        var current = await rig.Agents.GetTenantSettingsAsync(admin, Ct);
        await rig.Agents.UpdateTenantSettingsAsync(admin, current.Value with
        {
            Tools = current.Value.Tools with { McpServers = [new AgentMcpServer("crm", new Uri("https://crm.example/mcp"))] },
            Retention = new AgentRetention(TimeSpan.FromDays(30)),
        }, current.Version, Ct);

        await SaveAsync(rig, new WorkspacePolicy { Tools = new ToolPolicyRules { MaxRisk = Risks.ReadOnly } });
        await rig.Saga.ApplyAsync(SagaRig.Acme, ProvisioningTargets.Agents, Ct);

        var after = (await rig.Agents.GetTenantSettingsAsync(admin, Ct)).Value;
        after.Tools.MaxRisk.Should().Be(Risks.ReadOnly);
        after.Tools.McpServers.Should().ContainSingle(m => m.Name == "crm");
        after.Retention.Runs.Should().Be(TimeSpan.FromDays(30));
    }

    [Fact]
    public async Task A_component_that_is_down_leaves_the_row_failed_and_the_retry_applies_it()
    {
        var (rig, _) = await ActiveAsync(postgres);
        await using var _r = rig;
        var service = new WorkspaceSagaService(rig.Jobs, new PostgreSqlLeaseStore(rig.Source, rig.Time), rig.Saga, rig.Time, NullLogger<WorkspaceSagaService>.Instance);
        rig.Agents.Failure = SagaRig.Down("prism-agents");

        await SaveAsync(rig, new WorkspacePolicy
        {
            Approvals = new ApprovalRules { ByRisk = new Dictionary<string, ApprovalRule> { [Risks.Destructive] = new(true) } },
        });
        await new InProcessProjectionTrigger(rig.Saga, NullLogger<InProcessProjectionTrigger>.Instance).ApplyAsync(SagaRig.Acme, ProjectionVersions.PolicyTargets, Ct);

        (await rig.ScalarAsync<long>("SELECT count(*) FROM prism_studio.workspace_provisioning WHERE workspace_id = 'acme' AND state = 'failed'")).Should().Be(2);
        (await rig.ScalarAsync<string>("SELECT state FROM prism_studio.workspace_provisioning WHERE workspace_id = 'acme' AND target = 'workflow'")).Should().Be("applied");

        rig.Agents.Failure = null;
        rig.Time.Advance(TimeSpan.FromSeconds(3));
        (await service.SweepAsync(Ct)).Should().Be(1);
        (await rig.ScalarAsync<long>("SELECT count(*) FROM prism_studio.workspace_provisioning WHERE workspace_id = 'acme' AND state = 'applied'")).Should().Be(4);
        (await rig.Agents.GetTenantSettingsAsync(Reader(SagaRig.Acme), Ct)).Value.Approvals.Rules.Should().ContainSingle(r => r.Subject == "risk:destructive");
    }

    [Fact]
    public async Task The_policy_view_says_what_is_not_yet_in_effect()
    {
        var (rig, _) = await ActiveAsync(postgres);
        await using var _r = rig;
        rig.Agents.Failure = SagaRig.Down("prism-agents");
        await SaveAsync(rig, new WorkspacePolicy { Tools = new ToolPolicyRules { MaxRisk = Risks.ReadOnly } });
        await rig.Saga.ApplyAsync(SagaRig.Acme, ProvisioningTargets.Agents, Ct);

        using var scope = Infrastructure.Tenancy.WorkspaceScope.Begin(SagaRig.Acme);
        var states = await new ProjectionStateReader(rig.Source).ReadAsync(Ct);

        states.Select(s => s.Target).Should().Equal(ProvisioningTargets.Agents, ProvisioningTargets.AgentsApprovals, ProvisioningTargets.Workflow);
        states[0].Should().Match<ProjectionStateView>(s => s.State == "failed" && s.LastError!.StartsWith(StudioErrors.PlaneUnavailable, StringComparison.Ordinal));
        states[1].State.Should().Be("pending");
    }
}
