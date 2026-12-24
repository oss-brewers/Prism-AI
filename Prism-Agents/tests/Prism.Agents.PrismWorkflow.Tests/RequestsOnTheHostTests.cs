using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Approvals;
using Prism.Agents.Audit;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Workflows.Abstractions;
using ApprovalDecision = Prism.Agents.Hosting.ApprovalDecision;

namespace Prism.Agents.PrismWorkflow.Tests;

/// <summary>A stepper whose first advance of a run waits for the requests given, and whose next completes it, recording the answers.</summary>
internal sealed class RequestStepper(params PendingRequest[] requests) : IRunStepper
{
    public ConcurrentQueue<IReadOnlyList<RequestAnswer>> Answers { get; } = new();

    public async ValueTask<StepOutcome> AdvanceAsync(RunCursor cursor, IRunSegment segment, CancellationToken ct)
    {
        Answers.Enqueue([.. segment.Answers]);
        if (segment.Answers.Count == 0)
        {
            return new StepOutcome.Wait(cursor, requests);
        }

        await segment.EmitAsync(new RunEndedEvent { Run = cursor.Run, RootRun = cursor.Run, Agent = "scripted", At = DateTimeOffset.UtcNow, Status = RunStatus.Completed, Reason = RunEndReason.Completed, Usage = UsageTotals.None }, ct);
        return new StepOutcome.Finished(new RunCompletion { Status = RunStatus.Completed, Reason = RunEndReason.Completed });
    }
}

/// <summary>WP-4.1 and WP-4.3: a step's approvals under their terms, and a question to the user, on this host.</summary>
[Trait("Category", "Component")]
public sealed class RequestsOnTheHostTests
{
    private static PendingRequest Approval(string id, params string[] assignees) => new(id, PendingRequestKind.Approval)
    {
        Step = 0,
        CallId = id,
        Tool = "refund",
        Approval = new ApprovalTerms
        {
            Subject = "tool:refund",
            Rule = "refunds",
            Approvers = new ApproverRules { Assignees = assignees, AllowEdit = true, EscalationAssignees = [] },
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
            Reason = "Refunds need a person.",
        },
    };

    private static async Task<(WorkflowHostProcess Process, RunId Run)> StartAsync(WorkflowHostRig rig, IRunStepper stepper, RecordingAuditWriter? audit = null)
    {
        var process = await rig.StartAsync("a", o =>
        {
            PrismWorkflowRunHostFixture.Configure(o, stepper, null);
            if (audit is not null)
            {
                o.Services += s => s.AddSingleton<IAuditWriter>(audit);
            }
        });
        var run = new RunId(Guid.NewGuid().ToString("N"));
        await Admission.CreateAsync(process.Services.GetRequiredService<IRunStore>(), Runs.Tenant, run, "scripted", "1", Runs.Ct, new UserId("requester"));
        await process.Host.StartAsync(new RunHostStartRequest(run, Runs.Tenant, "scripted", "1", "requester", RunStartMode.Interactive, null), Runs.Ct);
        return (process, run);
    }

    [Fact]
    public async Task An_approval_under_its_terms_is_decided_only_by_its_assignee_and_the_decision_is_audited()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new RequestStepper(Approval("run/0/c1", "alice"), Approval("run/0/c2", "group:leads"));
        var recorded = new RecordingAuditWriter();
        var (process, run) = await StartAsync(rig, stepper, recorded);

        var parked = await Runs.StateAsync(process.Host, run, s => s.Status == RunStatus.WaitingForApproval);
        parked.Pending.Select(p => p.RequestId).Should().Equal("run/0/c1", "run/0/c2");
        parked.Pending[0].Approval!.Approvers.Assignees.Should().Equal("alice");
        parked.Pending[0].Approval!.Reason.Should().Be("Refunds need a person.");
        var refused = async () => await process.Host.AnswerAsync(Runs.Tenant, run, Runs.Approve("run/0/c1", "bob"), Runs.Ct);
        (await refused.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ApprovalDecisionRefused);
        var unknown = async () => await process.Host.AnswerAsync(Runs.Tenant, run, Runs.Approve("run/0/c9"), Runs.Ct);
        (await unknown.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunNotWaiting);

        await process.Host.AnswerAsync(Runs.Tenant, run, Runs.Approve("run/0/c1", "alice"), Runs.Ct);
        await process.Host.AnswerAsync(Runs.Tenant, run, new RequestAnswer("run/0/c2", Hosting.ApprovalOutcome.Reject("carol", "too much"), null, "carol", DateTimeOffset.UtcNow)
        {
            DeciderGroups = ["leads"],
        }, Runs.Ct);

        (await Runs.EndedAsync(process.Host, run)).Status.Should().Be(RunStatus.Completed);
        var answers = stepper.Answers.Last();
        answers.Select(a => (a.RequestId, a.Approval!.Decision, a.AnsweredBy)).Should().Equal(("run/0/c1", ApprovalDecision.Approved, "alice"), ("run/0/c2", ApprovalDecision.Rejected, "carol"));
        answers[1].Approval!.Reason.Should().Be("too much");
        var events = (await Runs.EventsAsync(process.Host, run)).Select(e => e.Event).ToList();
        events.OfType<ApprovalRequestedEvent>().Select(e => (e.RequestId, e.Tool)).Should().Equal(("run/0/c1", "refund"), ("run/0/c2", "refund"));
        events.OfType<ApprovalDecidedEvent>().Select(e => (e.RequestId, e.Decision, e.DecidedBy)).Should().Equal(("run/0/c1", ApprovalDecision.Approved, "alice"), ("run/0/c2", ApprovalDecision.Rejected, "carol"));
        var audit = recorded.Drafts.ToList();
        audit.Select(a => (a.Action, a.Outcome)).Should().Contain([(AuditActions.ApprovalDecisionRefused, AuditOutcomes.Denied), (AuditActions.ApprovalDecision, AuditOutcomes.Succeeded), (AuditActions.ApprovalDecision, AuditOutcomes.Denied)]);
        audit.Where(a => a.Action == AuditActions.ApprovalDecision).Should().OnlyContain(a => a.Run == run);
    }

    [Fact]
    public async Task A_question_parks_the_run_until_its_user_answers_and_the_answer_reaches_the_step()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new RequestStepper(new PendingRequest("run/0/ask", PendingRequestKind.Input) { Step = 0 });
        var (process, run) = await StartAsync(rig, stepper);

        var parked = await Runs.StateAsync(process.Host, run, s => s.Status == RunStatus.WaitingForInput);
        parked.Pending.Should().ContainSingle().Which.Kind.Should().Be(PendingRequestKind.Input);
        var wrong = async () => await process.Host.AnswerAsync(Runs.Tenant, run, new RequestAnswer("run/0/other", null, JsonElement.Parse("\"no\""), "requester", DateTimeOffset.UtcNow), Runs.Ct);
        (await wrong.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunNotWaiting);

        await process.Host.AnswerAsync(Runs.Tenant, run, new RequestAnswer("run/0/ask", null, JsonElement.Parse("\"blue\""), "requester", DateTimeOffset.UtcNow), Runs.Ct);

        (await Runs.EndedAsync(process.Host, run)).Status.Should().Be(RunStatus.Completed);
        var answer = stepper.Answers.Last().Should().ContainSingle().Subject;
        answer.Input!.Value.GetString().Should().Be("blue");
        answer.AnsweredBy.Should().Be("requester");
        var events = (await Runs.EventsAsync(process.Host, run)).Select(e => e.Event).ToList();
        events.OfType<InputRequestedEvent>().Should().ContainSingle().Which.RequestId.Should().Be("run/0/ask");
        events.OfType<InputReceivedEvent>().Should().ContainSingle().Which.RequestId.Should().Be("run/0/ask");
        await process.Host.AnswerAsync(Runs.Tenant, run, new RequestAnswer("run/0/ask", null, JsonElement.Parse("\"red\""), "requester", DateTimeOffset.UtcNow), Runs.Ct);
    }
}

/// <summary>An audit writer that keeps what it is given.</summary>
internal sealed class RecordingAuditWriter : IAuditWriter
{
    public ConcurrentQueue<AuditRecordDraft> Drafts { get; } = new();

    public ValueTask<AuditRecord> WriteAsync(Tenancy.TenantId tenant, AuditRecordDraft record, CancellationToken ct)
    {
        Drafts.Enqueue(record);
        return ValueTask.FromResult<AuditRecord>(null!);
    }
}
