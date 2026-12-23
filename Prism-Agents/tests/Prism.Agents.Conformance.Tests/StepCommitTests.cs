using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Storage.InMemory;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Conformance.Tests;

/// <summary>WP-1.3: the writes T0 to T5 of a step (design 02, section 6): every sequence the journal accepts, each it refuses, and a commit after
/// a commit that changes nothing.</summary>
[Trait("Category", "Unit")]
public sealed class StepCommitTests
{
    private static readonly TenantId Tenant = new("tenant-a");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero));
    private readonly InMemoryStores _stores;
    private readonly RunId _run = new("run-1");

    public StepCommitTests() => _stores = new InMemoryStores(_time);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> AcceptedSequences() =>
    [
        "T0 T1none T5",
        "T0 T1 T4 T5",
        "T0 T1 T3 T4 T5",
        "T0 T1 T3 T3 T4 T5",
        "T0 T1 T1 T4 T4 T5 T5",
        "T0 T1deny T5",
        "T0 T1approval T2approve T3 T4 T5",
        "T0 T1approval T2reject T5",
        "T0 T1approval T2reject T2approve T5",
        "T0 T1 T4 T5end",
    ];

    public static TheoryData<string> RefusedSequences() =>
    [
        "T1",
        "T0 T1ahead",
        "T0 T2approve",
        "T0 T1 T2approve",
        "T0 T3",
        "T0 T1 T3unknown",
        "T0 T1deny T3",
        "T0 T1approval T3",
        "T0 T1 T4 T3",
        "T0 T1approval T2reject T4",
        "T0 T5",
        "T0 T1 T5",
        "T0 T1 T3 T5",
        "T0 T1 T4 T5ahead",
        "T0 T1 T4 T5 T3",
        "T0 T1approval T2approve T3 T4 T5 T2approve",
        "T0 T1 T4 T5end T1next",
    ];

    [Theory]
    [MemberData(nameof(AcceptedSequences))]
    public async Task The_journal_accepts_the_sequence(string sequence)
    {
        foreach (var write in sequence.Split(' '))
        {
            await ApplyAsync(write);
        }

        var view = await _stores.Journal.ReadAsync(Tenant, _run, 0, Ct);
        view.Step!.State.Should().Be(StepState.Committed);
        view.Run!.NextStep.Should().Be(1);
    }

    [Theory]
    [MemberData(nameof(RefusedSequences))]
    public async Task The_journal_refuses_the_last_write_of_the_sequence(string sequence)
    {
        var writes = sequence.Split(' ');
        foreach (var write in writes[..^1])
        {
            await ApplyAsync(write);
        }

        var before = await _stores.Journal.ReadAsync(Tenant, _run, 0, Ct);
        var last = () => ApplyAsync(writes[^1]);
        await last.Should().ThrowAsync<InvalidOperationException>();
        (await _stores.Journal.ReadAsync(Tenant, _run, 0, Ct)).Should().BeEquivalentTo(before, "a refused write changes nothing");
    }

    [Fact]
    public async Task A_commit_after_a_commit_is_AlreadyCommitted_and_changes_nothing()
    {
        await ApplyAsync("T0");
        await ApplyAsync("T1");
        await ApplyAsync("T4");
        (await CommitAsync()).Should().Be(StepCommitResult.Committed);
        var run = await _stores.Runs.GetAsync(Tenant, _run, Ct);
        var messages = await _stores.Sessions.ReadMessagesAsync(Tenant, run!.Session, MessageRange.All, Ct).ToListAsync(Ct);
        (await CommitAsync()).Should().Be(StepCommitResult.AlreadyCommitted);
        (await CommitAsync(writer: "another")).Should().Be(StepCommitResult.Superseded);
        (await _stores.Runs.GetAsync(Tenant, _run, Ct)).Should().BeEquivalentTo(run);
        (await _stores.Sessions.ReadMessagesAsync(Tenant, run.Session, MessageRange.All, Ct).ToListAsync(Ct)).Should().BeEquivalentTo(messages);
        (await _stores.Audit.ReadAsync(Tenant, AuditRange.All, Ct).ToListAsync(Ct)).Should().ContainSingle("the result's audit record is written once");
    }

    private async Task ApplyAsync(string write)
    {
        var at = _time.GetUtcNow();
        _time.Advance(TimeSpan.FromSeconds(1));
        switch (write)
        {
            case "T0":
                await _stores.Runs.CreateAsync(Tenant, new NewRun
                {
                    Id = _run,
                    Session = new SessionId("session-1"),
                    SessionDefaults = new NewSession { EntryAgent = "support", CreatedAt = at },
                    AgentName = "support",
                    AgentVersion = "1",
                    ConfigHash = "c0ffee",
                    Limits = RunLimits.Default,
                    CreatedAt = at,
                }, Ct);
                break;
            case "T1none":
                await _stores.Journal.RecordResponseAsync(Tenant, _run, 0, new ModelResponseRecord
                {
                    AgentName = "support",
                    Response = JsonSerializer.SerializeToElement("done"),
                    StartedAt = at,
                    RespondedAt = at,
                }, [], Ct);
                break;
            case "T1" or "T1deny" or "T1approval" or "T1ahead" or "T1next":
                var verdict = write switch { "T1deny" => ToolVerdict.Deny, "T1approval" => ToolVerdict.Approval, _ => ToolVerdict.Allow };
                var step = write switch { "T1ahead" => 2, "T1next" => 1, _ => 0 };
                await _stores.Journal.RecordResponseAsync(Tenant, _run, step, new ModelResponseRecord
                {
                    AgentName = "support",
                    Response = JsonSerializer.SerializeToElement("calling"),
                    StartedAt = at,
                    RespondedAt = at,
                }, [new ToolCallRecord { CallId = "c1", Tool = "find_order", Arguments = JsonSerializer.SerializeToElement(new { number = 1 }), Verdict = verdict }], Ct);
                break;
            case "T2approve" or "T2reject":
                await _stores.Journal.RecordDecisionsAsync(Tenant, _run, 0,
                    [new ToolCallDecision { CallId = "c1", Decision = write == "T2approve" ? ToolDecisionKind.Approved : ToolDecisionKind.Rejected, At = at }], Ct);
                break;
            case "T3" or "T3unknown":
                await _stores.Journal.MarkCallStartedAsync(Tenant, _run, 0, write == "T3" ? "c1" : "c9", at, Ct);
                break;
            case "T4":
                await _stores.Journal.RecordResultAsync(Tenant, _run, 0, "c1", new ToolResultRecord { Succeeded = true, Result = JsonSerializer.SerializeToElement("ok"), CompletedAt = at },
                    new AuditRecordDraft { ActorKind = "agent", ActorId = "support", Action = "tool.call", TargetKind = "tool", TargetId = "c1", Outcome = "succeeded", At = at }, Ct);
                break;
            case "T5":
                await CommitAsync();
                break;
            case "T5ahead":
                await CommitAsync(step: 1);
                break;
            case "T5end":
                await CommitAsync(end: new RunEnd { Reason = RunEndReason.Completed, Status = RunStatus.Completed, Output = "done" });
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(write), write, "Not a write of the journal.");
        }
    }

    private async Task<StepCommitResult> CommitAsync(string writer = "segment-1", int step = 0, RunEnd? end = null) =>
        await _stores.Journal.CommitStepAsync(Tenant, _run, step, new StepCommit
        {
            Writer = writer,
            Messages = [NewMessage.From(new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.Assistant, "done"), _time.GetUtcNow(), _run, 0)],
            End = end,
            CommittedAt = _time.GetUtcNow(),
        }, Ct);
}
