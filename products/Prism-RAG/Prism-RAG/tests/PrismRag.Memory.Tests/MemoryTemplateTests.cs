using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using PrismRag.Memory.Application;
using PrismRag.Memory.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Templates.Contracts;
using MemoryAggregate = PrismRag.Memory.Domain.Memory;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Memory.Tests;

/// <summary>
/// The memory's extraction on the template <c>builtin/memory-items@1</c> (C4.8): a type with no prompt of the memory's own
/// runs through the extraction service, with the messages as its sources and the memory's chat model; a type with one keeps
/// asking the chat model with it.
/// </summary>
[Trait("Category", "Unit")]
public sealed class MemoryTemplateTests
{
    private static readonly DateTimeOffset _at = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    private sealed class Extraction(Func<ExtractionRequest, Result<ExtractionOutcome>> answer) : IExtractionService
    {
        public List<ExtractionRequest> Requests { get; } = [];

        public Task<Result<ExtractionOutcome>> ExtractAsync(ExtractionRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(answer(request));
        }
    }

    // A chat model that answers one item, so that a test can tell which path ran.
    private sealed class Chat : IChatClient
    {
        public int Calls { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, """{"items":[{"content":"From the prompt."}]}""")));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private static MemoryAggregate Memory() =>
        MemoryAggregate.Create(IdFactory.System.NewGuid(), TenantId.New(), TestSubjects.New(), new MemoryRequest("Preferences") { ChatModel = "route:memory" }, ("embed@main@scripted", 64), null, MemoryAggregate.DefaultSizeLimitBytes, _at).Value;

    private static Func<CancellationToken, ValueTask<IChatClient>> Of(Chat chat) => _ => ValueTask.FromResult<IChatClient>(chat);

    private static List<Domain.MemoryMessage> Messages() =>
    [
        new() { Id = IdFactory.System.NewGuid(), Role = MemoryRoles.User, Content = "I am Dana and I prefer tea.", At = _at },
        new() { Id = IdFactory.System.NewGuid(), Role = MemoryRoles.Assistant, Content = "Noted, Dana.", At = _at.AddMinutes(1) },
    ];

    private static Result<ExtractionOutcome> Outcome(params ExtractionItem[] items) =>
        new ExtractionOutcome("builtin/memory-items", "sha256:x", "memory", "message", items, []);

    [Fact]
    public async Task The_memorys_extraction_template_runs__and_the_items_of_its_type_are_kept()
    {
        var messages = Messages();
        var first = messages[0].Id.ToString("N");
        var extraction = new Extraction(_ => Outcome(
            new ExtractionItem(new JsonObject { ["content"] = "Dana prefers tea.", ["type"] = "semantic", ["valid_from"] = "2026-12-01" }, [first]),
            new ExtractionItem(new JsonObject { ["content"] = "Dana talked about tea today.", ["type"] = "episodic" }, [first]),
            new ExtractionItem(new JsonObject { ["content"] = "Dana is a customer." }, ["unknown"])));
        var chat = new Chat();

        var items = await ItemExtractor.ExtractAsync(Of(chat), extraction, ItemExtractor.Template, Memory(), MemoryTypes.Semantic, messages, TestContext.Current.CancellationToken);

        items.Select(item => item.Content).Should().Equal("Dana prefers tea.", "Dana is a customer.");
        items[0].Sources.Should().Equal(messages[0]);
        items[0].ValidFrom.Should().Be(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        items[1].Sources.Should().Equal(messages, "an item that names no message it was given comes from all of them");
        chat.Calls.Should().Be(0);
        var request = extraction.Requests.Should().ContainSingle().Subject;
        (request.Template, request.Model, request.Placeholders!["type"]).Should().Be((ItemExtractor.Template, "route:memory", MemoryTypes.Semantic));
        request.Sources.Should().OnlyContain(source => source.Kind == "message");
    }

    [Fact]
    public async Task A_tenant_extraction_template__is_the_one_run()
    {
        var extraction = new Extraction(_ => Outcome());

        await ItemExtractor.ExtractAsync(Of(new Chat()), extraction, "preferences@sha256:abc", Memory(), MemoryTypes.Semantic, Messages(), TestContext.Current.CancellationToken);

        extraction.Requests.Should().ContainSingle().Which.Template.Should().Be("preferences@sha256:abc");
    }

    [Fact]
    public async Task A_host_without_the_extraction_service__asks_the_chat_model_with_the_types_default_prompts()
    {
        var chat = new Chat();

        var items = await ItemExtractor.ExtractAsync(Of(chat), null, ItemExtractor.Template, Memory(), MemoryTypes.Semantic, Messages(), TestContext.Current.CancellationToken);

        items.Should().ContainSingle().Which.Content.Should().Be("From the prompt.");
        chat.Calls.Should().Be(1);
    }

    [Fact]
    public async Task A_failed_run__throws__so_that_the_messages_wait_for_the_job_to_be_tried_again()
    {
        var extraction = new Extraction(_ => Error.Unprocessable(ExtractionErrorCodes.Failed, "The model failed."));

        var act = () => ItemExtractor.ExtractAsync(Of(new Chat()), extraction, ItemExtractor.Template, Memory(), MemoryTypes.Semantic, Messages(), TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }
}
