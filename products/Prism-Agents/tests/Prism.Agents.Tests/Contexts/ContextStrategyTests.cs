using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Contexts;
using Prism.Agents.Hosting;
using Prism.Agents.Models;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Runtime;
using Prism.Gateway;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Contexts;

/// <summary>WP-5.2: context strategies (design 07, section 3; MEM-2, MEM-3). A long session is kept within the model's window by the agent's
/// strategy, applied to the history alone; a strategy that breaks the history is replaced by the window of whole turns; what changed is in the
/// step's request manifest.</summary>
[Trait("Category", "Component")]
public sealed class ContextStrategyTests
{
    // The scripted models keep 4,096 tokens for the output: 2,000 are left for the request.
    private const int Window = 6_096;

    public static TheoryData<string> Strategies => ["drop_oldest", "automatic", "summarize", "default"];

    [Theory]
    [MemberData(nameof(Strategies))]
    public async Task Each_strategy_keeps_a_long_history_within_the_window(string strategy)
    {
        await using var rig = await TinyRigAsync(a =>
        {
            switch (strategy)
            {
                case "drop_oldest":
                    a.WithContextStrategy(ContextStrategies.DropOldest(2));
                    break;
                case "automatic":
                    a.WithContextStrategy(ContextStrategies.Automatic());
                    break;
                case "summarize":
                    a.WithContextStrategy(ContextStrategies.Summarize(ModelRef.Parse("scripted/summarizer"), 2));
                    break;
            }
        });
        var cursor = await LongSessionAsync(rig, turns: 60, latest: "What about order 99?");

        var outcome = (await rig.RunAsync(cursor)).Should().ContainSingle().Which.Should().BeOfType<StepOutcome.Finished>().Subject;

        outcome.Completion.Status.Should().Be(RunStatus.Completed, $"the strategy {strategy} brought the request within the window ({outcome.Completion.Error?.Message})");
        var request = rig.Host.Model("tiny").Requests.Should().ContainSingle().Subject;
        request.Messages.Count.Should().BeLessThan(121);
        request.Messages.Last(m => m.Role == ChatRole.User).Text.Should().Be("What about order 99?");
        (await rig.HistoryAsync(cursor)).Should().HaveCount(122, "the stored history is never rewritten");
    }

    [Fact]
    public async Task A_session_of_a_thousand_turns_stays_within_the_window_and_no_call_is_sent_without_its_result()
    {
        await using var rig = await TinyRigAsync(_ => { });
        var cursor = await LongSessionAsync(rig, turns: 1_000, latest: "What about order 99?", withTools: true);

        var outcome = (await rig.RunAsync(cursor)).Should().ContainSingle().Which.Should().BeOfType<StepOutcome.Finished>().Subject;

        outcome.Completion.Status.Should().Be(RunStatus.Completed, $"the default strategy kept the request within the window ({outcome.Completion.Error?.Message})");
        var sent = rig.Host.Model("tiny").Requests.Single().Messages;
        var calls = sent.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Select(c => c.CallId).ToList();
        sent.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Select(r => r.CallId).Should().BeEquivalentTo(calls, "exit criterion 1 of phase 5");
        sent[^1].Text.Should().Be("What about order 99?");
        (await rig.HistoryAsync(cursor)).Should().HaveCount(3_002, "the stored history is never rewritten");
    }

    // WP-9.5, G-8: Prism-RAG's 200-turn session checks every request against the window, not only the last. Here a session grows run by run,
    // half of its turns with a tool call, and every request the model receives is counted with the gateway's own counter for the model.
    [Fact]
    public async Task Every_request_of_a_session_that_grows_turn_by_turn_stays_within_the_window()
    {
        const int Turns = 80;
        await using var rig = await RigAsync([], a => a.UseModel("scripted/tiny"), h => h.WithModels(p =>
        {
            var tiny = p.AddChatModel("tiny", contextWindow: Window);
            for (var i = 0; i < Turns; i++)
            {
                if (i % 2 == 0)
                {
                    tiny.Enqueue(ScriptedSteps.ToolCall("find_order", new Dictionary<string, object?> { ["number"] = i }, $"t{i}"));
                }

                tiny.Enqueue(ScriptedSteps.Answer($"Answer {i} {Filler}"));
            }
        }));
        var sessions = rig.Host.Services.GetRequiredService<ISessionStore>();
        var tenant = (await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask("probe")] }, Ct)).Tenant;
        var session = SessionId.New(rig.Host.Time);
        await sessions.GetOrCreateAsync(tenant, session, new NewSession { EntryAgent = "support", CreatedAt = rig.Host.Time.GetUtcNow() }, Ct);

        for (var i = 0; i < Turns; i++)
        {
            var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Session = session, Input = [Ask($"Question {i} about order {i} {Filler}")] }, Ct);
            var outcome = (await rig.RunAsync(RunCursor.Start(handle.Tenant, handle.Id)))[^1].Should().BeOfType<StepOutcome.Finished>().Subject;
            outcome.Completion.Status.Should().Be(RunStatus.Completed, $"turn {i} was kept within the window ({outcome.Completion.Error?.Message})");
        }

        var catalogue = rig.Host.Services.GetRequiredService<IModelCatalogue>();
        var model = (await catalogue.ResolveAsync(tenant.Value, ModelRef.Parse("scripted/tiny"), [], Ct)).Models.Single();
        var counter = catalogue.GetTokenCounter(model);
        var usable = Window - (model.MaxOutputTokens ?? 0);
        var requests = rig.Host.Model("tiny").Requests;
        requests.Should().HaveCount(Turns + (Turns / 2), "every turn answered, and every other turn called a tool first");
        for (var r = 0; r < requests.Count; r++)
        {
            var sent = requests[r].Messages;
            counter.Count([.. sent], requests[r].Options).Should().BeLessThanOrEqualTo(usable, $"request {r} fits the usable window");
            var calls = sent.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Select(c => c.CallId).ToList();
            sent.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Select(c => c.CallId).Should().BeEquivalentTo(calls, $"request {r} sends no call without its result");
        }

        requests[^1].Messages.Should().HaveCountLessThan(Turns * 2, "the strategy dropped earlier turns once the session outgrew the window");
    }

    [Fact]
    public async Task None_leaves_a_long_history_to_the_guard()
    {
        await using var rig = await TinyRigAsync(a => a.WithContextStrategy(ContextStrategies.None));
        var cursor = await LongSessionAsync(rig, turns: 60, latest: "What about order 99?");

        var outcome = (await rig.RunAsync(cursor)).Should().ContainSingle().Which.Should().BeOfType<StepOutcome.Finished>().Subject;

        (outcome.Completion.Reason, outcome.Completion.Error!.Code).Should().Be((RunEndReason.ModelFailed, AgentErrorCodes.ContextWindowExceeded));
        rig.Host.Model("tiny").Calls.Should().Be(0, "the request was refused before the call");
    }

    [Fact]
    public async Task Summarisation_calls_its_own_model_with_its_own_feature_under_the_runs_budget()
    {
        await using var rig = await TinyRigAsync(a => a.WithContextStrategy(ContextStrategies.Summarize(ModelRef.Parse("scripted/summarizer"), 2)));
        var cursor = await LongSessionAsync(rig, turns: 60, latest: "What about order 99?");

        await rig.RunAsync(cursor);

        var summary = rig.Gateway.Requests.Where(r => r.Use.Feature == RunModelContext.SummaryFeature).Should().ContainSingle().Subject;
        (summary.Target.ToString(), summary.Use.Tags.RunId, summary.Use.Tags.Agent).Should().Be(("scripted/summarizer", cursor.Run.ToString(), "support"));
        rig.Gateway.Requests.Where(r => r.Use.Feature == RunModelContext.RunFeature).Should().ContainSingle().Which.Target.ToString().Should().Be("scripted/tiny");
        rig.Host.Model("tiny").Requests.Single().Messages.Should().Contain(m => m.Text.Contains("Summary of the earlier turns.", StringComparison.Ordinal));
        var record = await rig.RecordAsync(cursor);
        record.InputTokens.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task A_hosts_own_reducer_is_used()
    {
        var reducer = new KeepLast(3);
        await using var rig = await TinyRigAsync(a => a.WithContextStrategy(reducer));
        var cursor = await LongSessionAsync(rig, turns: 60, latest: "What about order 99?");

        await rig.RunAsync(cursor);

        reducer.Calls.Should().Be(1);
        rig.Host.Model("tiny").Requests.Single().Messages.Select(m => m.Text).Should().Equal("Question 59 about order 59 " + Filler, "Answer 59 " + Filler, "What about order 99?");
    }

    [Fact]
    public async Task A_strategy_is_not_applied_to_a_history_that_fits()
    {
        var reducer = new KeepLast(1);
        await using var rig = await TinyRigAsync(a => a.WithContextStrategy(reducer));
        var cursor = await LongSessionAsync(rig, turns: 2, latest: "What about order 99?");

        await rig.RunAsync(cursor);

        reducer.Calls.Should().Be(0, "the strategy runs only above 80% of the usable window");
        rig.Host.Model("tiny").Requests.Single().Messages.Should().HaveCount(5);
    }

    [Fact]
    public async Task The_request_manifest_records_what_the_strategy_changed()
    {
        await using var rig = await TinyRigAsync(a => a.WithContextStrategy(ContextStrategies.DropOldest(2)));
        var cursor = await LongSessionAsync(rig, turns: 60, latest: "What about order 99?");

        await rig.RunAsync(cursor);

        var history = (await rig.StepAsync(cursor, 0))!.Response.RequestManifest!.Value.GetProperty("history");
        (history.GetProperty("strategy").GetString(), history.GetProperty("messages").GetInt32()).Should().Be(("drop_oldest(2)", 121));
        history.GetProperty("removed").GetInt32().Should().BeGreaterThan(100);
        history.GetProperty("to_seq").GetInt64().Should().Be(120, "the latest message is the session's last");
        history.GetProperty("from_seq").GetInt64().Should().BeGreaterThan(100);
    }

    [Fact]
    public async Task A_strategy_that_breaks_a_call_from_its_result_is_replaced_by_the_window_of_whole_turns()
    {
        await using var rig = await TinyRigAsync(a => a.WithContextStrategy(new DropToolResults()));
        var cursor = await LongSessionAsync(rig, turns: 60, latest: "What about order 99?", withTools: true);

        var outcome = (await rig.RunAsync(cursor)).Should().ContainSingle().Which.Should().BeOfType<StepOutcome.Finished>().Subject;

        outcome.Completion.Status.Should().Be(RunStatus.Completed, $"a faulty strategy degrades to a safe one; it does not break the run ({outcome.Completion.Error?.Message})");
        var sent = rig.Host.Model("tiny").Requests.Single().Messages;
        ContextIntegrityChecker.Check(sent, sent).Should().BeEmpty();
        var calls = sent.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Select(c => c.CallId).ToList();
        sent.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Select(r => r.CallId).Should().BeEquivalentTo(calls, "no call is sent without its result");
        var history = (await rig.StepAsync(cursor, 0))!.Response.RequestManifest!.Value.GetProperty("history");
        history.GetProperty("rejected").GetBoolean().Should().BeTrue();
        history.GetProperty("violations")[0].GetString().Should().Contain("is kept and its result is not");
    }

    private const string Filler = "with enough words in it to take room in the window of a small model, as a long conversation does";

    private static Task<Rig> TinyRigAsync(Action<Prism.Agents.Definition.AgentBuilder> agent) =>
        RigAsync([], a =>
        {
            a.UseModel("scripted/tiny");
            agent(a);
        }, h => h.WithModels(p =>
        {
            p.AddChatModel("tiny", contextWindow: Window).Enqueue(ScriptedSteps.Answer("Order 99 is on its way."));
            p.AddChatModel("summarizer").Enqueue(new ScriptedResponse { Text = "Summary of the earlier turns.", Repeat = true });
        }));

    // A session of many turns, then a run that continues it with the latest question.
    private static async Task<RunCursor> LongSessionAsync(Rig rig, int turns, string latest, bool withTools = false)
    {
        var sessions = rig.Host.Services.GetRequiredService<ISessionStore>();
        var tenant = (await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask("probe")] }, Ct)).Tenant;
        var session = SessionId.New(rig.Host.Time);
        await sessions.GetOrCreateAsync(tenant, session, new NewSession { EntryAgent = "support", CreatedAt = rig.Host.Time.GetUtcNow() }, Ct);
        var messages = new List<NewMessage>();
        for (var i = 0; i < turns; i++)
        {
            messages.Add(NewMessage.From(new ChatMessage(ChatRole.User, $"Question {i} about order {i} {Filler}"), rig.Host.Time.GetUtcNow(), ordinal: messages.Count));
            if (withTools)
            {
                messages.Add(NewMessage.From(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent($"c{i}", "find_order", new Dictionary<string, object?> { ["number"] = i })]),
                    rig.Host.Time.GetUtcNow(), ordinal: messages.Count));
                messages.Add(NewMessage.From(new ChatMessage(ChatRole.Tool, [new FunctionResultContent($"c{i}", $"order {i}: shipped")]), rig.Host.Time.GetUtcNow(), ordinal: messages.Count));
            }
            else
            {
                messages.Add(NewMessage.From(new ChatMessage(ChatRole.Assistant, $"Answer {i} {Filler}"), rig.Host.Time.GetUtcNow(), ordinal: messages.Count));
            }
        }

        (await sessions.AppendAsync(tenant, session, 0, messages, Ct)).Appended.Should().BeTrue();
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Session = session, Input = [Ask(latest)] }, Ct);
        return RunCursor.Start(handle.Tenant, handle.Id);
    }

    private sealed class KeepLast(int count) : IChatReducer
    {
        public int Calls { get; private set; }

        public Task<IEnumerable<ChatMessage>> ReduceAsync(IEnumerable<ChatMessage> messages, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(messages.TakeLast(count));
        }
    }

    // A strategy that drops every tool result and keeps the last forty messages: it breaks calls from their results.
    private sealed class DropToolResults : IChatReducer
    {
        public Task<IEnumerable<ChatMessage>> ReduceAsync(IEnumerable<ChatMessage> messages, CancellationToken cancellationToken) =>
            Task.FromResult(messages.Where(m => m.Role != ChatRole.Tool).TakeLast(40));
    }
}
