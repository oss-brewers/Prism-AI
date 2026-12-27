using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Functions;
using PrismRag.Infrastructure.Functions;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Infrastructure.Tests.Functions;

/// <summary>The function invoker (L06, section 4.2; C4.5): both schema checks and the time limit, in every environment.</summary>
[Trait("Category", "Unit")]
public sealed class FunctionInvokerTests
{
    private static readonly FunctionContext _context = new() { Tenant = new WorkspaceId(Guid.CreateVersion7()), Now = DateTimeOffset.UnixEpoch };

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_valid_call__returns_the_function_s_output()
    {
        var invoker = new FunctionInvoker(new FunctionCatalogue([new Echo()]));

        var output = await invoker.InvokeAsync("test.echo@1", JsonNode.Parse("""{"text":"hello"}"""), _context, Cancellation);

        output!["text"]!.GetValue<string>().Should().Be("hello");
    }

    [Fact]
    public async Task An_input_outside_the_schema__fails()
    {
        var invoker = new FunctionInvoker(new FunctionCatalogue([new Echo()]));

        var act = async () => await invoker.InvokeAsync("test.echo@1", JsonNode.Parse("""{"text":7}"""), _context, Cancellation);

        (await act.Should().ThrowAsync<FunctionFailedException>()).Which.Message.Should().Contain("input");
    }

    [Fact]
    public async Task An_output_outside_the_schema__fails()
    {
        var invoker = new FunctionInvoker(new FunctionCatalogue([new Echo { Wrong = true }]));

        var act = async () => await invoker.InvokeAsync("test.echo@1", JsonNode.Parse("""{"text":"hello"}"""), _context, Cancellation);

        (await act.Should().ThrowAsync<FunctionFailedException>()).Which.Message.Should().Contain("output");
    }

    [Fact]
    public async Task A_call_past_its_time_limit__fails()
    {
        var invoker = new FunctionInvoker(new FunctionCatalogue([new Echo { Delay = TimeSpan.FromSeconds(5) }]));

        var act = async () => await invoker.InvokeAsync("test.echo@1", JsonNode.Parse("""{"text":"hello"}"""), _context, Cancellation);

        (await act.Should().ThrowAsync<FunctionFailedException>()).Which.Message.Should().Contain("did not return");
    }

    [Fact]
    public async Task An_unknown_function__fails()
    {
        var invoker = new FunctionInvoker(new FunctionCatalogue([new Echo()]));

        var act = async () => await invoker.InvokeAsync("test.echo@2", JsonNode.Parse("""{"text":"hello"}"""), _context, Cancellation);

        await act.Should().ThrowAsync<FunctionFailedException>();
    }

    private sealed class Echo : IKnowledgeFunction
    {
        public bool Wrong { get; init; }

        public TimeSpan Delay { get; init; }

        public FunctionDescriptor Descriptor { get; } = new("test.echo", 1)
        {
            Summary = "Gives its input back.",
            InputSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"text":{"type":"string"}},"required":["text"]}"""),
            OutputSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"text":{"type":"string"}},"required":["text"]}"""),
            Timeout = TimeSpan.FromMilliseconds(200),
        };

        public async ValueTask<JsonNode?> InvokeAsync(JsonNode? input, FunctionContext context, CancellationToken cancellationToken)
        {
            if (Delay > TimeSpan.Zero)
            {
                await Task.Delay(Delay, cancellationToken);
            }

            return Wrong ? new JsonObject { ["text"] = 1 } : input?.DeepClone();
        }
    }
}
