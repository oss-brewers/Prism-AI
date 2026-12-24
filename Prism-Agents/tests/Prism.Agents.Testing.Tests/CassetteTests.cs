using Microsoft.Extensions.AI;
using Prism.Agents.Definition;
using Prism.Agents.Events;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Tools;
using Prism.Gateway;
using Prism.Gateway.Testing;

namespace Prism.Agents.Testing.Tests;

/// <summary>WP-8.6, <c>CassetteTests</c> (design 13, section 4; EVL-2): a run recorded against models and tools replays offline with the same
/// events; a changed request and a changed agent version are misses with a readable account; a secret stops the recording, and the redactor is
/// applied before a cassette is written.</summary>
[Trait("Category", "Component")]
public sealed class CassetteTests
{
    private const string Instructions = "You answer questions about orders.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_recorded_run_replays_with_the_same_events()
    {
        var (cassette, recorded, find) = await RecordAsync("Where is order 42?");

        var replayed = await ReplayAsync(AgentCassette.FromJson(cassette.ToJson()), "Where is order 42?");

        replayed.Events.Select(e => e.Type).Should().Equal(recorded.Events.Select(e => e.Type));
        (replayed.Status, replayed.EndReason, replayed.Output).Should().Be((recorded.Status, recorded.EndReason, recorded.Output));
        replayed.ShouldHaveCalled("find_order", new { number = "42" }, times: 1).ShouldHaveEndedWith(RunEndReason.Completed);
        replayed.ToolCalls.Single().Result!.ToString().Should().Contain("shipped on Monday");
        find.Calls.Should().ContainSingle("the real tool ran once, when the cassette was recorded");
        cassette.Versions.Should().ContainSingle().Which.Should().StartWith("support@");
        cassette.Models.Should().Equal("scripted/helper");
    }

    [Fact]
    public async Task A_changed_request_is_a_miss_with_a_readable_difference()
    {
        var (cassette, _, _) = await RecordAsync("Where is order 42?");

        var replay = () => ReplayAsync(cassette, "Where is order 43?");

        var miss = (await replay.Should().ThrowAsync<CassetteMissException>()).Which;
        miss.Message.Should().Contain("- user: Where is order 42?").And.Contain("+ user: Where is order 43?");
    }

    [Fact]
    public async Task A_changed_agent_version_is_a_miss()
    {
        var (cassette, _, _) = await RecordAsync("Where is order 42?");

        var replay = () => ReplayAsync(cassette, "Where is order 42?", instructions: "You answer questions about orders, politely.");

        var miss = (await replay.Should().ThrowAsync<CassetteMissException>()).Which;
        miss.Message.Should().Contain("no exchange of the agent 'support' at the version").And.Contain("record the cassette again").And.Contain(cassette.Versions[0]);
    }

    [Fact]
    public async Task A_secret_pattern_stops_the_recording()
    {
        var cassette = new AgentCassette();
        await using (var host = await AgentTestHost.Create()
            .WithModel("helper", ScriptedSteps.Answer("Your key is sk-ant-abcdefghijklmnopqrstuvwxyz0123."))
            .WithAgent("support", a => a.WithInstructions(Instructions).UseModel("scripted/helper"))
            .WithCassette(cassette, CassetteMode.Record)
            .BuildAsync(Ct))
        {
            var run = await host.RunAsync("support", "What is my key?", Ct);
            run.Status.Should().Be(RunStatus.Failed, "the recording client refused the exchange");
        }

        cassette.RecordingFailure.Should().Contain("looks like a secret");
        var save = () => cassette.SaveAsync(Path.Combine(Path.GetTempPath(), $"never-{Guid.NewGuid():N}.json"), Ct);
        (await save.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("was not written");

        var tools = new AgentCassette();
        var leaky = new FakeTool("read_config").Returns("token: Bearer abcdefghijklmnopqrstuvwxyz012345");
        var set = new RecordingToolSet(tools, [leaky]);
        var call = () => set["read_config"].InvokeAsync(new(), Ct).AsTask();
        await call.Should().ThrowAsync<InvalidOperationException>().WithMessage("*looks like a secret*");
        tools.RecordingFailure.Should().NotBeNull();
        tools.ToolCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task A_recorded_cassette_passes_the_redactor_before_it_is_written()
    {
        var cassette = new AgentCassette();
        var find = new FakeTool("find_order", "Finds an order.").Returns("order 42 for ana@example.com");
        var set = new RecordingToolSet(cassette, [find]);
        await using (var host = await AgentTestHost.Create()
            .WithModel("helper", ScriptedSteps.ToolCall("find_order", new { number = "42" }), ScriptedSteps.Answer("It belongs to ana@example.com."))
            .WithTools(set)
            .WithAgent("support", a => a.WithInstructions(Instructions).UseModel("scripted/helper").AddTool(set["find_order"], ToolRisk.ReadOnly))
            .WithServices(s => s.AddPrismAgentsRedactor(new EmailRedactor()))
            .WithCassette(cassette, CassetteMode.Record)
            .BuildAsync(Ct))
        {
            (await host.RunAsync("support", "Whose is order 42?", Ct)).Status.Should().Be(RunStatus.Completed);
        }

        var json = cassette.ToJson();
        json.Should().NotContain("ana@example.com").And.Contain("[email]");
        cassette.RecordingFailure.Should().BeNull();
    }

    [Fact]
    public async Task A_cassette_named_by_a_file_is_written_at_the_end_of_a_recording_and_read_for_a_replay()
    {
        var path = Path.Combine(Path.GetTempPath(), $"prism-agents-cassette-{Guid.NewGuid():N}.json");
        try
        {
            await using (var recording = await AgentTestHost.Create()
                .WithModel("helper", ScriptedSteps.Answer("Hello."))
                .WithAgent("support", a => a.WithInstructions(Instructions).UseModel("scripted/helper"))
                .WithCassette(path, CassetteMode.Record)
                .BuildAsync(Ct))
            {
                (await recording.RunAsync("support", "Hi.", Ct)).Output.Should().Be("Hello.");
                recording.CassetteMode.Should().Be(CassetteMode.Record);
            }

            File.Exists(path).Should().BeTrue();
            await using var replay = await AgentTestHost.Create()
                .WithAgent("support", a => a.WithInstructions(Instructions).UseModel("scripted/helper"))
                .WithCassette(path, CassetteMode.Replay)
                .BuildAsync(Ct);
            (await replay.RunAsync("support", "Hi.", Ct)).Output.Should().Be("Hello.");
            replay.Cassette!.Versions.Should().ContainSingle();
            await replay.SaveCassetteAsync(path + ".copy", Ct);
            File.Exists(path + ".copy").Should().BeTrue();
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".copy");
        }

        var missing = () => AgentTestHost.Create().WithCassette(path, CassetteMode.Replay).BuildAsync(Ct);
        (await missing.Should().ThrowAsync<FileNotFoundException>()).Which.Message.Should().Contain("record it first");
    }

    [Fact]
    public async Task A_cassette_recorded_against_a_model_of_another_connection_replays_with_no_provider_of_it()
    {
        var real = new ScriptedModelProvider("acme-provider");
        real.AddChatModel("large").Enqueue(ScriptedSteps.Answer("From the real model."));
        var cassette = new AgentCassette();
        await using (var recording = await AgentTestHost.Create()
            .WithModelGateway(g => g.WithGateway(p => p.AddModelProvider(real).AddDefaultConnection(new DefaultConnectionRegistration("acme", real.Id))))
            .WithAgent("support", a => a.WithInstructions(Instructions).UseModel("acme/large"))
            .WithCassette(cassette, CassetteMode.Record)
            .BuildAsync(Ct))
        {
            (await recording.RunAsync("support", "Hi.", Ct)).Output.Should().Be("From the real model.");
        }

        cassette.Models.Should().Equal("acme/large");
        await using var replay = await AgentTestHost.Create()
            .WithAgent("support", a => a.WithInstructions(Instructions).UseModel("acme/large"))
            .WithCassette(cassette, CassetteMode.Replay)
            .BuildAsync(Ct);
        (await replay.RunAsync("support", "Hi.", Ct)).Output.Should().Be("From the real model.");
    }

    [Fact]
    public async Task A_call_outside_a_run_records_and_replays_too_and_its_misses_and_secrets_are_a_models_failure()
    {
        var cassette = new AgentCassette();
        await using (var recording = await AgentTestHost.Create()
            .WithModel("helper", ScriptedSteps.Answer("Forty-two."), ScriptedSteps.Answer("sk-ant-abcdefghijklmnopqrstuvwxyz0123"))
            .WithCassette(cassette, CassetteMode.Record)
            .BuildAsync(Ct))
        {
            using var client = await recording.ChatAsync("helper", Ct);
            (await client.GetResponseAsync("What is six times seven?", cancellationToken: Ct)).Text.Should().Be("Forty-two.");
            var leak = () => client.GetResponseAsync("And the key?", cancellationToken: Ct);
            (await leak.Should().ThrowAsync<ModelResponseException>()).Which.Message.Should().Contain("looks like a secret");
            (await recording.Gateway.GetEmbeddingGeneratorAsync(ModelRequest.For("scripted/none", "test") with { Tenant = "default" }, Ct)
                .AsTask().ContinueWith(t => t.IsFaulted, TaskScheduler.Default)).Should().BeTrue("embeddings pass to the gateway, which knows no such model");
        }

        cassette.RecordingFailure.Should().NotBeNull();
        cassette.Versions.Should().ContainSingle().Which.Should().StartWith("(no agent)@");
        await using var replay = await AgentTestHost.Create().WithModel("helper").WithCassette(AgentCassette.FromJson(cassette.ToJson()), CassetteMode.Replay).BuildAsync(Ct);
        using var replayed = await replay.ChatAsync("helper", Ct);
        (await replayed.GetResponseAsync("What is six times seven?", cancellationToken: Ct)).Text.Should().Be("Forty-two.");
        var miss = () => replayed.GetResponseAsync("What is six times eight?", cancellationToken: Ct);
        (await miss.Should().ThrowAsync<ModelResponseException>()).Which.InnerException.Should().BeOfType<CassetteMissException>();
        ((Action)replay.VerifyReplay).Should().Throw<CassetteMissException>().WithMessage("1 request(s) missed the cassette*six times eight*");
        var reranker = () => replay.Gateway.GetRerankerAsync(ModelRequest.For("scripted/none", "test") with { Tenant = "default" }, Ct).AsTask();
        await reranker.Should().ThrowAsync<Exception>();
    }

    [Fact]
    public void The_file_form_is_versioned_and_refuses_what_it_cannot_read()
    {
        var empty = AgentCassette.FromJson(new AgentCassette().ToJson());
        (empty.Versions.Count, empty.ToolCalls.Count, empty.Tools.Count, empty.Models.Count).Should().Be((0, 0, 0, 0));
        empty.Exchanges("support", "abc").Should().BeNull();
        ((Action)(() => AgentCassette.FromJson("""{"format":99}"""))).Should().Throw<FormatException>().WithMessage("*format 99*");
        ((Action)(() => AgentCassette.FromJson("not json"))).Should().Throw<FormatException>();
        ((Action)(() => AgentCassette.FromJson("[]"))).Should().Throw<FormatException>();
        ((Action)(() => AgentCassette.Key(" ", "x"))).Should().Throw<ArgumentException>();
    }

    // Records a run of an agent with one tool, against a scripted model, with the tool's results recorded.
    private static async Task<(AgentCassette Cassette, AgentTestRun Run, FakeTool Tool)> RecordAsync(string input)
    {
        var cassette = new AgentCassette();
        var find = new FakeTool("find_order", "Finds an order.").Returns("order 42: shipped on Monday");
        var set = new RecordingToolSet(cassette, [find]);
        await using var host = await AgentTestHost.Create()
            .WithModel("helper", ScriptedSteps.ToolCall("find_order", new { number = "42" }), ScriptedSteps.Answer("Order 42 shipped on Monday."))
            .WithTools(set)
            .WithAgent("support", a => a.WithInstructions(Instructions).UseModel("scripted/helper").AddTool(set["find_order"], ToolRisk.ReadOnly))
            .WithCassette(cassette, CassetteMode.Record)
            .BuildAsync(Ct);
        var run = await host.RunAsync("support", input, Ct);
        run.Status.Should().Be(RunStatus.Completed);
        cassette.ToolCalls.Should().ContainSingle();
        return (cassette, run, find);
    }

    // Replays it with no scripted model and no real tool.
    private static async Task<AgentTestRun> ReplayAsync(AgentCassette cassette, string input, string instructions = Instructions)
    {
        var tools = new ReplayToolSet(cassette);
        await using var host = await AgentTestHost.Create()
            .WithTools(tools)
            .WithAgent("support", a => a.WithInstructions(instructions).UseModel("scripted/helper").AddTool(tools["find_order"], ToolRisk.ReadOnly))
            .WithCassette(cassette, CassetteMode.Replay)
            .BuildAsync(Ct);
        return await host.RunAsync("support", input, Ct);
    }

    private sealed class EmailRedactor : IRedactor
    {
        public string Redact(string text, RedactionContext context) => System.Text.RegularExpressions.Regex.Replace(text, @"[\w.]+@[\w.]+", "[email]");
    }
}

/// <summary>Registers a redactor as a host would, through the builder of Prism-Agents.</summary>
internal static class RedactorRegistration
{
    public static void AddPrismAgentsRedactor(this Microsoft.Extensions.DependencyInjection.IServiceCollection services, IRedactor redactor) =>
        new PrismAgentsBuilder(services).UseRedactor(redactor);
}
