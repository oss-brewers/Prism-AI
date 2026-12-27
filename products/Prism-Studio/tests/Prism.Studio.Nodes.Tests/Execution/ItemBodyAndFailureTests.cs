using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Prism.Studio.Nodes.Execution;
using static Prism.Studio.Nodes.Tests.NodesHarness;

namespace Prism.Studio.Nodes.Tests;

/// <summary>T7.1: the body of an iteration runs as a child run of one item, its outputs yielded as the container's; and the pack's failures carry
/// their codes and messages however they are made.</summary>
[Trait("Category", "Unit")]
public sealed class ItemBodyAndFailureTests
{
    [Fact]
    public async Task An_item_s_body_reads_the_item_its_index_and_the_parent_s_variables_and_yields_the_container_s_outputs()
    {
        var flow = Flow(
            [Begin(), Container("each", "iteration", new { items = "{{sys.query}}", outputs = new[] { new { name = "x", value = "{{t.text}}" }, new { name = "i", value = "{{item.index}}" } } },
                [Node("t", "text", new { operation = "merge", text = "{{item}} of {{sys.query}}" })], [])],
            [Edge("begin", "each")]);
        var compiled = new FlowWiring(Factories).WireItemBody(Read(flow), "1.0.0", "each", Acme, NoServices.Instance);
        var input = new ItemBodyInput(JsonSerializer.SerializeToElement("pear"), 2)
        {
            Variables = new Dictionary<string, IReadOnlyDictionary<string, JsonElement>>
            {
                [VariableScopes.System] = new Dictionary<string, JsonElement> { ["query"] = JsonSerializer.SerializeToElement("fruit") },
            },
        };

        var outputs = new List<object>();
        await using var run = await InProcessExecution.Lockstep.RunStreamingAsync(compiled.Workflow, input.ToJson(), cancellationToken: TestContext.Current.CancellationToken);
        await foreach (var workflowEvent in run.WatchStreamAsync(TestContext.Current.CancellationToken))
        {
            if (workflowEvent is WorkflowOutputEvent output)
            {
                outputs.Add(output.Data!);
            }
        }

        compiled.DefinitionHash.Should().Be("1.0.0:each");
        var yielded = JsonSerializer.SerializeToElement(outputs.Should().ContainSingle().Subject);
        yielded.ToString().Should().Contain("pear of fruit");
        ItemBodyInput.From(input.ToJson()).Index.Should().Be(2);
        FluentActions.Invoking(() => new FlowWiring(Factories).WireItemBody(Read(flow), "1.0.0", "nowhere", Acme, NoServices.Instance)).Should().Throw<KeyNotFoundException>();
    }

    [Fact]
    public void Each_failure_of_the_pack_carries_its_code_and_message_however_it_is_made()
    {
        new RunLimitExceededException().Code.Should().Be(RunLimits.StepLimitCode);
        new RunLimitExceededException("over").Message.Should().Be("over");
        new RunLimitExceededException("over", new InvalidOperationException()).InnerException.Should().NotBeNull();
        new RunLimitExceededException(RunLimits.CostLimitCode, "spent").Code.Should().Be(RunLimits.CostLimitCode);
        new NodeFailedException().Code.Should().Be(RunLimits.NodeFailedCode);
        new NodeFailedException("x").Message.Should().Be("x");
        new NodeFailedException("x", new InvalidOperationException()).Code.Should().Be(RunLimits.NodeFailedCode);
        new TransientPortException().Message.Should().NotBeEmpty();
        new TransientPortException("later", new TimeoutException()).InnerException.Should().BeOfType<TimeoutException>();
        new ChildRunFailedException().Child.Should().BeNull();
        new ChildRunFailedException("x").Message.Should().Be("x");
        new ChildRunFailedException("x", new InvalidOperationException()).InnerException.Should().NotBeNull();
        var failed = new ChildRunResult(3, ChildRunStatus.Cancelled, default);
        new ChildRunFailedException(failed).Child.Should().Be(failed);
        failed.Succeeded.Should().BeFalse();
        NodeSummaries.Of(JsonSerializer.SerializeToElement(new string('x', 3000))).Length.Should().Be(NodeSummaries.Limit);
        NodeSummaries.Of(default).Should().BeEmpty();
        NodeCodes.Integer(JsonSerializer.SerializeToElement(new { n = 4 }), "n", 1).Should().Be(4);
        NodeCodes.Integer(JsonSerializer.SerializeToElement(new { n = "4" }), "n", 1).Should().Be(1);
        Activations.Ends(new NodeActivation("a", "default", 1)).Should().BeTrue();
        Activations.Ends(new NodeActivation("a", "loop:next", 1)).Should().BeFalse();
        Activations.Ends(null).Should().BeFalse();
    }
}
