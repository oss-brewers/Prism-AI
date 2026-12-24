using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Hosting.Hosts;
using static Prism.Agents.Tests.Management.Callers;
using static Prism.Agents.Tests.Runtime.RunEndReasonTests;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Management;

/// <summary>WP-1.13: the run controls (design 04, section 11; SEC-10). Each operation on a run in each status is allowed, refused with a
/// conflict, or a no-op, as the table of <c>RunControl</c> and design 04, section 11 say; each is refused without its permission, before the
/// run host is called; a run of another tenant is not found.</summary>
[Trait("Category", "Component")]
public sealed class RunControlTests
{
    public enum Status { Running, WaitingForApproval, Suspended, Ended }

    public enum Operation { Cancel, Suspend, Resume, Decide, Answer, Propose }

    /// <summary>The table: the result of each operation in each status: <c>ok</c>, <c>no-op</c>, or the code of the conflict.</summary>
    public static TheoryData<Status, Operation, string> Table => new()
    {
        { Status.Running, Operation.Cancel, "ok" },
        { Status.Running, Operation.Suspend, "ok" },
        { Status.Running, Operation.Resume, AgentErrorCodes.RunNotSuspended },
        { Status.Running, Operation.Decide, AgentErrorCodes.RunNotWaiting },
        { Status.Running, Operation.Answer, AgentErrorCodes.RunNotWaiting },
        { Status.Running, Operation.Propose, AgentErrorCodes.RunNotWaiting },
        { Status.WaitingForApproval, Operation.Cancel, "ok" },
        { Status.WaitingForApproval, Operation.Suspend, "ok" },
        { Status.WaitingForApproval, Operation.Resume, AgentErrorCodes.RunNotSuspended },
        { Status.WaitingForApproval, Operation.Decide, "ok" },
        { Status.WaitingForApproval, Operation.Answer, AgentErrorCodes.RunNotWaiting },
        { Status.WaitingForApproval, Operation.Propose, "ok" },
        { Status.Suspended, Operation.Cancel, "ok" },
        { Status.Suspended, Operation.Suspend, "no-op" },
        { Status.Suspended, Operation.Resume, "ok" },
        { Status.Suspended, Operation.Decide, AgentErrorCodes.RunNotWaiting },
        { Status.Suspended, Operation.Answer, AgentErrorCodes.RunNotWaiting },
        { Status.Suspended, Operation.Propose, AgentErrorCodes.RunNotWaiting },
        { Status.Ended, Operation.Cancel, AgentErrorCodes.RunAlreadyEnded },
        { Status.Ended, Operation.Suspend, AgentErrorCodes.RunAlreadyEnded },
        { Status.Ended, Operation.Resume, AgentErrorCodes.RunAlreadyEnded },
        { Status.Ended, Operation.Decide, AgentErrorCodes.RunAlreadyEnded },
        { Status.Ended, Operation.Answer, AgentErrorCodes.RunAlreadyEnded },
        { Status.Ended, Operation.Propose, AgentErrorCodes.RunAlreadyEnded },
    };

    [Theory]
    [MemberData(nameof(Table))]
    public async Task Each_operation_on_a_run_in_each_status(Status status, Operation operation, string expected)
    {
        await using var scene = await SceneAsync(status);

        var act = () => Apply(scene, operation, Operator);

        if (expected is "ok" or "no-op")
        {
            await act.Should().NotThrowAsync();
            await scene.ThenAsync(operation, expected);
        }
        else
        {
            (await act.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(expected);
        }
    }

    public static TheoryData<Operation, string> Permission => new()
    {
        { Operation.Cancel, Permissions.RunsCancel },
        { Operation.Suspend, Permissions.RunsSuspend },
        { Operation.Resume, Permissions.RunsSuspend },
        { Operation.Decide, Permissions.ApprovalsDecide },
        { Operation.Answer, Permissions.RunsAnswer },
        { Operation.Propose, Permissions.ApprovalsDecide },
    };

    [Theory]
    [MemberData(nameof(Permission))]
    public async Task Each_is_refused_without_its_permission_before_the_host_is_called(Operation operation, string permission)
    {
        await using var scene = await SceneAsync(Status.WaitingForApproval);
        var allButOne = With([.. new[] { Permissions.RunsRead, Permissions.RunsReadContent, Permissions.RunsCancel, Permissions.RunsSuspend, Permissions.RunsAnswer, Permissions.ApprovalsDecide }
            .Where(p => p != permission)]);

        var act = () => Apply(scene, operation, allButOne);

        (await act.Should().ThrowAsync<PermissionDeniedException>()).Which.Permission.Should().Be(permission);
        (await scene.Rig.StateAsync(scene.Handle, _ => true)).Status.Should().Be(RunStatus.WaitingForApproval, "the host was not called");
        (await scene.Rig.Host.AuditAsync()).Should().Contain(a => a.Action == "authorization.refused" && a.Details["permission"] == permission && a.TargetId == scene.Handle.Id.Value);
        scene.Release();
    }

    [Fact]
    public async Task Another_tenants_run_is_not_found_whatever_the_callers_permissions()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.Authorizing(), runHost: true);
        var theirs = await rig.Host.CreateRunAsync(OtherTenant);
        var control = rig.Host.Control();

        foreach (var caller in new[] { Operator, With() })
        {
            var cancel = async () => await control.CancelAsync(caller, theirs.Id, null, Ct);
            var decide = async () => await control.DecideAsync(caller, theirs.Id, "r", ApprovalOutcome.Approve("x"), Ct);
            var get = async () => await control.GetApprovalRequestAsync(caller, theirs.Id, "r", Ct);
            (await cancel.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunNotFound);
            (await decide.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunNotFound);
            (await get.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunNotFound);
        }

        (await rig.Runs.GetAsync(new Tenancy.TenantId(OtherTenant), theirs.Id, Ct))!.Status.Should().Be(RunStatus.Pending, "nothing was done to it");
    }

    [Fact]
    public async Task A_decision_is_recorded_as_the_callers_whatever_the_outcome_says()
    {
        await using var scene = await SceneAsync(Status.WaitingForApproval);
        var pending = await scene.Rig.Host.Control().GetApprovalRequestAsync(Operator, scene.Handle.Id, scene.RequestId, Ct);

        await scene.Rig.Host.Control().DecideAsync(Operator, scene.Handle.Id, scene.RequestId, ApprovalOutcome.Approve("user:someone-else", "fine"), Ct);
        var result = await scene.Handle.WaitAsync(Ct);

        (pending!.Tool, pending.CallId).Should().Be(("refund_order", "c1"));
        result.Status.Should().Be(RunStatus.Completed);
        var decided = (await result.Events.CollectAsync()).OfType<Prism.Agents.Events.ApprovalDecidedEvent>().Should().ContainSingle().Which;
        decided.DecidedBy.Should().Be("user:ana");
        (await scene.Rig.Journal.ReadAsync(scene.Handle.Tenant, scene.Handle.Id, 0, Ct)).Step!.Calls[0].DecidedBy.Should().Be("user:ana");
    }

    [Fact]
    public async Task A_second_decision_on_the_same_request_is_refused_and_changes_nothing()
    {
        await using var scene = await SceneAsync(Status.WaitingForApproval);
        var control = scene.Rig.Host.Control();
        // The approved call blocks, so that the run is still in flight when the second decision comes: one that ended meanwhile is refused as ended.
        scene.Rig.Refund.Blocks();
        await control.DecideAsync(Operator, scene.Handle.Id, scene.RequestId, ApprovalOutcome.Approve("x"), Ct);
        await WaitUntilAsync(() => scene.Rig.Refund.Calls.Count == 1);

        var again = async () => await control.DecideAsync(Operator, scene.Handle.Id, scene.RequestId, ApprovalOutcome.Reject("x"), Ct);

        // WP-4.7: once the first decision is journalled, a second is refused with a conflict.
        (await again.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunAlreadyAnswered);
        scene.Rig.Refund.Release();
        (await scene.Handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed);
        scene.Rig.Refund.Calls.Should().ContainSingle("the first decision stands");
    }

    [Fact]
    public async Task Proposed_arguments_are_checked_against_the_tools_schema_and_hashed()
    {
        await using var scene = await SceneAsync(Status.WaitingForApproval);
        var control = scene.Rig.Host.Control();

        var hash = await control.ProposeArgumentsAsync(Operator, scene.Handle.Id, scene.RequestId, JsonElement.Parse("""{ "number": "43" }"""), Ct);
        var same = await control.ProposeArgumentsAsync(Operator, scene.Handle.Id, scene.RequestId, JsonElement.Parse("""{"number":"43"}"""), Ct);
        var invalid = async () => await control.ProposeArgumentsAsync(Operator, scene.Handle.Id, scene.RequestId, JsonElement.Parse("""["43"]"""), Ct);

        hash.Should().MatchRegex("^[0-9a-f]{64}$").And.Be(same, "the hash is of the canonical form");
        (await invalid.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ToolArgumentsInvalid);
        scene.Release();
    }

    // The integration pass of 2026-12-24 (third): an answer that broke the pattern of the question's schema was accepted (the checker ignored
    // pattern); it is refused now, and one that meets it is taken.
    [Fact]
    public async Task An_answer_that_breaks_the_pattern_of_the_questions_schema_is_refused_and_one_that_meets_it_is_taken()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall(Tools.RuntimeTools.AskUserName,
                new { question = "Which order?", answer_schema = new { type = "string", pattern = "^ORD-[0-9]+$" } }, "c1"), ScriptedSteps.Answer("Order ORD-42, then.")],
            a => a.AddTool(Tools.RuntimeTools.AskUser()), h => h.Authorizing(), runHost: true);
        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);
        var requestId = (await rig.StatusAsync(handle, RunStatus.WaitingForInput)).Pending[0].RequestId;
        var control = rig.Host.Control();

        var refused = async () => await control.AnswerAsync(Operator, handle.Id, requestId, JsonElement.Parse("\"42\""), Ct);

        var error = (await refused.Should().ThrowAsync<AgentException>()).Which.Error;
        (error.Code, error.Message).Should().Match<(string Code, string Message)>(e => e.Code == AgentErrorCodes.ToolArgumentsInvalid && e.Message.Contains("must match the pattern /^ORD-[0-9]+$/"));
        await control.AnswerAsync(Operator, handle.Id, requestId, JsonElement.Parse("\"ORD-42\""), Ct);
        (await handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed);
    }

    [Fact]
    public async Task Suspending_needs_a_host_that_can()
    {
        var host = NSubstitute.Substitute.For<IRunHost>();
        host.Descriptor.Returns(new RunHostDescriptor("no-suspend", Durable: false, RunHostCapabilities.None));
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.Authorizing().WithServices(s => s.AddSingleton(host)), runHost: true);
        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);

        var suspend = async () => await rig.Host.Control().SuspendAsync(Operator, handle.Id, null, Ct);

        await suspend.Should().ThrowAsync<CapabilityNotSupportedException>();
    }

    [Fact]
    public async Task Cancelling_a_run_its_host_has_lost_ends_its_record()
    {
        var host = NSubstitute.Substitute.For<IRunHost>();
        host.Descriptor.Returns(new RunHostDescriptor("forgetful", Durable: false, RunHostCapabilities.None));
        host.CancelAsync(default, default, default, default).ReturnsForAnyArgs<ValueTask>(_ => throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.RunNotFound)));
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.Authorizing().WithServices(s => s.AddSingleton(host)), runHost: true);
        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);

        await rig.Host.Control().CancelAsync(Operator, handle.Id, "operator", Ct);

        (await rig.RecordAsync(handle)).Should().Match<RunRecord>(r => r.Status == RunStatus.Cancelled && r.EndReason == RunEndReason.Cancelled);
    }

    private static Task Apply(Scene scene, Operation operation, ClaimsPrincipal caller)
    {
        var control = scene.Rig.Host.Control();
        var run = scene.Handle.Id;
        return operation switch
        {
            Operation.Cancel => control.CancelAsync(caller, run, "test", Ct).AsTask(),
            Operation.Suspend => control.SuspendAsync(caller, run, "test", Ct).AsTask(),
            Operation.Resume => control.ResumeAsync(caller, run, "test", Ct).AsTask(),
            Operation.Decide => control.DecideAsync(caller, run, scene.RequestId, ApprovalOutcome.Approve("x"), Ct).AsTask(),
            Operation.Answer => control.AnswerAsync(caller, run, scene.RequestId, JsonElement.Parse("\"yes\""), Ct).AsTask(),
            _ => control.ProposeArgumentsAsync(caller, run, scene.RequestId, JsonElement.Parse("""{ "number": "42" }"""), Ct).AsTask(),
        };
    }

    // A run of the agent "support" brought to a status: running (its tool call blocks), waiting for the approval of refund_order, suspended
    // after its first step, or ended.
    private static async Task<Scene> SceneAsync(Status status)
    {
        var rig = await RigAsync(status switch
        {
            Status.WaitingForApproval => [ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded.")],
            Status.Ended => [ScriptedSteps.Answer("Done.")],
            _ => [Find("42"), ScriptedSteps.Answer("It shipped.")],
        }, a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("group:support-leads")), h => h.Authorizing(), runHost: true);
        if (status is Status.Running or Status.Suspended)
        {
            rig.Find.Blocks();
        }

        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);
        var requestId = $"{handle.Id}/0/c1";
        switch (status)
        {
            case Status.Running:
                await WaitUntilAsync(() => rig.Find.Calls.Count == 1);
                break;
            case Status.WaitingForApproval:
                requestId = (await rig.StatusAsync(handle, RunStatus.WaitingForApproval)).Pending[0].RequestId;
                break;
            case Status.Suspended:
                await WaitUntilAsync(() => rig.Find.Calls.Count == 1);
                await rig.RunHost().SuspendAsync(handle.Tenant, handle.Id, "operator", Ct);
                rig.Find.Release();
                await rig.StatusAsync(handle, RunStatus.Suspended);
                break;
            default:
                await handle.WaitAsync(Ct);
                break;
        }

        return new Scene(rig, handle, requestId, status);
    }

    private sealed class Scene(Runtime.Rig rig, RunHandle handle, string requestId, Status status) : IAsyncDisposable
    {
        public Runtime.Rig Rig { get; } = rig;

        public RunHandle Handle { get; } = handle;

        public string RequestId { get; } = requestId;

        public void Release() => Rig.Find.Release();

        // What an operation that was taken leads to.
        public async Task ThenAsync(Operation operation, string expected)
        {
            Release();
            switch (operation)
            {
                case Operation.Cancel:
                    (await Handle.WaitAsync(Ct)).EndReason.Should().Be(RunEndReason.Cancelled);
                    break;
                case Operation.Suspend when expected == "ok":
                    if (status is Status.WaitingForApproval)
                    {
                        // A suspension takes effect at the next step: the run waits on, and suspends once the decision has let its step end.
                        (await Rig.StateAsync(Handle, _ => true)).Status.Should().Be(RunStatus.WaitingForApproval);
                        await Rig.Host.Control().DecideAsync(Operator, Handle.Id, RequestId, ApprovalOutcome.Approve("x"), Ct);
                    }

                    await Rig.StatusAsync(Handle, RunStatus.Suspended);
                    break;
                case Operation.Resume:
                    (await Handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed);
                    break;
                case Operation.Decide:
                    (await Handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed);
                    Rig.Refund.Calls.Should().ContainSingle();
                    break;
                default:
                    (await Rig.StateAsync(Handle, _ => true)).Status.Should().Be(status is Status.Suspended ? RunStatus.Suspended : RunStatus.WaitingForApproval);
                    break;
            }
        }

        public async ValueTask DisposeAsync()
        {
            Release();
            await Rig.DisposeAsync();
        }
    }
}
