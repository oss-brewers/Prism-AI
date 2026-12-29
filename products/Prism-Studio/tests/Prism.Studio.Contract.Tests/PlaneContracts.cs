using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using static Prism.Studio.Contract.Tests.Contract;

namespace Prism.Studio.Contract.Tests;

/// <summary>What any binding of the model plane does (L06, sections 3.1, 4 and 8).</summary>
public abstract class ModelPlaneContract
{
    protected abstract IPlaneBinding Binding { get; }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Absent_settings_are_null_and_a_first_write_is_version_one()
    {
        var ana = Member(NewWorkspace(), WorkspaceRole.Admin);
        (await Binding.Models.GetSettingsAsync(ana, Ct)).Should().BeNull();
        var written = await Binding.Models.UpdateSettingsAsync(ana, new ModelSettings { PermittedConnections = ["scripted"] }, 0, Ct);
        written.Version.Should().Be(1);
        var read = await Binding.Models.GetSettingsAsync(ana, Ct);
        read!.Version.Should().Be(1);
        read.Value.PermittedConnections.Should().Equal("scripted");
    }

    [Fact]
    public async Task A_stale_write_is_a_conflict()
    {
        var ana = Member(NewWorkspace(), WorkspaceRole.Admin);
        await Binding.Models.UpdateSettingsAsync(ana, new ModelSettings(), 0, Ct);
        await FluentActions.Awaiting(async () => await Binding.Models.UpdateSettingsAsync(ana, new ModelSettings(), 0, Ct)).Should().ThrowAsync<PlaneConflictException>();
    }

    [Fact]
    public async Task Settings_stay_in_their_workspace()
    {
        var ana = Member(NewWorkspace(), WorkspaceRole.Admin);
        var bob = Member(NewWorkspace(), WorkspaceRole.Admin);
        await Binding.Models.UpdateSettingsAsync(ana, new ModelSettings { PermittedConnections = ["scripted"] }, 0, Ct);
        (await Binding.Models.GetSettingsAsync(bob, Ct)).Should().BeNull();
    }

    [Fact]
    public async Task A_principal_without_the_permission_is_refused_by_the_component()
    {
        var viewer = Member(NewWorkspace(), WorkspaceRole.Viewer);
        var refused = await FluentActions.Awaiting(async () => await Binding.Models.UpdateSettingsAsync(viewer, new ModelSettings(), 0, Ct)).Should().ThrowAsync<PlaneException>();
        refused.Which.Error.Code.Should().Be(StudioErrors.AuthComponentRefused);
        refused.Which.Error.Details.Should().ContainKey("permission");
    }

    [Fact]
    public async Task Quotas_are_written_and_read()
    {
        var ana = Member(NewWorkspace(), WorkspaceRole.Admin);
        await Binding.Models.UpdateQuotasAsync(ana, new ModelQuotas { TokensPerDay = 1_000 }, Ct);
        (await Binding.Models.GetQuotasAsync(ana, Ct)).TokensPerDay.Should().Be(1_000);
    }

    [Fact]
    public async Task A_workspace_cap_is_kept_with_the_settings_and_cannot_be_above_the_operators_assignment()
    {
        var ana = Member(NewWorkspace(), WorkspaceRole.Admin);
        await Binding.Models.UpdateQuotasAsync(ana, new ModelQuotas { TokensPerDay = 1_000 }, Ct);
        var above = async () => await Binding.Models.UpdateSettingsAsync(ana, new ModelSettings { Quotas = new ModelQuotaLimits { TokensPerDay = 2_000 } }, 0, Ct);
        (await above.Should().ThrowAsync<PlaneException>()).Which.Error.Code.Should().Be(StudioErrors.PolicyExceedsDeployment);
        await Binding.Models.UpdateSettingsAsync(ana, new ModelSettings { Quotas = new ModelQuotaLimits { TokensPerDay = 400 } }, 0, Ct);
        (await Binding.Models.GetSettingsAsync(ana, Ct))!.Value.Quotas!.TokensPerDay.Should().Be(400);
        (await Binding.Models.GetQuotasAsync(ana, Ct)).TokensPerDay.Should().Be(1_000, "the operator's assignment is apart from the cap");
    }

    [Fact]
    public async Task An_unknown_model_is_null_and_a_malformed_target_is_refused()
    {
        var ana = Member(NewWorkspace(), WorkspaceRole.Admin);
        (await Binding.Models.DescribeAsync(ana, "nowhere/nothing", Ct)).Should().BeNull();
        await FluentActions.Awaiting(async () => await Binding.Models.ResolveAsync(ana, "not a target", Ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.ModelBadTarget);
    }

    [Fact]
    public async Task The_plane_answers_its_health()
    {
        Binding.Models.Component.Should().Be("prism-gateway");
        Binding.Models.IsAvailable.Should().BeTrue();
        var health = await Binding.Models.CheckAsync(Ct);
        health.Reachable.Should().BeTrue();
        health.Supported.Should().BeTrue();
    }
}

/// <summary>What any binding of the agent plane does (L06, sections 3.2, 4 and 8).</summary>
public abstract class AgentPlaneContract
{
    protected abstract IPlaneBinding Binding { get; }

    /// <summary>Whether a started run keeps the identifier Studio made: in process, and over HTTP from Studio's runtime host, which gives Prism-Agents'
    /// API Studio's identifier (T12.4); a binding to a host that makes its own says false.</summary>
    protected virtual bool KeepsStudiosRunId => true;

    /// <summary>Whether the binding reads the audit chain; over HTTP it is not offered (L06, section 9).</summary>
    protected virtual bool ReadsAudit => true;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<Principal> TenantAsync(WorkspaceRole role = WorkspaceRole.Admin, params string[] groups)
    {
        var workspace = NewWorkspace();
        await Binding.Agents.EnsureTenantAsync(Provisioning(workspace), Ct);
        return Member(workspace, role, groups);
    }

    [Fact]
    public async Task A_tenant_is_ensured_twice_and_its_settings_are_written_with_their_version()
    {
        var ana = await TenantAsync();
        await Binding.Agents.EnsureTenantAsync(Provisioning(ana.Workspace), Ct);
        var settings = await Binding.Agents.GetTenantSettingsAsync(ana, Ct);
        var written = await Binding.Agents.UpdateTenantSettingsAsync(ana, settings.Value with { AllowUriInput = false }, settings.Version, Ct);
        written.Version.Should().BeGreaterThan(settings.Version);
        await FluentActions.Awaiting(async () => await Binding.Agents.UpdateTenantSettingsAsync(ana, settings.Value, settings.Version, Ct))
            .Should().ThrowAsync<PlaneConflictException>();
    }

    [Fact]
    public async Task A_run_waits_for_its_approval_and_completes_once_approved()
    {
        var ana = await TenantAsync(WorkspaceRole.Admin, ApproverGroup);
        var run = RunId.New(TimeProvider.System);
        var started = await Binding.Agents.StartRunAsync(ana, new AgentRunStart(Agent, AgentVersion, run) { Input = [new ChatMessage(ChatRole.User, "Delete the report.")] }, Ct);
        if (KeepsStudiosRunId)
        {
            started.Run.Should().Be(run);
        }

        run = started.Run;
        started.Session.Should().NotBeNullOrEmpty();

        var waiting = await WaitForAsync(Binding.Agents, ana, run, "WaitingForApproval", Ct);
        var approval = waiting.Pending.Should().ContainSingle().Subject;
        approval.Kind.Should().Be(PendingKind.ToolApproval);
        approval.Assignees.Should().Equal("group:" + ApproverGroup);
        (await Binding.Agents.ListApprovalsAsync(ana, new ApprovalQuery(), Ct)).Select(p => p.Id).Should().Equal(approval.Id);

        var events = await Binding.Agents.ReadEventsAsync(ana, run, 0, follow: false, includeTree: false, Ct).ToListAsync(Ct);
        events.Select(e => e.Type).Should().Contain(["run.started", "approval.requested"]);
        events.Where(e => e.Sequence is not null).Select(e => e.Sequence!.Value).Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
        events.Should().OnlyContain(e => e.Payload.ValueKind == JsonValueKind.Object);
        var after = events.Last(e => e.Sequence is not null).Sequence!.Value;

        await Binding.Agents.DecideAsync(ana, run, approval.Id, new ApprovalDecision(ApprovalVerdict.Approve, ana.Subject), Ct);
        (await WaitForAsync(Binding.Agents, ana, run, "Completed", Ct)).Output.Should().NotBeNullOrEmpty("a completed run carries its answer");
        (await Binding.Agents.ReadEventsAsync(ana, run, after, follow: false, includeTree: false, Ct).ToListAsync(Ct))
            .Should().NotBeEmpty().And.OnlyContain(e => e.Sequence == null || e.Sequence > after);
        await FluentActions.Awaiting(async () => await Binding.Agents.DecideAsync(ana, run, approval.Id, new ApprovalDecision(ApprovalVerdict.Reject, ana.Subject), Ct))
            .Should().ThrowAsync<PlaneException>();
    }

    [Fact]
    public async Task A_run_is_not_seen_from_another_workspace()
    {
        var ana = await TenantAsync(WorkspaceRole.Admin, ApproverGroup);
        var bob = await TenantAsync(WorkspaceRole.Owner, ApproverGroup);
        var run = (await Binding.Agents.StartRunAsync(ana, new AgentRunStart(Agent, AgentVersion, RunId.New(TimeProvider.System)) { Input = [new ChatMessage(ChatRole.User, "Delete it.")] }, Ct)).Run;
        var waiting = await WaitForAsync(Binding.Agents, ana, run, "WaitingForApproval", Ct);

        (await Binding.Agents.GetRunAsync(bob, run, Ct)).Should().BeNull();
        (await Binding.Agents.ListApprovalsAsync(bob, new ApprovalQuery(), Ct)).Should().BeEmpty();
        await FluentActions.Awaiting(async () => await Binding.Agents.ReadEventsAsync(bob, run, 0, false, false, Ct).ToListAsync(Ct)).Should().ThrowAsync<PlaneException>();
        await FluentActions.Awaiting(async () => await Binding.Agents.DecideAsync(bob, run, waiting.Pending[0].Id, new ApprovalDecision(ApprovalVerdict.Approve, bob.Subject), Ct))
            .Should().ThrowAsync<PlaneException>();
    }

    [Fact]
    public async Task A_decider_outside_the_assignees_is_refused()
    {
        var ana = await TenantAsync(WorkspaceRole.Admin);
        var run = (await Binding.Agents.StartRunAsync(ana, new AgentRunStart(Agent, AgentVersion, RunId.New(TimeProvider.System)) { Input = [new ChatMessage(ChatRole.User, "Delete it.")] }, Ct)).Run;
        var waiting = await WaitForAsync(Binding.Agents, ana, run, "WaitingForApproval", Ct);
        await FluentActions.Awaiting(async () => await Binding.Agents.DecideAsync(ana, run, waiting.Pending[0].Id, new ApprovalDecision(ApprovalVerdict.Approve, ana.Subject), Ct))
            .Should().ThrowAsync<PlaneException>();
        (await Binding.Agents.GetRunAsync(ana, run, Ct))!.Status.Should().Be("WaitingForApproval");
    }

    [Fact]
    public async Task An_unknown_agent_is_not_found_and_an_unknown_run_is_null()
    {
        var ana = await TenantAsync();
        await FluentActions.Awaiting(async () => await Binding.Agents.StartRunAsync(ana, new AgentRunStart("nobody", "1", RunId.New(TimeProvider.System))
        {
            Input = [new ChatMessage(ChatRole.User, "hello")],
        }, Ct)).Should().ThrowAsync<PlaneException>().Where(e => e.Error.Kind == ErrorKind.NotFound);
        (await Binding.Agents.GetRunAsync(ana, RunId.New(TimeProvider.System), Ct)).Should().BeNull();
    }

    [Fact]
    public async Task An_audit_record_of_a_workspace_is_read_back_by_it_alone()
    {
        var ana = await TenantAsync();
        var bob = await TenantAsync();
        var entry = new AuditEntry("user", ana.Subject, "contract.check", "design", "d1", "succeeded", DateTimeOffset.UtcNow);
        if (!ReadsAudit)
        {
            // Over HTTP the record goes to the outbox that the runtime host delivers, and the chain is read where the plane is in process.
            await FluentActions.Awaiting(async () => await Binding.Agents.QueryAuditAsync(ana, new AuditQuery { Action = "contract.check" }, Ct))
                .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.PlaneUnsupported);
            return;
        }

        await Binding.Agents.WriteAuditAsync(ana.Workspace, entry, Ct);
        (await Binding.Agents.QueryAuditAsync(ana, new AuditQuery { Action = "contract.check" }, Ct)).Records.Should().ContainSingle()
            .Which.Entry.TargetId.Should().Be("d1");
        (await Binding.Agents.QueryAuditAsync(bob, new AuditQuery { Action = "contract.check" }, Ct)).Records.Should().BeEmpty();
    }

    [Fact]
    public async Task The_plane_answers_its_health()
    {
        Binding.Agents.Component.Should().Be("prism-agents");
        var health = await Binding.Agents.CheckAsync(Ct);
        health.Reachable.Should().BeTrue();
        health.Supported.Should().BeTrue();
    }
}

/// <summary>What any binding of the run plane does without a workflow of its own (L06, sections 3.3, 4 and 8); the flows of T7 add theirs.</summary>
public abstract class RunPlaneContract
{
    protected abstract IPlaneBinding Binding { get; }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_unknown_workflow_is_not_found()
    {
        var ana = Member(NewWorkspace(), WorkspaceRole.Admin);
        await FluentActions.Awaiting(async () => await Binding.Runs.StartAsync(ana, new FlowRunStart("nothing", "1", RunId.New(TimeProvider.System)), Ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Kind == ErrorKind.NotFound);
    }

    [Fact]
    public async Task An_unknown_instance_is_null_and_its_events_are_not_found()
    {
        var ana = Member(NewWorkspace(), WorkspaceRole.Admin);
        (await Binding.Runs.GetAsync(ana, "inst-nothing", Ct)).Should().BeNull();
        await FluentActions.Awaiting(async () => await Binding.Runs.ReadEventsAsync(ana, "inst-nothing", 0, false, Ct).ToListAsync(Ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.NotFound);
    }

    [Fact]
    public async Task A_new_workspace_has_no_approval_waiting()
    {
        var ana = Member(NewWorkspace(), WorkspaceRole.Admin);
        (await Binding.Runs.ListApprovalsAsync(ana, new ApprovalQuery(), Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task Erasure_without_its_permission_is_refused()
    {
        var viewer = Member(NewWorkspace(), WorkspaceRole.Viewer);
        await FluentActions.Awaiting(async () => await Binding.Runs.EraseTenantAsync(viewer, Ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.AuthComponentRefused);
    }

    [Fact]
    public async Task The_plane_answers_its_health()
    {
        Binding.Runs.Component.Should().Be("prism-workflow");
        (await Binding.Runs.CheckAsync(Ct)).Reachable.Should().BeTrue();
    }
}

[Trait("Category", "Contract")]
public sealed class InProcessModelPlaneContract(InProcessBinding binding) : ModelPlaneContract
{
    protected override IPlaneBinding Binding => binding;
}

[Trait("Category", "Contract")]
public sealed class InProcessAgentPlaneContract(InProcessBinding binding) : AgentPlaneContract
{
    protected override IPlaneBinding Binding => binding;
}

[Trait("Category", "Contract")]
public sealed class InProcessRunPlaneContract(InProcessBinding binding) : RunPlaneContract
{
    protected override IPlaneBinding Binding => binding;
}

public sealed class FakeModelPlaneContract : ModelPlaneContract
{
    protected override IPlaneBinding Binding { get; } = new FakeBinding();
}

public sealed class FakeAgentPlaneContract : AgentPlaneContract
{
    protected override IPlaneBinding Binding { get; } = new FakeBinding();
}

public sealed class FakeRunPlaneContract : RunPlaneContract
{
    protected override IPlaneBinding Binding { get; } = new FakeBinding();
}
