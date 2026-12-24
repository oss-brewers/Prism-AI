using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Contexts;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Runtime;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Contexts;

/// <summary>WP-5.3: context providers and their journal (design 07, sections 1 and 4; CTX-1, SEC-3). Any framework provider works unchanged: what
/// it supplies reaches the model as delimited data after the history, is journalled per step, and is read back rather than asked again.</summary>
[Trait("Category", "Component")]
public sealed class ContextProviderTests
{
    [Fact]
    public async Task A_providers_context_reaches_the_model_as_a_delimited_block_after_the_history()
    {
        var notes = new NoteProvider("Refunds take 30 days.");
        await using var rig = await RigAsync([ScriptedSteps.Answer("It takes 30 days.")], a => a.AddContextProvider(notes, new ContextProviderOptions { Key = "policies" }));
        var cursor = await rig.StartAsync("How long does a refund take?");

        await rig.RunAsync(cursor);

        var request = rig.Model.Requests.Should().ContainSingle().Subject;
        request.Messages.Select(m => m.Role).Should().Equal(ChatRole.User, ChatRole.User);
        request.Messages[0].Text.Should().Be("How long does a refund take?");
        request.Messages[1].Text.Should().Be("<context source=\"policies\">\nRefunds take 30 days.\n</context>");
        notes.Seen.Single().Select(m => m.Text).Should().Equal(["How long does a refund take?"], "the provider is asked with the run's input");
        (await rig.HistoryAsync(cursor)).Should().NotContain(m => m.Text.Contains("<context", StringComparison.Ordinal), "context is never history");
    }

    [Fact]
    public async Task What_a_provider_supplied_is_journalled_per_step_and_named_in_the_request_manifest()
    {
        var notes = new NoteProvider("Order 42 is a gift.");
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("It shipped.")],
            a => a.AddContextProvider(notes, new ContextProviderOptions { Key = "crm", Cadence = ContextCadence.Step }));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        var items = await rig.Host.Services.GetRequiredService<IContextItemStore>().ReadAsync(cursor.Tenant, cursor.Run, Ct);
        items.Select(i => (i.Step, i.ProviderKey, i.Cadence)).Should().Equal((0, "crm", ContextCadence.Step), (1, "crm", ContextCadence.Step));
        items[0].Content.GetProperty("text").GetString().Should().Contain("Order 42 is a gift.");
        var manifest = (await rig.StepAsync(cursor, 0))!.Response.RequestManifest!.Value;
        var noted = manifest.GetProperty("context")[0];
        (noted.GetProperty("key").GetString(), noted.GetProperty("step").GetInt32(), noted.GetProperty("sha256").GetString()).Should().Be(("crm", 0, items[0].ContentSha256));
        notes.Provided.Should().Be(2, "a provider of cadence Step is asked before every model call");
    }

    [Fact]
    public async Task A_provider_asked_once_per_run_is_read_back_by_later_steps_and_not_asked_again()
    {
        var notes = new NoteProvider("Order 42 is a gift.");
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("It shipped.")],
            a => a.AddContextProvider(notes, ContextCadence.Run));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        notes.Provided.Should().Be(1);
        rig.Model.Requests.Should().HaveCount(2).And.OnlyContain(r => r.Messages.Any(m => m.Text.Contains("Order 42 is a gift.", StringComparison.Ordinal)),
            "the model sees the same context at every step of the run");
        (await rig.Host.Services.GetRequiredService<IContextItemStore>().ReadAsync(cursor.Tenant, cursor.Run, Ct)).Should().ContainSingle().Which.Step.Should().Be(0);
    }

    [Fact]
    public async Task A_replayed_step_does_not_ask_the_provider_again_and_sends_the_same_context()
    {
        var notes = new NoteProvider("Order 42 is a gift.");
        await using var rig = await RigAsync([ScriptedSteps.Answer("It shipped.")], a => a.AddContextProvider(notes, ContextCadence.Step));
        var cursor = await rig.StartAsync();
        var journal = new RecordingJournal(rig.Journal) { CrashBefore = "T5" };

        var crash = () => rig.Stepper(journal).AdvanceAsync(cursor, new TestSegment(), Ct).AsTask();
        await crash.Should().ThrowAsync<SimulatedCrashException>();
        var outcomes = await rig.RunAsync(cursor);

        outcomes.Should().ContainSingle().Which.Should().BeOfType<StepOutcome.Finished>();
        notes.Provided.Should().Be(1, "the replay read the item the first segment recorded");
        rig.ModelCalls.Should().Be(1, "the replay answered the step from the journal");
    }

    [Fact]
    public async Task A_contribution_beyond_the_providers_allowance_is_cut_with_a_marker()
    {
        var notes = new NoteProvider(string.Join(' ', Enumerable.Repeat("policy", 400)));
        await using var rig = await RigAsync([ScriptedSteps.Answer("Noted.")], a => a.AddContextProvider(notes, new ContextProviderOptions { Key = "big", MaxTokens = 50 }));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        var block = rig.Model.Requests.Single().Messages[^1].Text;
        block.Should().StartWith("<context source=\"big\">").And.EndWith("</context>").And.Contain("[truncated: this context was cut to its allowance of 50 tokens]");
        ContextBlock.Estimate(block).Should().BeLessThan(80);
        var item = (await rig.Host.Services.GetRequiredService<IContextItemStore>().ReadAsync(cursor.Tenant, cursor.Run, Ct)).Single();
        item.Content.GetProperty("truncated").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task A_provider_that_fails_ends_the_run_with_KnowledgeUnavailable_under_FailRun()
    {
        var notes = new NoteProvider("unused") { Failure = new InvalidOperationException("The index is down.") };
        await using var rig = await RigAsync([ScriptedSteps.Answer("never")], a => a.AddContextProvider(notes, new ContextProviderOptions { Key = "index" }));
        var cursor = await rig.StartAsync();

        var outcome = (await rig.RunAsync(cursor)).Should().ContainSingle().Which.Should().BeOfType<StepOutcome.Finished>().Subject;

        (outcome.Completion.Status, outcome.Completion.Reason, outcome.Completion.Error!.Code).Should().Be((RunStatus.Failed, RunEndReason.KnowledgeUnavailable, AgentErrorCodes.KnowledgeUnavailable));
        outcome.Completion.Error.Metadata!["provider"].Should().Be("index");
        rig.ModelCalls.Should().Be(0);
    }

    [Fact]
    public async Task A_provider_that_fails_under_Continue_leaves_the_run_going_without_its_context()
    {
        var notes = new NoteProvider("unused") { Failure = new InvalidOperationException("The index is down.") };
        await using var rig = await RigAsync([ScriptedSteps.Answer("Without the index: it shipped.")],
            a => a.AddContextProvider(notes, new ContextProviderOptions { Key = "index", OnFailure = ContextProviderFailure.Continue }));
        var cursor = await rig.StartAsync();

        var outcome = (await rig.RunAsync(cursor)).Should().ContainSingle().Which.Should().BeOfType<StepOutcome.Finished>().Subject;

        outcome.Completion.Status.Should().Be(RunStatus.Completed);
        rig.Model.Requests.Single().Messages.Should().ContainSingle("only the input reaches the model");
        var noted = (await rig.StepAsync(cursor, 0))!.Response.RequestManifest!.Value.GetProperty("context")[0];
        noted.GetProperty("failure").GetString().Should().Contain("InvalidOperationException", "the manifest says the provider failed");
    }

    [Fact]
    public async Task A_provider_that_takes_longer_than_its_time_limit_is_a_failure()
    {
        var notes = new NoteProvider("unused") { Hangs = true };
        await using var rig = await RigAsync([ScriptedSteps.Answer("never")],
            a => a.AddContextProvider(notes, new ContextProviderOptions { Key = "slow", Timeout = TimeSpan.FromSeconds(3) }));
        var cursor = await rig.StartAsync();

        var advance = rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct).AsTask();
        await notes.Asked.Task.WaitAsync(TimeSpan.FromSeconds(20), Ct);
        rig.Host.Time.Advance(TimeSpan.FromSeconds(3));
        var outcome = (await advance.WaitAsync(TimeSpan.FromSeconds(20), Ct)).Should().BeOfType<StepOutcome.Finished>().Subject;

        (outcome.Completion.Reason, outcome.Completion.Error!.Message).Should().Match<(RunEndReason, string)>(c => c.Item1 == RunEndReason.KnowledgeUnavailable && c.Item2.Contains("time limit"));
        rig.ModelCalls.Should().Be(0);
    }

    [Fact]
    public async Task A_provider_is_told_what_the_run_said_once_when_the_run_has_ended()
    {
        var notes = new NoteProvider("Order 42 is a gift.");
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("It shipped.")],
            a => a.AddContextProvider(notes, ContextCadence.Step));
        var cursor = await rig.StartAsync("Where is my order 42?");

        await rig.RunAsync(cursor);

        notes.Stored.Should().Be(1, "the storing side is called once, when the run has ended, and never per model call");
        var (request, response) = notes.Told.Single();
        request.Select(m => m.Text).Should().Equal("Where is my order 42?");
        response.Select(m => m.Role).Should().Equal(ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant);
        response[^1].Text.Should().Be("It shipped.");
    }

    [Fact]
    public async Task A_providers_state_is_kept_in_the_session_from_step_to_step()
    {
        var counting = new CountingProvider();
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("It shipped.")],
            a => a.AddContextProvider(counting, ContextCadence.Step));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        rig.Model.Requests.Select(r => r.Messages[^1].Text).Should().Equal(
            "<context source=\"CountingProvider\">\nasked 1 times\n</context>", "<context source=\"CountingProvider\">\nasked 2 times\n</context>");
        (await rig.Host.Services.GetRequiredService<ISessionStore>().GetAsync(cursor.Tenant, (await rig.RecordAsync(cursor)).Session, Ct))!.State.Should().NotBeNull();
    }

    [Fact]
    public async Task Two_providers_of_one_type_have_keys_of_their_own()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("Noted.")],
            a => a.AddContextProvider(new NoteProvider("one")).AddContextProvider(new NoteProvider("two", stateKey: "second")));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        (await rig.Host.Services.GetRequiredService<IContextItemStore>().ReadAsync(cursor.Tenant, cursor.Run, Ct)).Select(i => i.ProviderKey)
            .Should().BeEquivalentTo("NoteProvider", "NoteProvider#2");
        rig.Model.Requests.Single().Messages.Skip(1).Select(m => m.Text).Should().Equal(
            "<context source=\"NoteProvider\">\none\n</context>", "<context source=\"NoteProvider#2\">\ntwo\n</context>");
    }

    [Fact]
    public void Two_providers_that_keep_their_state_under_one_key_are_refused_when_the_agent_is_built()
    {
        var build = () => Definition.Agents.Support().AddContextProvider(new NoteProvider("one")).AddContextProvider(new NoteProvider("two")).Build();

        var error = build.Should().Throw<AgentConfigurationException>().Which.Errors.Should().ContainSingle().Subject;
        (error.Setting, error.Message).Should().Be(("Context.Providers[1]", "The context providers 0 and 1 keep their state under the same key 'NoteProvider'."));
    }

    [Fact]
    public void A_provider_with_a_time_limit_or_allowance_that_is_not_positive_is_refused_when_the_agent_is_built()
    {
        var build = () => Definition.Agents.Support()
            .AddContextProvider(new NoteProvider("one"), new ContextProviderOptions { Key = "a", Timeout = TimeSpan.Zero, MaxTokens = 0 })
            .AddContextProvider(new NoteProvider("two", stateKey: "b"), new ContextProviderOptions { Key = "a" })
            .Build();

        build.Should().Throw<AgentConfigurationException>().Which.Errors.Select(e => e.Setting)
            .Should().BeEquivalentTo("Context.Providers[0].Timeout", "Context.Providers[0].MaxTokens", "Context.Providers[1].Key");
    }
}
