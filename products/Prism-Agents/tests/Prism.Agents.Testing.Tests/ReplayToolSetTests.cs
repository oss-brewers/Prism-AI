using System.Text.Json;
using Prism.Agents.Tools;
using Prism.Gateway.Testing;

namespace Prism.Agents.Testing.Tests;

/// <summary>WP-8.6, <c>ReplayToolSetTests</c> (design 13, section 4; EVL-2): recorded tool results replay by name and arguments, and a call that
/// was not recorded fails the test with the call.</summary>
[Trait("Category", "Component")]
public sealed class ReplayToolSetTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Recorded_tool_results_replay_by_name_and_arguments()
    {
        var cassette = new AgentCassette();
        var find = new FakeTool("find_order", "Finds an order.").Returns("order 42: shipped", new { number = 43, state = "packed" });
        var flaky = new FakeTool("charge").Fails(new TimeoutException("the bank did not answer"));
        var recording = new RecordingToolSet(cassette, [find, flaky]);
        (await recording["find_order"].InvokeAsync(new() { ["number"] = "42", ["detail"] = true }, Ct)).Should().Be("order 42: shipped");
        await recording["find_order"].InvokeAsync(new() { ["number"] = "43" }, Ct);
        var charge = () => recording["charge"].InvokeAsync(new() { ["amount"] = 10 }, Ct).AsTask();
        await charge.Should().ThrowAsync<TimeoutException>();
        recording.Tools.Select(t => t.Name).Should().BeEquivalentTo("find_order", "charge");
        recording.Cassette.Should().BeSameAs(cassette);

        var replay = new ReplayToolSet(AgentCassette.FromJson(cassette.ToJson()));

        (await replay["find_order"].InvokeAsync(new() { ["detail"] = true, ["number"] = "42" }, Ct)).Should().Be("order 42: shipped", "the order of the arguments does not matter");
        var second = (JsonElement)(await replay["find_order"].InvokeAsync(new() { ["number"] = "43" }, Ct))!;
        second.GetProperty("state").GetString().Should().Be("packed");
        var failed = () => replay["charge"].InvokeAsync(new() { ["amount"] = 10 }, Ct).AsTask();
        (await failed.Should().ThrowAsync<Exception>()).Which.Message.Should().Be("the bank did not answer");
        (replay["find_order"].Name, replay["find_order"].Description).Should().Be(("find_order", "Finds an order."));
        replay["find_order"].JsonSchema.GetProperty("type").GetString().Should().Be("object");
        find.Calls.Should().HaveCount(2, "the replay calls no real tool");
        replay.Misses.Should().BeEmpty();
        replay.VerifyNoMisses();
    }

    [Fact]
    public async Task An_unrecorded_call_fails_the_test_with_the_call()
    {
        var cassette = new AgentCassette();
        var recording = new RecordingToolSet(cassette, [new FakeTool("find_order").Returns("order 42")]);
        await recording["find_order"].InvokeAsync(new() { ["number"] = "42" }, Ct);
        var replay = new ReplayToolSet(cassette, [new FakeTool("cancel_order", "Cancels an order.")]);

        var other = () => replay["find_order"].InvokeAsync(new() { ["number"] = "99" }, Ct).AsTask();
        (await other.Should().ThrowAsync<ToolReplayMissException>()).Which.Message.Should()
            .Contain("'find_order' was called with {\"number\":\"99\"}").And.Contain("{\"number\":\"42\"}");
        var never = () => replay["cancel_order"].InvokeAsync(new() { ["number"] = "42" }, Ct).AsTask();
        (await never.Should().ThrowAsync<ToolReplayMissException>()).Which.Message.Should().Contain("holds no call of 'cancel_order'");
        replay.Misses.Should().HaveCount(2);
        var verify = () => replay.VerifyNoMisses();
        verify.Should().Throw<ToolReplayMissException>().WithMessage("*find_order*cancel_order*");
        var unknown = () => replay["refund"];
        unknown.Should().Throw<KeyNotFoundException>();
    }

    [Fact]
    public async Task An_unrecorded_call_in_a_run_fails_the_run_of_the_test_host_with_the_call()
    {
        var cassette = new AgentCassette();
        var recording = new RecordingToolSet(cassette, [new FakeTool("find_order", "Finds an order.").Returns("order 42")]);
        await recording["find_order"].InvokeAsync(new() { ["number"] = "42" }, Ct);
        var replay = new ReplayToolSet(cassette);
        await using var host = await AgentTestHost.Create()
            .WithModel("helper", ScriptedSteps.ToolCall("find_order", new { number = "7" }), ScriptedSteps.Answer("Not found."))
            .WithTools(replay)
            .WithAgent("support", a => a.WithInstructions("Find orders.").UseModel("scripted/helper").AddTool(replay["find_order"], ToolRisk.ReadOnly))
            .BuildAsync(Ct);

        var run = () => host.RunAsync("support", "Where is 7?", Ct);

        (await run.Should().ThrowAsync<CassetteMissException>()).Which.Message.Should().Contain("'find_order' was called with {\"number\":\"7\"}");
    }

    [Fact]
    public void The_sets_refuse_nulls_and_duplicate_names()
    {
        var cassette = new AgentCassette();
        ((Action)(() => _ = new RecordingToolSet(null!, []))).Should().Throw<ArgumentNullException>();
        ((Action)(() => _ = new RecordingToolSet(cassette, null!))).Should().Throw<ArgumentNullException>();
        ((Action)(() => _ = new RecordingToolSet(cassette, [new FakeTool("a"), new FakeTool("a")]))).Should().Throw<ArgumentException>().WithMessage("*'a'*");
        ((Action)(() => _ = new RecordingToolSet(cassette, [new FakeTool("a")])["b"])).Should().Throw<KeyNotFoundException>();
        ((Action)(() => _ = new ReplayToolSet(null!))).Should().Throw<ArgumentNullException>();
        ((Action)(() => _ = new ToolReplayMissException())).Should().NotThrow();
        new ToolReplayMissException("m", new InvalidOperationException()).InnerException.Should().NotBeNull();
    }
}
