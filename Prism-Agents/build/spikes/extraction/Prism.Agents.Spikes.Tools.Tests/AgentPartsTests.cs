using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Spikes.Tools;

// Lifted from Prism-RAG tests/PrismRag.AI.Tests/Agents/AgentPartsTests.cs: the case of ToolTimeouts. Only the namespaces changed. The
// structured-output and citation cases test StructuredOutputHandler and the citation registry, which are not parts of this spike.
namespace Prism.Agents.Spikes.Tools.Tests;

/// <summary>The time limit of a tool (WP-6.6).</summary>
[Trait("Category", "Unit")]
public sealed class AgentPartsTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_tool_that_takes_longer_than_its_limit__is_cancelled__and_the_model_is_told()
    {
        var time = new FakeTimeProvider();
        var started = new TaskCompletionSource();
        var slow = AIFunctionFactory.Create(async (CancellationToken cancellationToken) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return "never";
        }, "slow");
        var fast = AIFunctionFactory.Create(() => "quick", "fast");
        var limited = ToolTimeouts.Apply([slow, fast, new HostedWebSearchTool()], TimeSpan.FromSeconds(5), time);

        var calling = ((AIFunction)limited[0]).InvokeAsync(new AIFunctionArguments(), Cancellation).AsTask();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancellation);
        time.Advance(TimeSpan.FromSeconds(6));

        (await calling)!.ToString().Should().Be("The tool slow did not answer within 5 seconds.");
        (await ((AIFunction)limited[1]).InvokeAsync(new AIFunctionArguments(), Cancellation))!.ToString().Should().Be("quick");
        limited[2].Should().BeOfType<HostedWebSearchTool>();
        ToolTimeouts.Apply([slow], TimeSpan.Zero).Single().Should().BeSameAs(slow);
    }

}
