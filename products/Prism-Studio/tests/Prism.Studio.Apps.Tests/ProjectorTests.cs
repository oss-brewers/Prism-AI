using System.Text.Json;
using Prism.Studio.Apps.Projection;
using Prism.Studio.Planes;

namespace Prism.Studio.Apps.Tests;

/// <summary>Runs of Prism-Agents as their events: one table for each kind of run.</summary>
internal static class Runs
{
    private static readonly RunId Run = new("run_1");
    // Tables() is synchronous and test classes run in parallel: each thread numbers its own tables.
    [ThreadStatic]
    private static long _sequence;

    private static ComponentEvent E(string type, object payload) =>
        new(++_sequence, type, DateTimeOffset.UnixEpoch, JsonSerializer.SerializeToElement(payload)) { Run = Run };

    private static ComponentEvent Delta(string text, string type = "content.delta") =>
        new(null, type, DateTimeOffset.UnixEpoch, JsonSerializer.SerializeToElement(new { text })) { Run = Run };

    private static ComponentEvent Started() => E("run.started", new { agent = "support--triage", agentVersion = "v1", session = "ses_1" });

    private static ComponentEvent Completed() =>
        E("run.completed", new { status = "completed", reason = "completed", usage = new { inputTokens = 10, outputTokens = 5 }, cost = 0.01m, currency = "USD" });

    public static IReadOnlyDictionary<string, ComponentEvent[]> Tables()
    {
        _sequence = 0;
        var plain = new[]
        {
            Started(), E("step.started", new { agent = "support--triage", step = 1 }), Delta("Your "), Delta("order shipped."),
            E("model.completed", new { model = "m", usage = new { inputTokens = 10 } }), E("step.completed", new { agent = "support--triage", step = 1 }), Completed(),
        };
        _sequence = 0;
        var tools = new[]
        {
            Started(), E("step.started", new { agent = "support--triage", step = 1 }), E("tool.started", new { callId = "c1", tool = "lookup_order", risk = "readOnly" }),
            E("tool.completed", new { callId = "c1", tool = "lookup_order", outcome = "succeeded", duration = "00:00:00.2500000" }),
            E("step.completed", new { agent = "support--triage", step = 1 }), E("step.started", new { agent = "support--triage", step = 2 }), Delta("Done."),
            E("step.completed", new { agent = "support--triage", step = 2 }), Completed(),
        };
        _sequence = 0;
        var approval = new[]
        {
            Started(), E("approval.requested", new { requestId = "r1", callId = "c1", tool = "cancel_order", approvers = new[] { "group:ops" }, expiresAt = "2026-12-26T00:00:00Z" }),
            E("approval.escalated", new { requestId = "r1", escalatedTo = new[] { "group:leads" } }), E("run.suspended", new { status = "waitingForApproval", reason = "awaiting approval" }),
            E("approval.decided", new { requestId = "r1", decision = "approved", decidedBy = "user:ana" }), E("run.resumed", new { reason = "decided" }), Completed(),
        };
        _sequence = 0;
        var question = new[]
        {
            Started(), E("input.requested", new { requestId = "q1", question = "Which order?" }), E("input.received", new { requestId = "q1", answeredBy = "user:ana" }),
            E("guardrail.verdict", new { guardrail = "pii.mask@1", stage = "input", verdict = "change", reason = "masked email" }), Completed(),
        };
        _sequence = 0;
        var delegation = new[]
        {
            Started(), E("delegation.started", new { callId = "c1", childRun = "run_2", childAgent = "support--billing" }),
            E("delegation.completed", new { callId = "c1", childRun = "run_2", childAgent = "support--billing", status = "completed", reason = "completed" }),
            E("handoff", new { from = "support--triage", to = "support--desk", callId = "c2" }), E("events.dropped", new { firstDropped = 4, lastDropped = 6 }), Completed(),
        };
        _sequence = 0;
        var failure = new[] { Started(), E("run.failed", new { status = "failed", reason = "error", error = new { code = "model.unavailable", message = "down", retryable = true } }) };
        _sequence = 0;
        var cancellation = new[] { Started(), Delta("Partial"), E("run.cancelled", new { status = "cancelled", reason = "cancelled" }) };
        return new Dictionary<string, ComponentEvent[]>
        {
            ["plain"] = plain,
            ["tools"] = tools,
            ["approval"] = approval,
            ["question"] = question,
            ["delegation"] = delegation,
            ["failure"] = failure,
            ["cancellation"] = cancellation,
        };
    }

    public static async IAsyncEnumerable<ComponentEvent> Stream(IEnumerable<ComponentEvent> events)
    {
        foreach (var item in events)
        {
            await Task.Yield();
            yield return item;
        }
    }

    public static async Task<List<StudioEvent>> ProjectAsync(IEnumerable<ComponentEvent> events, ProjectionContext? context = null)
    {
        var all = new List<StudioEvent>();
        await foreach (var e in new AgentsEventProjector().Project(Stream(events), context ?? new ProjectionContext
        {
            Outcome = _ => ValueTask.FromResult<RunOutcome?>(new RunOutcome("Your order shipped.", null, 0.01m)),
        }, CancellationToken.None))
        {
            all.Add(e);
        }

        return all;
    }
}

/// <summary>T3.3: each kind of run gives the Studio events of L07, section 4.1.</summary>
public sealed class AgentsProjectorTests
{
    private static async Task<string[]> TypesAsync(string table) => [.. (await Runs.ProjectAsync(Runs.Tables()[table])).Select(e => e.Type)];

    [Fact]
    public async Task A_plain_answer_streams_its_deltas_and_ends_with_usage_its_message_and_its_completion()
    {
        var events = await Runs.ProjectAsync(Runs.Tables()["plain"]);
        events.Select(e => e.Type).Should().Equal("run.started", "node.started", "content.delta", "content.delta", "node.completed", "usage", "message.completed", "run.completed");
        events[0].Id.Should().Be("1.0");
        events[0].Data.GetProperty("version").GetString().Should().Be("v1");
        events[2].IsTransient.Should().BeTrue();
        events[2].Data.GetProperty("text").GetString().Should().Be("Your ");
        events[1].Data.GetProperty("nodeId").GetString().Should().Be("support--triage");
        events.Skip(5).Select(e => e.Id).Should().Equal(["5.0", "5.1", "5.2"], "deltas take no sequence");
        events[5].Data.GetProperty("cost").GetDecimal().Should().Be(0.01m);
        events[5].Data.GetProperty("usage").GetProperty("inputTokens").GetInt32().Should().Be(10);
        events[6].Data.GetProperty("text").GetString().Should().Be("Your order shipped.");
    }

    [Fact]
    public async Task Tool_calls_approvals_questions_and_orchestration_have_their_events()
    {
        (await TypesAsync("tools")).Should().Equal("run.started", "node.started", "tool.started", "tool.completed", "node.completed", "node.started", "content.delta",
            "node.completed", "usage", "message.completed", "run.completed");
        var tool = (await Runs.ProjectAsync(Runs.Tables()["tools"]))[3];
        tool.Data.GetProperty("durationMs").GetInt64().Should().Be(250);
        tool.Data.GetProperty("status").GetString().Should().Be("succeeded");

        var approval = await Runs.ProjectAsync(Runs.Tables()["approval"]);
        approval.Select(e => e.Type).Should().Equal("run.started", "approval.requested", "approval.requested", "run.suspended", "approval.decided", "run.resumed", "usage",
            "message.completed", "run.completed");
        approval[1].Data.GetProperty("assignees")[0].GetString().Should().Be("group:ops");
        approval[2].Data.GetProperty("escalated").GetBoolean().Should().BeTrue();
        approval[4].Data.GetProperty("decision").GetString().Should().Be("approved");

        var question = await Runs.ProjectAsync(Runs.Tables()["question"]);
        question.Select(e => e.Type).Should().Equal("run.started", "input.requested", "input.received", "guardrail.verdict", "usage", "message.completed", "run.completed");
        question[1].Data.GetProperty("question").GetString().Should().Be("Which order?");

        (await TypesAsync("delegation")).Should().Equal("run.started", "agent.delegated", "agent.returned", "agent.handoff", "events.dropped", "usage", "message.completed", "run.completed");
    }

    [Fact]
    public async Task A_failure_and_a_cancellation_end_with_their_code()
    {
        var failure = await Runs.ProjectAsync(Runs.Tables()["failure"]);
        failure.Select(e => e.Type).Should().Equal("run.started", "run.failed");
        failure[1].Data.GetProperty("code").GetString().Should().Be("model.unavailable");
        failure[1].Data.GetProperty("retryable").GetBoolean().Should().BeTrue();
        var cancelled = await Runs.ProjectAsync(Runs.Tables()["cancellation"]);
        cancelled.Select(e => e.Type).Should().Equal("run.started", "content.delta", "run.cancelled");
        cancelled[2].Data.GetProperty("code").GetString().Should().Be("run.cancelled");
    }

    [Fact]
    public async Task Without_an_outcome_the_message_is_the_text_streamed_and_an_unknown_event_is_not_shown()
    {
        var events = await Runs.ProjectAsync(Runs.Tables()["plain"].Append(new ComponentEvent(99, "something.new", DateTimeOffset.UnixEpoch, JsonElement.Parse("{}"))),
            new ProjectionContext());
        events.Single(e => e.Type == "message.completed").Data.GetProperty("text").GetString().Should().Be("Your order shipped.");
        events.Should().NotContain(e => e.Type == "something.new");
    }
}

/// <summary>T3.3: for every cut point of each table, the events after a reconnection continue exactly; a reconnection in mid-answer begins with
/// the text so far.</summary>
public sealed class ProjectorResumeTests
{
    public static TheoryData<string> Tables() => [.. Runs.Tables().Keys];

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task Every_cut_point_continues_exactly(string table)
    {
        var events = Runs.Tables()[table];
        var full = (await Runs.ProjectAsync(events)).Where(e => !e.IsTransient).ToList();
        full.Select(e => e.Id).Should().OnlyHaveUniqueItems();
        for (var cut = 0; cut < full.Count; cut++)
        {
            var resumed = (await Runs.ProjectAsync(events, new ProjectionContext
            {
                LastEventId = full[cut].Id,
                Outcome = _ => ValueTask.FromResult<RunOutcome?>(new RunOutcome("Your order shipped.", null, 0.01m)),
            })).Where(e => !e.IsTransient).ToList();
            resumed.Select(e => e.Id).Should().Equal(full.Skip(cut + 1).Select(e => e.Id), $"after {full[cut].Id} of {table}");
            resumed.Select(e => e.Type).Should().Equal(full.Skip(cut + 1).Select(e => e.Type));
        }
    }

    [Fact]
    public async Task A_reconnection_in_mid_answer_gets_the_text_so_far_first()
    {
        ComponentEvent E(long? sequence, string type, object payload) => new(sequence, type, DateTimeOffset.UnixEpoch, JsonSerializer.SerializeToElement(payload));
        ComponentEvent[] events =
        [
            E(1, "run.started", new { agentVersion = "v1" }), E(2, "step.started", new { agent = "a", step = 1 }), E(null, "content.delta", new { text = "Let me check. " }),
            E(3, "tool.started", new { callId = "c1", tool = "lookup" }), E(null, "content.delta", new { text = "Found it." }),
            E(4, "tool.completed", new { callId = "c1", tool = "lookup", outcome = "succeeded" }), E(5, "step.completed", new { agent = "a", step = 1 }),
        ];
        var resumed = await Runs.ProjectAsync(events, new ProjectionContext { LastEventId = "3.0" });
        resumed.Select(e => (e.Type, e.IsTransient)).Should().Equal(("message.snapshot", true), ("content.delta", true), ("tool.completed", false), ("node.completed", false));
        resumed[0].Data.GetProperty("text").GetString().Should().Be("Let me check. ");
        (await Runs.ProjectAsync(events, new ProjectionContext { LastEventId = "4.0" })).First().Type.Should().Be("message.snapshot");
        (await Runs.ProjectAsync(events, new ProjectionContext { LastEventId = "5.0" })).Should().BeEmpty("a step that has ended needs no snapshot");
    }

    [Fact]
    public async Task An_identifier_that_is_not_one_reads_from_the_start() =>
        (await Runs.ProjectAsync(Runs.Tables()["failure"], new ProjectionContext { LastEventId = "nonsense" })).Should().HaveCount(2);
}

/// <summary>T3.3: a caller who may read the run but not its content sees no delta, text, question or reason.</summary>
public sealed class ProjectorContentTests
{
    [Fact]
    public async Task Without_the_content_permission_nothing_of_the_content_is_emitted()
    {
        var context = new ProjectionContext { CanReadContent = false, Outcome = _ => ValueTask.FromResult<RunOutcome?>(new RunOutcome("Secret answer.", JsonElement.Parse("{}"), null)) };
        var plain = await Runs.ProjectAsync(Runs.Tables()["plain"], context);
        plain.Should().NotContain(e => e.Type == "content.delta" || e.Type == "reasoning.delta" || e.Type == "message.snapshot");
        var message = plain.Single(e => e.Type == "message.completed");
        message.Data.TryGetProperty("text", out _).Should().BeFalse();
        message.Data.TryGetProperty("structured", out _).Should().BeFalse();
        var question = await Runs.ProjectAsync(Runs.Tables()["question"], context);
        question.Single(e => e.Type == "input.requested").Data.TryGetProperty("question", out _).Should().BeFalse();
        question.Single(e => e.Type == "guardrail.verdict").Data.TryGetProperty("reason", out _).Should().BeFalse();
        var failure = await Runs.ProjectAsync(Runs.Tables()["failure"], context);
        failure[1].Data.TryGetProperty("message", out _).Should().BeFalse();
        (await Runs.ProjectAsync(Runs.Tables()["approval"], context)).Single(e => e.Type == "run.suspended").Data.TryGetProperty("reason", out _).Should().BeFalse();
    }
}
