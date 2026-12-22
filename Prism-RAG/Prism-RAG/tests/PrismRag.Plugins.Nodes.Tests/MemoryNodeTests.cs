using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Canvas;
using PrismRag.AI.Context;
using PrismRag.Conformance;
using PrismRag.Memory.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;
using static PrismRag.Plugins.Nodes.Tests.NodesHarness;

namespace PrismRag.Plugins.Nodes.Tests;

/// <summary>A memory service of a test: the hits it answers with, the failure it answers with, and what it was asked.</summary>
internal sealed class FakeMemory : IMemoryService
{
    public IReadOnlyList<MemoryHit> Hits { get; set; } = [];

    public Error? Failure { get; set; }

    public List<MemoryQuery> Queries { get; } = [];

    public List<(Guid Memory, IReadOnlyList<MemoryMessageInput> Messages)> Writes { get; } = [];

    public static MemoryHit Hit(Guid memory, string content, string type = MemoryTypes.Semantic) => new(memory, IdFactory.System.NewGuid(), type, content, 0.7);

    public Task<Result<MemoryWriteReceipt>> WriteAsync(Guid memory, IReadOnlyList<MemoryMessageInput> messages, CancellationToken cancellationToken)
    {
        Writes.Add((memory, messages));
        return Task.FromResult(Failure is { } failure ? (Result<MemoryWriteReceipt>)failure : new MemoryWriteReceipt(memory, [.. messages.Select(_ => IdFactory.System.NewGuid())]));
    }

    public Task<Result<IReadOnlyList<MemoryHit>>> SearchAsync(MemoryQuery query, CancellationToken cancellationToken)
    {
        Queries.Add(query);
        return Task.FromResult(Failure is { } failure ? (Result<IReadOnlyList<MemoryHit>>)failure : Result.Success(Hits));
    }
}

/// <summary>Memory read, Memory write, the Message node's save to memory, the Retrieval node over memories and the Agent node's memory (WP-7.8; FR-AGT-029).</summary>
[Trait("Category", "Unit")]
public sealed class MemoryNodeTests
{
    private static readonly Guid _memory = IdFactory.System.NewGuid();

    private static readonly Guid _session = IdFactory.System.NewGuid();

    private static AgentRunInput Input(string query = "What do I drink?") => new() { Query = query, UserId = "dana", Session = _session };

    private static async Task<RunResult> RunAsync(FakeMemory memory, object[] nodes, AgentRunInput? input = null, IChatClient? chat = null)
    {
        await using var services = ModelServices.Build(new FakeModels(chat), collection => collection.AddSingleton<IMemoryService>(memory));
        var edges = nodes.Select((_, index) => Edge(index == 0 ? "begin" : "n" + index, "n" + (index + 1))).ToArray();
        return await NodesHarness.RunAsync(Canvas([Begin(), .. nodes], edges), input ?? Input(), services: services);
    }

    [Fact]
    public async Task Memory_read__searches_the_memories_for_the_run_s_query_and_end_user__and_writes_what_they_hold()
    {
        var memory = new FakeMemory { Hits = [FakeMemory.Hit(_memory, "The user prefers green tea.")] };

        var run = await RunAsync(memory, [Node("n1", "memory-read", new { memories = new[] { _memory.ToString() }, types = new[] { "semantic" }, topN = 2 })]);

        run.Failures.Should().BeEmpty();
        var query = memory.Queries.Should().ContainSingle().Subject;
        (query.Text, query.EndUser, query.TopN).Should().Be(("What do I drink?", "dana", 2));
        query.Types.Should().Equal("semantic");
        var outputs = run.Outputs("n1");
        outputs.GetProperty("formalized_content").GetString().Should().Be(MemoryFormatter.Format(memory.Hits));
        var result = outputs.GetProperty("results")[0];
        (result.GetProperty("type").GetString(), result.GetProperty("content").GetString(), result.GetProperty("memory").GetGuid()).Should().Be(("semantic", "The user prefers green tea.", _memory));
    }

    [Fact]
    public async Task Memory_read__with_its_own_text_and_end_user__and_nothing_found__writes_empty_outputs()
    {
        var memory = new FakeMemory();

        var run = await RunAsync(memory, [Node("n1", "memory-read", new { memories = new[] { _memory.ToString() }, query = "About {{sys.query}}", endUser = "sam" })]);
        var blank = await RunAsync(memory, [Node("n1", "memory-read", new { memories = new[] { _memory.ToString() } })], Input(query: string.Empty));

        (memory.Queries.Single().Text, memory.Queries.Single().EndUser, memory.Queries.Single().Types).Should().Be(("About What do I drink?", "sam", (IReadOnlyList<string>?)null));
        foreach (var result in new[] { run, blank })
        {
            result.Failures.Should().BeEmpty();
            result.Outputs("n1").GetProperty("formalized_content").GetString().Should().BeEmpty();
        }
    }

    [Fact]
    public async Task Memory_write__saves_the_rendered_message_as_said_by_the_role__tagged_with_the_run()
    {
        var memory = new FakeMemory();

        var run = await RunAsync(memory, [Node("n1", "memory-write", new { memories = new[] { _memory.ToString() }, content = "Asked about {{sys.query}}", role = "assistant" })]);

        run.Failures.Should().BeEmpty();
        var (target, messages) = memory.Writes.Should().ContainSingle().Subject;
        target.Should().Be(_memory);
        var message = messages.Should().ContainSingle().Subject;
        (message.Role, message.Content, message.EndUser, message.SessionId).Should().Be((MemoryRoles.Assistant, "Asked about What do I drink?", "dana", _session.ToString()));
        run.Outputs("n1").GetProperty("messages").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task The_message_node__saves_the_exchange_to_memory_when_told_to__and_otherwise_does_not()
    {
        var memory = new FakeMemory();

        await RunAsync(memory, [Node("n1", "message", new { text = "Green tea.", saveToMemory = true, memories = new[] { _memory.ToString() } })]);
        await RunAsync(memory, [Node("n1", "message", new { text = "Green tea." })]);

        var messages = memory.Writes.Should().ContainSingle().Subject.Messages;
        messages.Select(message => (message.Role, message.Content)).Should().Equal((MemoryRoles.User, "What do I drink?"), (MemoryRoles.Assistant, "Green tea."));
        messages.Should().AllSatisfy(message => message.EndUser.Should().Be("dana"));
    }

    [Fact]
    public async Task The_retrieval_node__searches_memories_when_its_source_is_memory()
    {
        var memory = new FakeMemory { Hits = [FakeMemory.Hit(_memory, "Moved to Leeds.", MemoryTypes.Episodic)] };

        var run = await RunAsync(memory, [Node("n1", "retrieval", new { source = "memory", memories = new[] { _memory.ToString() }, memoryTypes = new[] { "episodic" }, settings = new { topN = 4 } })]);

        run.Failures.Should().BeEmpty();
        var query = memory.Queries.Should().ContainSingle().Subject;
        (query.TopN, query.EndUser).Should().Be((4, "dana"));
        query.Types.Should().Equal("episodic");
        run.Outputs("n1").GetProperty("formalized_content").GetString().Should().Contain("Moved to Leeds.");
        (await RunAsync(new FakeMemory(), [Node("n1", "retrieval", new { source = "memory", memories = new[] { _memory.ToString() } })])).Outputs("n1").GetProperty("results").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task The_agent_node__is_given_its_memories_and_keeps_the_exchange_in_them()
    {
        var memory = new FakeMemory { Hits = [FakeMemory.Hit(_memory, "The user prefers green tea.")] };
        using var chat = new ScriptedChatClient().Reply("Green tea.");

        var run = await RunAsync(memory, [Node("n1", "agent", new { memory = new[] { _memory.ToString() }, history = false, memoryTopN = 2 })], chat: chat);

        run.Failures.Should().BeEmpty();
        var request = chat.Requests.Single();
        (request.Options?.Instructions + string.Join("\n", request.Messages.Select(message => message.Text))).Should().Contain("The user prefers green tea.");
        memory.Queries.Single().TopN.Should().Be(2);
        memory.Writes.Single().Messages.Select(message => message.Content).Should().Equal("What do I drink?", "Green tea.");
    }

    [Fact]
    public async Task A_failed_memory__and_no_memory_service__fail_the_node()
    {
        var failing = new FakeMemory { Failure = Error.NotFound(MemoryErrors.NotFound, "No memory.") };

        var refused = await RunAsync(failing, [Node("n1", "memory-read", new { memories = new[] { _memory.ToString() } })]);
        var refusedWrite = await RunAsync(failing, [Node("n1", "memory-write", new { memories = new[] { _memory.ToString() }, content = "x" })]);
        var withoutService = await NodesHarness.RunAsync(Canvas([Begin(), Node("n1", "memory-read", new { memories = new[] { _memory.ToString() } })], [Edge("begin", "n1")]), Input(), services: ModelServices.Build(new FakeModels()));

        refused.Failures.Should().ContainSingle().Which.Should().StartWith(MemoryErrors.NotFound);
        refusedWrite.Failures.Should().ContainSingle().Which.Should().StartWith(MemoryErrors.NotFound);
        withoutService.Failures.Should().ContainSingle().Which.Should().StartWith("agent.unavailable");
    }

    [Fact]
    public void Validation__asks_for_the_memories_and_the_text__and_refuses_what_is_not_an_id()
    {
        static IReadOnlyList<string> Issues(IWorkflowNodeFactory factory, object config) =>
            [.. factory.Validate(new NodeDefinition("n", factory.Descriptor.TypeId, JsonSerializer.SerializeToElement(config)), new GraphValidationContext(NodeCategory.Agent, [], [])).Issues.Select(issue => issue.Field)];

        Issues(new MemoryReadNodeFactory(), new { }).Should().Equal("memories");
        Issues(new MemoryReadNodeFactory(), new { memories = new[] { "x" } }).Should().Equal("memories");
        Issues(new MemoryReadNodeFactory(), new { memories = new[] { _memory.ToString() } }).Should().BeEmpty();
        Issues(new MemoryWriteNodeFactory(), new { memories = Array.Empty<string>(), content = " " }).Should().Equal("memories", "content");
        Issues(new MemoryWriteNodeFactory(), new { memories = new[] { "x" }, content = "a" }).Should().Equal("memories");
        Issues(new MessageNodeFactory(), new { text = "a", saveToMemory = true }).Should().Equal("memories");
        Issues(new MessageNodeFactory(), new { text = "a", memories = new[] { "x" } }).Should().Equal("memories");
        Issues(new MessageNodeFactory(), new { text = "a", saveToMemory = true, memories = new[] { _memory.ToString() } }).Should().BeEmpty();
        Issues(new RetrievalNodeFactory(), new { source = "memory" }).Should().Equal("memories");
        Issues(new RetrievalNodeFactory(), new { memories = new[] { "x" } }).Should().Equal("memories");
    }
}

/// <summary>The memory nodes' fixtures: a memory service that finds one item.</summary>
public abstract class MemoryNodeFixture : NodeFactoryFixture
{
    private readonly ServiceProvider _services = ModelServices.Build(new FakeModels(), collection => collection.AddSingleton<IMemoryService>(new FakeMemory { Hits = [FakeMemory.Hit(Guid.Empty, "A fact.")] }));

    public override IServiceProvider Services => _services;

    protected static string MemoryId { get; } = IdFactory.System.NewGuid().ToString();

    public override JsonElement? InvalidConfig => JsonSerializer.SerializeToElement(new { memories = "all", topN = 0, role = "system" });

    public override async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        await base.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}

public sealed class MemoryReadNodeFixture : MemoryNodeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new MemoryReadNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonSerializer.SerializeToElement(new { memories = new[] { MemoryId }, query = "What is known?" });
}

public sealed class MemoryWriteNodeFixture : MemoryNodeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new MemoryWriteNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonSerializer.SerializeToElement(new { memories = new[] { MemoryId }, content = "Remember this.", role = "user" });
}

/// <summary>TCK-NODE for Memory read and Memory write.</summary>
[Trait("Category", "Conformance")]
public sealed class MemoryNodesConformance(MemoryReadNodeFixture fixture) : NodeFactoryConformanceTests<MemoryReadNodeFixture>(fixture), IClassFixture<MemoryReadNodeFixture>;

[Trait("Category", "Conformance")]
public sealed class MemoryWriteNodeConformance(MemoryWriteNodeFixture fixture) : NodeFactoryConformanceTests<MemoryWriteNodeFixture>(fixture), IClassFixture<MemoryWriteNodeFixture>;
