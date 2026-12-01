using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using PrismRag.AI.Agents;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.AI.Tests.Agents;

/// <summary>The parts of an Agent node (WP-6.6): structured output, the time limit of a tool, and the run's citation registry.</summary>
[Trait("Category", "Unit")]
public sealed class AgentPartsTests
{
    private static readonly JsonElement _schema = JsonSerializer.SerializeToElement(new { type = "object", properties = new { city = new { type = "string" } }, required = new[] { "city" } });

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("{\"city\":\"Oslo\"}")]
    [InlineData("  ```json\n{\"city\":\"Oslo\"}\n```  ")]
    [InlineData("```{\"city\":\"Oslo\"}```")]
    public void Structured_output__parses_JSON__with_or_without_a_fence(string answer)
    {
        var (value, problems) = new StructuredOutputHandler(_schema).Parse(answer);

        problems.Should().BeEmpty();
        value!.Value.GetProperty("city").GetString().Should().Be("Oslo");
    }

    [Fact]
    public void Structured_output__says_what_is_wrong__and_asks_for_JSON_alone()
    {
        var handler = new StructuredOutputHandler(_schema, "place");

        handler.Parse("Oslo").Problems.Single().Should().StartWith("The answer is not JSON");
        handler.Parse("{\"town\":\"Oslo\"}").Problems.Should().NotBeEmpty();
        handler.Format.Should().BeOfType<ChatResponseFormatJson>().Which.SchemaName.Should().Be("place");
        StructuredOutputHandler.RepairPrompt(["one", "two"]).Should().Contain("- one\n- two").And.Contain("only the corrected JSON value");
        FluentActions.Invoking(() => new StructuredOutputHandler(JsonSerializer.SerializeToElement(1))).Should().Throw<ArgumentException>();
    }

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

    [Fact]
    public async Task The_citation_registry__numbers_sources_across_the_run__and_keeps_them_in_its_state()
    {
        var chunk = new RankedChunk("c1", "text", "Oslo.", null, DocumentId.New(), "Atlas", DatasetId.New(), [3], null, null, [], null, new Uri("https://example.org/a"), 0.7, 0.5, 0.5, 0);
        var registered = new List<IReadOnlyList<SuppliedSource>>();
        var executor = new Registering(chunk, registered);
        ExecutorBinding binding = executor;
        var workflow = new WorkflowBuilder(binding).AddEdge(binding, binding).Build();

        await using var run = await InProcessExecution.Lockstep.RunStreamingAsync(workflow, "go", cancellationToken: Cancellation);
        await foreach (var _ in run.WatchStreamAsync(Cancellation))
        {
        }

        registered[0].Should().BeEmpty();
        registered[1].Single().Id.Should().Be(1);
        registered[2].Select(source => source.Id).Should().Equal(2);
        var read = registered[3];
        read.Select(source => source.Id).Should().Equal(1, 2);
        (read[0].DocumentName, read[0].Pages.Single(), read[0].Score, read[0].SourceUrl!.Host, read[0].Document).Should().Be(("Atlas", 3, 0.7, "example.org", chunk.Document));
    }

    [Fact]
    public async Task The_citation_handler__asks_the_service_only_when_citations_are_on_and_there_are_sources()
    {
        var service = new Citations();
        var handler = new AgentCitationHandler(service);
        SuppliedSource[] sources = [new(1, "Oslo.")];

        (await handler.AttachAsync("Oslo.", sources, enabled: false, null, Cancellation)).Citations.Should().BeEmpty();
        (await handler.AttachAsync("Oslo.", [], enabled: true, null, Cancellation)).Citations.Should().BeEmpty();
        (await handler.AttachAsync("Oslo.", sources, enabled: true, "embed", Cancellation)).Citations.Should().ContainSingle();
        service.Options.Single().EmbeddingModel.Should().Be("embed");
    }

    // Registers the chunk in two steps of a run and reads the registry before and after.
    private sealed class Registering(RankedChunk chunk, List<IReadOnlyList<SuppliedSource>> registered) : Executor<string>("registering")
    {
        public override async ValueTask HandleAsync(string message, IWorkflowContext context, CancellationToken cancellationToken = default)
        {
            switch (message)
            {
                case "go":
                    registered.Add(await CitationRegistry.ReadAsync(context, cancellationToken));
                    registered.Add(await CitationRegistry.RegisterAsync(context, [chunk], cancellationToken));
                    await CitationRegistry.RegisterAsync(context, [], cancellationToken);
                    await context.SendMessageAsync("again", cancellationToken: cancellationToken);
                    break;
                case "again":
                    registered.Add(await CitationRegistry.RegisterAsync(context, [chunk], cancellationToken));
                    await context.SendMessageAsync("read", cancellationToken: cancellationToken);
                    break;
                default:
                    registered.Add(await CitationRegistry.ReadAsync(context, cancellationToken));
                    break;
            }
        }

        protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocolBuilder) =>
            base.ConfigureProtocol(protocolBuilder).SendsMessage<string>();
    }

    private sealed class Citations : ICitationService
    {
        public List<CitationOptions> Options { get; } = [];

        public Task<CitedAnswer> AttributeAsync(string answer, IReadOnlyList<SuppliedSource> sources, CitationOptions options, CancellationToken cancellationToken)
        {
            Options.Add(options);
            return Task.FromResult(new CitedAnswer(answer, [new CitationSpan(0, answer.Length, [1])], []));
        }

        public string RenderInline(CitedAnswer answer) => answer.Text;
    }
}
