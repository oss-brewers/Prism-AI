using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Canvas;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;

namespace PrismRag.AI.Tests.Canvas;

/// <summary>
/// A secret environment value is resolved into a node's inputs in memory, and never appears in the workflow state, a
/// checkpoint or an event: not when a node writes it into its outputs, nor when a failure's message holds it.
/// </summary>
[Trait("Category", "Unit")]
public sealed class SecretHandlingTests
{
    private const string Secret = "sk-live-9f8e7d6c5b4a"; // secret-scan:ignore (a made-up key the tests prove is never shown)
    private const string Variables = """{"environment":[{"key":"API_KEY","secret":true},{"key":"REGION"}]}""";

    private readonly StubLog _log = new();

    private static EnvironmentVariables Environment => new(new Dictionary<string, string> { ["API_KEY"] = Secret, ["REGION"] = "eu-west" }, ["API_KEY"]);

    private async Task<(List<WorkflowEvent> Events, string Stored)> RunAsync(string nodes, string edges)
    {
        var workspace = WorkspaceId.New();
        var run = RunId.New();
        var compiled = new CanvasCompiler(Stubs.Catalog(_log)).CompileForRun(Stubs.Agent(Variables, nodes, edges), workspace, new EmptyServices(), new RunActivationContext(run, workspace, Environment));
        var checkpoints = new InMemoryCheckpointStore();
        var environment = InProcessExecution.Lockstep.WithCheckpointing(CheckpointManager.CreateJson(checkpoints));
        var events = new List<WorkflowEvent>();
        await using (var streaming = await environment.RunStreamingAsync(compiled.Workflow, J.Of(new { query = "hello" }), run.ToString(), TestContext.Current.CancellationToken))
        {
            await foreach (var workflowEvent in streaming.WatchStreamAsync(TestContext.Current.CancellationToken))
            {
                events.Add(workflowEvent);
            }
        }

        var stored = string.Join("\n", checkpoints.Values.Select(value => value.GetRawText()).Concat(events.Select(workflowEvent => JsonSerializer.Serialize(HostEventMapping.Map(workflowEvent)))));
        checkpoints.Count.Should().BeGreaterThan(0);
        return (events, stored);
    }

    [Fact]
    public async Task A_secret_written_into_outputs__is_redacted_in_state_and_checkpoints__but_reaches_the_node_in_memory()
    {
        var (events, stored) = await RunAsync(
            """{"id":"begin","type":"begin"},{"id":"call","type":"message","config":{"auth":"Bearer {{env.API_KEY}}","region":"{{env.REGION}}","outputs":{"content":"{{env.API_KEY}}","region":"{{env.REGION}}","nested":{"key {{env.API_KEY}}":["x-{{env.API_KEY}}-y"]}}}},{"id":"after","type":"message","config":{"outputs":{"content":"{{call.content}}"}}}""",
            """{"from":"begin","to":"call"},{"from":"call","to":"after"}""");

        _log.Inputs["call"].GetProperty("auth").GetString().Should().Be($"Bearer {Secret}", "the node is given the value it needs");
        _log.Inputs["after"].GetProperty("outputs").GetProperty("content").GetString().Should().Be(EnvironmentVariables.Redacted);
        stored.Should().NotContain(Secret).And.Contain(EnvironmentVariables.Redacted).And.Contain("x-[redacted]-y");
        stored.Should().Contain("eu-west", "a value that is not secret is kept");
        Stubs.Completed(events).Should().Equal("begin:default", "call:default", "after:default");
    }

    [Fact]
    public async Task A_failure_whose_message_holds_the_secret__is_redacted_in_events__whether_handled_or_not()
    {
        var (handledEvents, handled) = await RunAsync(
            """{"id":"begin","type":"begin"},{"id":"call","type":"message","config":{"fail":true,"message":"401 for key {{env.API_KEY}}","onError":{"action":"branch"}}},{"id":"handler","type":"message","config":{"outputs":{"content":"{{call.error.message}}"}}}""",
            """{"from":"begin","to":"call"},{"from":"call","port":"error","to":"handler"}""");
        var (failedEvents, failed) = await RunAsync(
            """{"id":"begin","type":"begin"},{"id":"call","type":"message","config":{"fail":true,"message":"401 for key {{env.API_KEY}}"}}""",
            """{"from":"begin","to":"call"}""");

        handled.Should().NotContain(Secret).And.Contain("401 for key [redacted]");
        handledEvents.OfType<NodeFailedEvent>().Single().Message.Should().Be("401 for key [redacted]");
        failed.Should().NotContain(Secret).And.Contain("401 for key [redacted]");
        failedEvents.Should().Contain(workflowEvent => workflowEvent is ExecutorFailedEvent || workflowEvent is WorkflowErrorEvent);
        failedEvents.OfType<NodeFailedEvent>().Single().Should().Match<NodeFailedEvent>(failure => !failure.Handled && failure.Code == RunLimits.NodeFailedCode);
    }

    [Fact]
    public void Redaction__covers_text__property_names_and_secrets_inside_one_another()
    {
        var environment = new EnvironmentVariables(new Dictionary<string, string> { ["A"] = "abc", ["B"] = "abcdef", ["C"] = "plain", ["D"] = string.Empty }, ["A", "B", "D"]);

        environment.Redact("x abcdef y abc z plain").Should().Be("x [redacted] y [redacted] z plain");
        environment.Redact(J.Parse("""{"abc":["abcdef",1,true,null],"k":"abc"}""")).GetRawText().Should().Be("""{"[redacted]":["[redacted]",1,true,null],"k":"[redacted]"}""");
        environment.HasSecrets.Should().BeTrue();
        environment.SecretKeys.Should().BeEquivalentTo(["A", "B", "D"]);
        EnvironmentVariables.Empty.Redact(J.Of("abc")).GetString().Should().Be("abc");
        EnvironmentVariables.Empty.HasSecrets.Should().BeFalse();
        environment.Redact(default(JsonElement)).ValueKind.Should().Be(JsonValueKind.Undefined);
    }
}
