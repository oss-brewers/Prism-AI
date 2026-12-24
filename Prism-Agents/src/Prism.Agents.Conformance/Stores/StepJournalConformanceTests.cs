using AwesomeAssertions;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Xunit;

namespace Prism.Agents.Conformance.Stores;

/// <summary><c>TCK-STORE</c> for <see cref="IStepJournal"/> (design 03, section 6; design 02, section 6): a response and a result are readable once
/// recorded and are kept, the step commit is conditional and reaches each of its three results, two writers on one step leave one commit, and
/// a commit's messages and counters are all present.</summary>
/// <typeparam name="TFixture">The adapter's fixture.</typeparam>
/// <param name="fixture">The fixture.</param>
[Trait("Category", "Conformance")]
public abstract class StepJournalConformanceTests<TFixture>(TFixture fixture) : StoreConformanceTests<TFixture>(fixture)
    where TFixture : IStoreFixture
{
    /// <summary>A response is readable as soon as it is recorded, with its calls, and a second response for the step keeps the first.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_response_is_readable_as_soon_as_it_is_recorded_and_the_first_is_kept()
    {
        var stores = await StoresAsync();
        var run = await CreatedAsync(stores, Tenants.First);
        await stores.Journal.RecordResponseAsync(Tenants.First, run.Id, 0, Response("first"), [Call("c1"), Call("c2", 1, ToolVerdict.Deny)], Ct);
        await stores.Journal.RecordResponseAsync(Tenants.First, run.Id, 0, Response("second"), [Call("c9")], Ct);
        var view = await stores.Journal.ReadAsync(Tenants.First, run.Id, 0, Ct);
        view.Run!.Id.Should().Be(run.Id);
        view.Step!.State.Should().Be(StepState.Responded);
        view.Step.Response.Response.GetProperty("text").GetString().Should().Be("first");
        view.Step.ResponseSha256.Should().HaveLength(64);
        view.Step.Calls.Select(c => (c.CallId, c.State)).Should().Equal(("c1", ToolCallState.Proposed), ("c2", ToolCallState.Denied));
        view.Step.Calls[0].ArgumentsSha256.Should().HaveLength(64);
    }

    /// <summary>A read or a write with another tenant's identifier finds nothing and changes nothing.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_read_with_another_tenants_identifier_finds_nothing()
    {
        var stores = await StoresAsync();
        var run = await CreatedAsync(stores, Tenants.First);
        await stores.Journal.RecordResponseAsync(Tenants.First, run.Id, 0, Response(), [Call("c1")], Ct);
        (await stores.Journal.ReadAsync(Tenants.Second, run.Id, 0, Ct)).Should().Be(new StepJournalView(null, null));
        var write = () => stores.Journal.CommitStepAsync(Tenants.Second, run.Id, 0, Commit(), Ct).AsTask();
        await write.Should().ThrowAsync<InvalidOperationException>();
        (await stores.Journal.ReadAsync(Tenants.First, run.Id, 0, Ct)).Step!.State.Should().Be(StepState.Responded);
    }

    /// <summary>A result that is recorded is returned on every later read; recording it again changes nothing and writes no second audit record.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_recorded_result_is_returned_on_every_later_read()
    {
        var stores = await StoresAsync();
        var run = await CreatedAsync(stores, Tenants.First);
        await stores.Journal.RecordResponseAsync(Tenants.First, run.Id, 0, Response(), [Call("c1")], Ct);
        (await stores.Journal.MarkCallStartedAsync(Tenants.First, run.Id, 0, "c1", Next(), Ct)).Should().Be(1);
        (await stores.Journal.MarkCallStartedAsync(Tenants.First, run.Id, 0, "c1", Next(), Ct)).Should().Be(2, "a restart counts a new attempt");
        await stores.Journal.RecordResultAsync(Tenants.First, run.Id, 0, "c1", Result("shipped"), Audit("c1"), Ct);
        await stores.Journal.RecordResultAsync(Tenants.First, run.Id, 0, "c1", Result("other"), Audit("c1"), Ct);
        for (var i = 0; i < 2; i++)
        {
            var call = (await stores.Journal.ReadAsync(Tenants.First, run.Id, 0, Ct)).Step!.Calls.Single();
            (call.State, call.Attempts, call.Result!.Value.GetString()).Should().Be((ToolCallState.Completed, 2, "shipped"));
        }

        (await stores.Audit.ReadAsync(Tenants.First, AuditRange.All, Ct).ToListAsync(Ct)).Should().ContainSingle().Which.TargetId.Should().Be("c1");
    }

    /// <summary>A decision is recorded once; a rejected call does not run, and the step commits with it.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Decisions_are_recorded_and_a_rejected_call_does_not_run()
    {
        var stores = await StoresAsync();
        var run = await CreatedAsync(stores, Tenants.First);
        await stores.Journal.RecordResponseAsync(Tenants.First, run.Id, 0, Response(), [Call("a", 0, ToolVerdict.Approval), Call("b", 1, ToolVerdict.Approval)], Ct);
        var early = () => stores.Journal.MarkCallStartedAsync(Tenants.First, run.Id, 0, "a", Next(), Ct).AsTask();
        await early.Should().ThrowAsync<InvalidOperationException>("a call that waits for a decision does not run");
        await stores.Journal.RecordDecisionsAsync(Tenants.First, run.Id, 0,
            [new ToolCallDecision { CallId = "a", Decision = ToolDecisionKind.Approved, DecidedBy = "user:ana", At = Next() },
             new ToolCallDecision { CallId = "b", Decision = ToolDecisionKind.Rejected, DecidedBy = "user:ana", At = Next() }], Ct);
        await stores.Journal.RecordDecisionsAsync(Tenants.First, run.Id, 0, [new ToolCallDecision { CallId = "b", Decision = ToolDecisionKind.Approved, At = Next() }], Ct);
        var rejected = () => stores.Journal.MarkCallStartedAsync(Tenants.First, run.Id, 0, "b", Next(), Ct).AsTask();
        await rejected.Should().ThrowAsync<InvalidOperationException>();
        await stores.Journal.RecordResultAsync(Tenants.First, run.Id, 0, "a", Result(), Audit("a"), Ct);
        var calls = (await stores.Journal.ReadAsync(Tenants.First, run.Id, 0, Ct)).Step!.Calls;
        calls.Select(c => (c.CallId, c.State, c.Decision)).Should().Equal(("a", ToolCallState.Completed, ToolDecisionKind.Approved), ("b", ToolCallState.Rejected, ToolDecisionKind.Rejected));
        (await stores.Journal.CommitStepAsync(Tenants.First, run.Id, 0, Commit(), Ct)).Should().Be(StepCommitResult.Committed);
    }

    /// <summary>The arguments that screening changed are kept beside the model's (WP-2.2; design 02, section 4.5); an approval without an edit
    /// keeps them, and an approver's edit replaces them and is marked as an approver's (design 08, section 4.2).</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task The_arguments_screening_changed_are_kept_beside_the_models()
    {
        var stores = await StoresAsync();
        var run = await CreatedAsync(stores, Tenants.First);
        var changed = System.Text.Json.JsonElement.Parse("""{"amount":100}""");
        var edited = System.Text.Json.JsonElement.Parse("""{"amount":50}""");
        await stores.Journal.RecordResponseAsync(Tenants.First, run.Id, 0, Response(),
            [Call("a") with { EffectiveArguments = changed }, Call("b", 1, ToolVerdict.Approval) with { EffectiveArguments = changed }, Call("c", 2, ToolVerdict.Approval) with { EffectiveArguments = changed }], Ct);
        await stores.Journal.RecordDecisionsAsync(Tenants.First, run.Id, 0,
            [new ToolCallDecision { CallId = "b", Decision = ToolDecisionKind.Approved, DecidedBy = "user:ana", At = Next() },
             new ToolCallDecision { CallId = "c", Decision = ToolDecisionKind.Approved, DecidedBy = "user:ana", EffectiveArguments = edited, At = Next() }], Ct);
        var calls = (await stores.Journal.ReadAsync(Tenants.First, run.Id, 0, Ct)).Step!.Calls;
        calls.Select(c => c.EffectiveArguments!.Value.GetProperty("amount").GetInt32()).Should().Equal(100, 100, 50);
        calls.Should().OnlyContain(c => c.Arguments.GetProperty("number").GetString() == "ORD-1042", "the model's arguments are kept");
        calls.Select(c => c.ArgumentsEditedByApprover).Should().Equal([false, false, true], "only an approver's edit is marked as one (design 08, section 4.2)");
        await stores.Journal.RecordDecisionsAsync(Tenants.First, run.Id, 0,
            [new ToolCallDecision { CallId = "b", Decision = ToolDecisionKind.Approved, DecidedBy = "user:bo", EffectiveArguments = edited, At = Next() }], Ct);
        (await stores.Journal.ReadAsync(Tenants.First, run.Id, 0, Ct)).Step!.Calls.Single(c => c.CallId == "b").ArgumentsEditedByApprover.Should()
            .BeFalse("a call keeps its first decision, and that decision's mark");
    }

    /// <summary>The terms of an approval are kept with the call that waits, and the comment of a decision with the decision (WP-4.6, WP-4.11):
    /// a second response keeps the first's terms, and a second decision the first's comment.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task The_terms_of_an_approval_and_the_comment_of_a_decision_are_kept()
    {
        var stores = await StoresAsync();
        var run = await CreatedAsync(stores, Tenants.First);
        var terms = new Prism.Agents.Approvals.ApprovalTerms
        {
            Subject = "tool:refund_order",
            Rule = "agent:0",
            Approvers = new Prism.Agents.Approvals.ApproverRules
            {
                Assignees = ["group:support-leads", "user:ana"],
                RequiredApprovers = 2,
                ExpiresAfter = TimeSpan.FromHours(4),
                OnExpiry = Prism.Agents.Approvals.ApprovalExpiryAction.EndRun,
                EscalationAssignees = ["group:managers"],
                AllowEdit = true,
                SeparateFromRequester = true,
            },
            ExpiresAt = Next(),
            Reason = "Refunds need two leads.",
        };
        await stores.Journal.RecordResponseAsync(Tenants.First, run.Id, 0, Response(),
            [Call("a"), Call("b", 1, ToolVerdict.Approval) with { Approval = terms }, Call("c", 2, ToolVerdict.Approval) with { Approval = terms with { Rule = "deployment:0" } }], Ct);
        await stores.Journal.RecordResponseAsync(Tenants.First, run.Id, 0, Response("second"), [Call("b", 0, ToolVerdict.Approval) with { Approval = terms with { Rule = "other" } }], Ct);
        var at = Next();
        await stores.Journal.RecordDecisionsAsync(Tenants.First, run.Id, 0,
            [new ToolCallDecision { CallId = "b", Decision = ToolDecisionKind.Rejected, DecidedBy = "user:ana", Reason = "Not this customer.", At = at },
             new ToolCallDecision { CallId = "c", Decision = ToolDecisionKind.Approved, DecidedBy = "user:bo", At = at }], Ct);
        await stores.Journal.RecordDecisionsAsync(Tenants.First, run.Id, 0,
            [new ToolCallDecision { CallId = "b", Decision = ToolDecisionKind.Approved, DecidedBy = "user:cy", Reason = "Fine.", At = Next() }], Ct);
        var calls = (await stores.Journal.ReadAsync(Tenants.First, run.Id, 0, Ct)).Step!.Calls;
        calls.Single(c => c.CallId == "a").Approval.Should().BeNull();
        calls.Single(c => c.CallId == "b").Approval.Should().Be(terms);
        calls.Single(c => c.CallId == "c").Approval!.Rule.Should().Be("deployment:0");
        (calls.Single(c => c.CallId == "b").DecidedBy, calls.Single(c => c.CallId == "b").DecisionReason).Should().Be(("user:ana", "Not this customer."));
        calls.Single(c => c.CallId == "c").DecisionReason.Should().BeNull();
    }

    /// <summary>An approver's proposed arguments are kept with a call that waits, with their hash, the latest replacing an earlier one; a call
    /// that does not wait keeps none, and the decision clears them (WP-4.7). A question to the user is kept as a call that waits for its
    /// answer, which becomes its result (WP-4.10).</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Proposed_arguments_are_kept_until_the_decision_and_a_question_waits_for_its_answer()
    {
        var stores = await StoresAsync();
        var run = await CreatedAsync(stores, Tenants.First);
        await stores.Journal.RecordResponseAsync(Tenants.First, run.Id, 0, Response(), [Call("a"), Call("b", 1, ToolVerdict.Approval), Call("q", 2, ToolVerdict.Input)], Ct);
        var first = System.Text.Json.JsonElement.Parse("""{"amount":40}""");
        var second = System.Text.Json.JsonElement.Parse("""{"amount":30}""");
        const string FirstSha = "1111111111111111111111111111111111111111111111111111111111111111";
        const string SecondSha = "2222222222222222222222222222222222222222222222222222222222222222";

        (await stores.Journal.RecordProposedArgumentsAsync(Tenants.First, run.Id, 0, "b", first, FirstSha, Ct)).Should().BeTrue();
        (await stores.Journal.RecordProposedArgumentsAsync(Tenants.First, run.Id, 0, "b", second, SecondSha, Ct)).Should().BeTrue();
        (await stores.Journal.RecordProposedArgumentsAsync(Tenants.First, run.Id, 0, "a", first, FirstSha, Ct)).Should().BeFalse("a call that does not wait keeps no proposal");
        (await stores.Journal.RecordProposedArgumentsAsync(Tenants.Second, run.Id, 0, "b", first, FirstSha, Ct)).Should().BeFalse("another tenant's run is not found");
        var calls = (await stores.Journal.ReadAsync(Tenants.First, run.Id, 0, Ct)).Step!.Calls;
        var waiting = calls.Single(c => c.CallId == "b");
        (waiting.ProposedArguments!.Value.GetProperty("amount").GetInt32(), waiting.ProposedArgumentsSha256).Should().Be((30, SecondSha));
        calls.Single(c => c.CallId == "q").Verdict.Should().Be(ToolVerdict.Input);
        calls.Single(c => c.CallId == "q").State.Should().Be(ToolCallState.Proposed);

        await stores.Journal.RecordDecisionsAsync(Tenants.First, run.Id, 0,
            [new ToolCallDecision { CallId = "b", Decision = ToolDecisionKind.Approved, DecidedBy = "user:ana", EffectiveArguments = second, At = Next() }], Ct);
        await stores.Journal.RecordResultAsync(Tenants.First, run.Id, 0, "q", Result("blue"), Audit("q"), Ct);
        (await stores.Journal.RecordProposedArgumentsAsync(Tenants.First, run.Id, 0, "b", first, FirstSha, Ct)).Should().BeFalse("a decided call keeps no proposal");
        calls = (await stores.Journal.ReadAsync(Tenants.First, run.Id, 0, Ct)).Step!.Calls;
        (calls.Single(c => c.CallId == "b").ProposedArguments, calls.Single(c => c.CallId == "b").ProposedArgumentsSha256).Should().Be((null, null));
        calls.Single(c => c.CallId == "b").EffectiveArguments!.Value.GetProperty("amount").GetInt32().Should().Be(30);
        calls.Single(c => c.CallId == "q").State.Should().Be(ToolCallState.Completed, "the answer is the question's result");
    }

    /// <summary>The step commit is conditional, and each of its three results is reached; a repeat changes nothing.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task The_step_commit_is_conditional_and_reaches_each_of_its_three_results()
    {
        var stores = await StoresAsync();
        var run = await CreatedAsync(stores, Tenants.First);
        await stores.Journal.RecordResponseAsync(Tenants.First, run.Id, 0, Response(), [], Ct);
        var messages = new[] { Message("assistant", "Your order shipped.", Next(), run.Id, step: 0) };
        (await stores.Journal.CommitStepAsync(Tenants.First, run.Id, 0, Commit("segment-1", messages), Ct)).Should().Be(StepCommitResult.Committed);
        (await stores.Journal.CommitStepAsync(Tenants.First, run.Id, 0, Commit("segment-1", messages), Ct)).Should().Be(StepCommitResult.AlreadyCommitted);
        (await stores.Journal.CommitStepAsync(Tenants.First, run.Id, 0, Commit("segment-2", messages), Ct)).Should().Be(StepCommitResult.Superseded);
        var read = await stores.Runs.GetAsync(Tenants.First, run.Id, Ct);
        (read!.NextStep, read.StepCount, read.InputTokens).Should().Be((1, 1, 100L), "a repeated commit changes nothing");
        (await stores.Sessions.GetAsync(Tenants.First, run.Session, Ct))!.NextSeq.Should().Be(2, "the input and the step's one message");
    }

    /// <summary>Two writers on one step: one commits, and the other is superseded.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Two_writers_on_one_step_leave_one_commit()
    {
        var stores = await StoresAsync();
        var run = await CreatedAsync(stores, Tenants.First);
        await stores.Journal.RecordResponseAsync(Tenants.First, run.Id, 0, Response(), [], Ct);
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            Task.Run(async () => await stores.Journal.CommitStepAsync(Tenants.First, run.Id, 0, Commit($"segment-{i}", [Message("assistant", $"answer {i}", Next(), run.Id, 0)]), Ct), Ct)));
        results.Count(r => r == StepCommitResult.Committed).Should().Be(1);
        results.Count(r => r == StepCommitResult.Superseded).Should().Be(7);
        (await stores.Sessions.ReadMessagesAsync(Tenants.First, run.Session, MessageRange.All, Ct).ToListAsync(Ct)).Should().HaveCount(2, "the input and the one commit's message");
    }

    /// <summary>A committed step's messages, counters and end are all present.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_committed_steps_messages_counters_and_end_are_all_present()
    {
        var stores = await StoresAsync();
        var run = await CreatedAsync(stores, Tenants.First);
        await stores.Journal.RecordResponseAsync(Tenants.First, run.Id, 0, Response(), [Call("c1")], Ct);
        await stores.Journal.RecordResultAsync(Tenants.First, run.Id, 0, "c1", Result(), Audit("c1"), Ct);
        (await stores.Journal.CommitStepAsync(Tenants.First, run.Id, 0, Commit(messages: [Message("assistant", "calling", Next(), run.Id, 0, 0), Message("tool", "shipped", Next(), run.Id, 0, 1)]), Ct))
            .Should().Be(StepCommitResult.Committed);
        await stores.Journal.RecordResponseAsync(Tenants.First, run.Id, 1, Response("done"), [], Ct);
        var end = new RunEnd { Reason = RunEndReason.Completed, Status = RunStatus.Completed, Output = "Your order shipped." };
        (await stores.Journal.CommitStepAsync(Tenants.First, run.Id, 1, Commit(messages: [Message("assistant", "Your order shipped.", Next(), run.Id, 1)], end: end), Ct))
            .Should().Be(StepCommitResult.Committed);
        var read = await stores.Runs.GetAsync(Tenants.First, run.Id, Ct);
        (read!.NextStep, read.StepCount, read.InputTokens, read.OutputTokens, read.Cost, read.Currency, read.ActiveTime).Should()
            .Be((2, 2, 200L, 40L, 0.02m, "USD", TimeSpan.FromSeconds(4)));
        (read.Status, read.EndReason, read.Output, read.FinishedAt.HasValue).Should().Be((RunStatus.Completed, RunEndReason.Completed, "Your order shipped.", true));
        var messages = await stores.Sessions.ReadMessagesAsync(Tenants.First, run.Session, MessageRange.All, Ct).ToListAsync(Ct);
        messages.Select(m => (m.Seq, m.Role, m.Step)).Should().Equal((0L, "user", null), (1L, "assistant", 0), (2L, "tool", 0), (3L, "assistant", 1));
        (await stores.Journal.ReadAsync(Tenants.First, run.Id, 0, Ct)).Step!.State.Should().Be(StepState.Committed);
    }

    /// <summary>A write out of sequence is refused: a response for a later step, a commit before the response, a commit while a call has no
    /// outcome, and any write after the run has ended.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_write_out_of_sequence_is_refused()
    {
        var stores = await StoresAsync();
        var run = await CreatedAsync(stores, Tenants.First);
        var ahead = () => stores.Journal.RecordResponseAsync(Tenants.First, run.Id, 1, Response(), [], Ct).AsTask();
        await ahead.Should().ThrowAsync<InvalidOperationException>();
        var unresponded = () => stores.Journal.CommitStepAsync(Tenants.First, run.Id, 0, Commit(), Ct).AsTask();
        await unresponded.Should().ThrowAsync<InvalidOperationException>();
        await stores.Journal.RecordResponseAsync(Tenants.First, run.Id, 0, Response(), [Call("c1")], Ct);
        var unsettled = () => stores.Journal.CommitStepAsync(Tenants.First, run.Id, 0, Commit(), Ct).AsTask();
        await unsettled.Should().ThrowAsync<InvalidOperationException>();
        await stores.Journal.RecordResultAsync(Tenants.First, run.Id, 0, "c1", Result(), Audit("c1"), Ct);
        await stores.Journal.CommitStepAsync(Tenants.First, run.Id, 0, Commit(end: new RunEnd { Reason = RunEndReason.Completed, Status = RunStatus.Completed }), Ct);
        var ended = () => stores.Journal.RecordResponseAsync(Tenants.First, run.Id, 1, Response(), [], Ct).AsTask();
        await ended.Should().ThrowAsync<InvalidOperationException>();
    }

    /// <summary>The agent that holds the conversation is written by a commit with the version it is pinned to, both kept by a commit that names
    /// no agent, and replaced together by one that names another (STA-16).</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task The_active_agent_and_its_pinned_version_are_written_together_and_kept_until_the_next_handoff()
    {
        var stores = await StoresAsync();
        var run = await CreatedAsync(stores, Tenants.First);
        await stores.Journal.RecordResponseAsync(Tenants.First, run.Id, 0, Response(), [], Ct);
        await stores.Journal.CommitStepAsync(Tenants.First, run.Id, 0, Commit() with { ActiveAgent = "billing", ActiveAgentVersion = "2.0.0" }, Ct);
        var pinned = await stores.Runs.GetAsync(Tenants.First, run.Id, Ct);
        (pinned!.ActiveAgent, pinned.ActiveAgentVersion).Should().Be(("billing", "2.0.0"));

        await stores.Journal.RecordResponseAsync(Tenants.First, run.Id, 1, Response(), [], Ct);
        await stores.Journal.CommitStepAsync(Tenants.First, run.Id, 1, Commit() with { ActiveAgentVersion = "9.9.9" }, Ct);
        var kept = await stores.Runs.GetAsync(Tenants.First, run.Id, Ct);
        (kept!.ActiveAgent, kept.ActiveAgentVersion).Should().Be(("billing", "2.0.0"), "a version without an agent changes nothing");

        await stores.Journal.RecordResponseAsync(Tenants.First, run.Id, 2, Response(), [], Ct);
        await stores.Journal.CommitStepAsync(Tenants.First, run.Id, 2, Commit() with { ActiveAgent = "support" }, Ct);
        var moved = await stores.Runs.GetAsync(Tenants.First, run.Id, Ct);
        (moved!.ActiveAgent, moved.ActiveAgentVersion).Should().Be(("support", (string?)null), "the version goes with the agent it was pinned for");
    }
}
