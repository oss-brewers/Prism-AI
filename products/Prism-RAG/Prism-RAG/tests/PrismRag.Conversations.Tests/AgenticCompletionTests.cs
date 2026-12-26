using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Conversations.Contracts;
using PrismRag.Plugins.Tools.Retrieval;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Conversations.Tests;

/// <summary>Two contracts' chunks, as the agentic tools read them.</summary>
public sealed class ContractReader : IChunkReader
{
    public static readonly DocumentId Older = DocumentId.New();

    public static readonly DocumentId Newer = DocumentId.New();

    public ChunkSearchModes Modes => ChunkSearchModes.Keyword | ChunkSearchModes.Semantic;

    public System.Collections.Concurrent.ConcurrentQueue<string> Calls { get; } = new();

    private static ChunkHit Hit(string id, string text, DocumentId document, string name, int ordinal) =>
        new(new RankedChunk(id, "text", text, null, document, name, DatasetId.New(), [ordinal + 1], null, null, [], null, null, 0.8, 0, 0, 0), ordinal, text);

    private static readonly ChunkHit[] _hits =
    [
        Hit("older-warranty", "The warranty lasts twelve months from delivery.", Older, "Contract 2023.pdf", 3),
        Hit("newer-warranty", "The warranty lasts twenty-four months from delivery.", Newer, "Contract 2025.pdf", 5),
    ];

    public Task<Result<IReadOnlyList<ChunkHit>>> GrepAsync(ChunkScope scope, string pattern, CancellationToken cancellationToken)
    {
        Calls.Enqueue($"grep {pattern}");
        return Task.FromResult(Result.Success<IReadOnlyList<ChunkHit>>(_hits));
    }

    public Task<Result<IReadOnlyList<ChunkHit>>> SearchKeywordsAsync(ChunkScope scope, string query, int limit, CancellationToken cancellationToken) => GrepAsync(scope, query, cancellationToken);

    public Task<Result<IReadOnlyList<ChunkHit>>> SearchSemanticAsync(ChunkScope scope, string query, int limit, CancellationToken cancellationToken) => GrepAsync(scope, query, cancellationToken);

    public Task<Result<ChunkListing>> ListAsync(ChunkScope scope, DocumentId document, IReadOnlyList<string> chunks, int neighbours, CancellationToken cancellationToken)
    {
        Calls.Enqueue($"list {string.Join(",", chunks)}");
        return Task.FromResult(Result.Success(new ChunkListing(document, document == Older ? "Contract 2023.pdf" : "Contract 2025.pdf", 10, [.. _hits.Where(hit => hit.Chunk.Document == document)])));
    }

    public Task<Result<IReadOnlyList<DocumentMatch>>> SearchMetadataAsync(ChunkScope scope, IReadOnlyList<MetadataCondition> conditions, string logic, CancellationToken cancellationToken) =>
        Task.FromResult(Result.Success<IReadOnlyList<DocumentMatch>>([]));
}

/// <summary>The completions host with the agentic retrieval tools, reading two contracts.</summary>
public sealed class AgenticHost(PostgresFixture server) : CompletionsHost(server)
{
    public ContractReader Reader { get; } = new();

    protected override ApiTestHostOptions Options => new()
    {
        Settings = ScriptedCompletions.Settings.Concat(Settings).Append(new("Prism:Rag:Plugins:Load:Enabled:9", RetrievalToolPlugin.PluginId)).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
        Plugins = [.. ScriptedCompletions.Plugins, typeof(RetrievalToolPlugin).Assembly],
        Configure = builder =>
        {
            Script.Configure(builder);
            builder.Services.AddScoped<IChunkReader>(_ => Reader);
        },
    };
}

/// <summary>
/// The agentic mode of an answer (WP-7.2; FR-RET-050…054, FR-CHAT-011): the agent investigates with its tools, its
/// steps stream as progress in a person's words, and its answer cites what its tools returned and nothing else.
/// </summary>
[Trait("Category", "Component")]
[Collection(ConversationsDatabaseCollection.Name)]
public sealed class AgenticRetrievalAgentTests : IClassFixture<AgenticHost>, IDisposable
{
    private readonly AgenticHost _fixture;

    public AgenticRetrievalAgentTests(AgenticHost fixture)
    {
        _fixture = fixture;
        fixture.Reset();
        fixture.Reader.Calls.Clear();
    }

    public void Dispose() => _fixture.Reset();

    private static string[] Datasets => [DatasetId.New().ToString()];

    private ScriptedChatClient Investigation()
    {
        var model = new ScriptedChatClient()
            .CallTool("grep_chunks", new Dictionary<string, object?> { ["pattern"] = "warranty" })
            .CallTool("list_chunks", new Dictionary<string, object?> { ["doc_id"] = "d1", ["chunk_ids"] = new[] { "1" } })
            .Reply("Under the 2023 contract the warranty lasted twelve months [ID:1]. The 2025 contract extends it to twenty-four months [ID:2]. A refund period was not found [ID:9].");
        _fixture.Chats.Enqueue(model);
        return model;
    }

    [Fact]
    public async Task The_agent__plans__searches__reads__and_answers_with_its_markers_resolved_to_citations()
    {
        using var editor = await _fixture.MemberAsync("editor");
        var assistant = await CompletionsHost.AssistantAsync(editor, new { name = "Contracts", datasets = Datasets });
        Investigation();

        var (status, _, events, body) = await CompletionsHost.StreamAsync(editor, assistant, new { question = "How did the warranty terms change between the 2023 and 2025 contracts?", mode = "agentic" });

        status.Should().Be(HttpStatusCode.OK, body);
        var names = events.Select(found => found.Name).ToList();
        names[0].Should().Be("message.started");
        events[0].Data.GetProperty("mode").GetString().Should().Be("agentic");
        events[0].Data.GetProperty("effort").GetString().Should().Be("medium");
        var progress = events.Where(found => found.Name == "progress").Select(found => found.Data.GetProperty("text").GetString()).ToList();
        progress.Should().Equal("Searching for “warranty”", "Reading Contract 2023.pdf");
        names.IndexOf("progress").Should().BeLessThan(names.IndexOf("content.delta"), "progress comes before the answer");
        names.Should().NotContain("retrieval.completed", "the agentic mode retrieves through its tools");
        _fixture.Reader.Calls.Should().Equal("grep warranty", "list older-warranty");

        var citations = events.Single(found => found.Name == "citations").Data;
        citations.GetProperty("references").EnumerateArray().Select(reference => reference.GetProperty("chunkId").GetString()).Should().BeEquivalentTo(["older-warranty", "newer-warranty"]);
        var completed = events.Single(found => found.Name == "message.completed").Data.GetProperty("answer");
        completed.GetProperty("mode").GetString().Should().Be("agentic");
        completed.GetProperty("content").GetString().Should().Be("Under the 2023 contract the warranty lasted twelve months. The 2025 contract extends it to twenty-four months. A refund period was not found.", "the marker of a passage no tool returned is dropped");
    }

    [Fact]
    public async Task A_model_that_fails_during_the_investigation__is_an_error_event__and_nothing_is_stored()
    {
        using var editor = await _fixture.MemberAsync("editor");
        var assistant = await CompletionsHost.AssistantAsync(editor, new { name = "Contracts", datasets = Datasets });
        _fixture.Chats.Enqueue(new ScriptedChatClient()
            .CallTool("grep_chunks", new Dictionary<string, object?> { ["pattern"] = "warranty" })
            .Throw(new PrismRag.Abstractions.Errors.TransientPortException("The provider is down.")));

        var (_, _, events, body) = await CompletionsHost.StreamAsync(editor, assistant, new { question = "How did the warranty change?", mode = "agentic" });
        var conversation = events[0].Data.GetProperty("conversation").GetString();
        var (gone, _, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Get, $"api/v1/assistants/{assistant}/conversations/{conversation}");

        events.Select(item => item.Name).Should().Equal([CompletionEvents.Started, CompletionEvents.Progress, CompletionEvents.Error], body);
        events[^1].Data.GetProperty("code").GetString().Should().NotBeNullOrEmpty();
        gone.Should().Be(HttpStatusCode.NotFound, "a new conversation whose first answer failed is not stored");
    }

    [Fact]
    public async Task A_cancelled_investigation__ends_with_the_cancelled_error__and_stores_nothing()
    {
        using var editor = await _fixture.MemberAsync("editor");
        var assistant = await CompletionsHost.AssistantAsync(editor, new { name = "Contracts", datasets = Datasets });
        _fixture.Chats.Enqueue(new ScriptedChatClient().Delay(TimeSpan.FromSeconds(30)).Reply("Too late."));
        var conversation = await ConversationSeeds.ConversationAsync(editor, assistant);

        var streaming = CompletionsHost.StreamAsync(editor, assistant, new { question = "Slow?", conversation, mode = "agentic" });
        var runs = _fixture.Host.App.Services.GetRequiredService<PrismRag.Conversations.Completions.CompletionRuns>();
        for (var attempt = 0; attempt < 200 && !runs.IsStreaming(ConversationId.Parse(conversation)); attempt++)
        {
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        var (cancel, _, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Post, $"api/v1/assistants/{assistant}/completions:cancel", new { conversation });
        var (_, _, events, _) = await streaming;
        var (_, read, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Get, $"api/v1/assistants/{assistant}/conversations/{conversation}");

        cancel.Should().Be(HttpStatusCode.Accepted);
        events[^1].Name.Should().Be(CompletionEvents.Error);
        events[^1].Data.GetProperty("code").GetString().Should().Be(CompletionErrors.Cancelled);
        read.GetProperty("messages").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task The_model_s_reasoning__is_kept_with_the_agentic_answer()
    {
        using var editor = await _fixture.MemberAsync("editor");
        var assistant = await CompletionsHost.AssistantAsync(editor, new { name = "Contracts", datasets = Datasets });
        _fixture.Chats.Enqueue(new ScriptedChatClient().Reply(new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.Assistant, [new Microsoft.Extensions.AI.TextReasoningContent("Nothing to search for."), new Microsoft.Extensions.AI.TextContent("The contracts say nothing of it.")])));

        var (status, _, events, body) = await CompletionsHost.StreamAsync(editor, assistant, new { question = "Who wrote the contracts?", mode = "agentic" });

        status.Should().Be(HttpStatusCode.OK, body);
        var answer = events.Single(found => found.Name == CompletionEvents.Completed).Data.GetProperty("answer");
        answer.GetProperty("content").GetString().Should().Be("The contracts say nothing of it.");
        answer.GetProperty("reasoning").GetString().Should().Be("Nothing to search for.");
    }

    [Fact]
    public async Task Tool_names_and_handles__never_reach_the_progress_or_the_answer()
    {
        using var editor = await _fixture.MemberAsync("editor");
        var assistant = await CompletionsHost.AssistantAsync(editor, new { name = "Contracts", datasets = Datasets });
        Investigation();

        var (_, _, events, _) = await CompletionsHost.StreamAsync(editor, assistant, new { question = "Compare the warranties.", mode = "agentic" });

        var shown = string.Join("\n", events.Where(found => found.Name is "progress" or "content.delta").Select(found => found.Data.GetProperty("text").GetString()));
        foreach (var hidden in new[] { "grep_chunks", "list_chunks", "search_", "d1", ContractReader.Older.ToString(), "older-warranty" })
        {
            shown.Should().NotContain(hidden);
        }
    }

    [Fact]
    public async Task The_model_sees_the_template__the_tools_and_what_they_returned()
    {
        using var editor = await _fixture.MemberAsync("editor");
        var assistant = await CompletionsHost.AssistantAsync(editor, new { name = "Contracts", datasets = Datasets });
        var model = Investigation();

        await CompletionsHost.StreamAsync(editor, assistant, new { question = "Compare the warranties.", mode = "agentic", effort = "low" });

        var first = model.Requests[0];
        string.Join("\n", first.Options?.Instructions ?? string.Empty, string.Join("\n", first.Messages.Where(message => message.Role == Microsoft.Extensions.AI.ChatRole.System).Select(message => message.Text)))
            .Should().Contain("You are a research assistant");
        first.Options!.Tools!.Select(tool => tool.Name).Should().Contain(["grep_chunks", "search_keyword_chunks", "search_semantic_chunks", "list_chunks", "search_metadata", "think", "run_script"]);
        model.Requests[1].Messages.SelectMany(message => message.Contents).OfType<Microsoft.Extensions.AI.FunctionResultContent>().Single().Result!.ToString().Should().Contain("[ref=1] Contract 2023.pdf · doc d1");
    }

    [Fact]
    public async Task The_mode_and_effort__are_checked__and_an_assistant_without_datasets_answers_naively_only()
    {
        using var editor = await _fixture.MemberAsync("editor");
        var assistant = await CompletionsHost.AssistantAsync(editor, new { name = "Contracts", datasets = Datasets });
        var plain = await CompletionsHost.AssistantAsync(editor, new { name = "Plain" });

        var (badMode, _, _, badModeBody) = await CompletionsHost.StreamAsync(editor, assistant, new { question = "Compare.", mode = "deep" });
        var (badEffort, _, _, badEffortBody) = await CompletionsHost.StreamAsync(editor, assistant, new { question = "Compare.", mode = "agentic", effort = "extreme" });
        var (noData, _, _, noDataBody) = await CompletionsHost.StreamAsync(editor, plain, new { question = "Compare.", mode = "agentic" });

        badMode.Should().Be(HttpStatusCode.BadRequest);
        badModeBody.Should().Contain("naive or agentic");
        badEffort.Should().Be(HttpStatusCode.BadRequest);
        badEffortBody.Should().Contain("low, medium, high or ultra");
        noData.Should().Be(HttpStatusCode.BadRequest);
        noDataBody.Should().Contain("has none");
    }

    [Fact]
    public async Task The_assistants_effort__is_used_when_a_message_names_none()
    {
        using var editor = await _fixture.MemberAsync("editor");
        var assistant = await CompletionsHost.AssistantAsync(editor, new { name = "Contracts", datasets = Datasets, agentic = new { effort = "high" } });
        Investigation();

        var (_, _, events, _) = await CompletionsHost.StreamAsync(editor, assistant, new { question = "Compare.", mode = "agentic" });

        events[0].Data.GetProperty("effort").GetString().Should().Be("high");
    }

    [Fact]
    public async Task The_investigation__samples_with_the_request_s_settings__or_else_the_assistant_s()
    {
        using var editor = await _fixture.MemberAsync("editor");
        var assistant = await CompletionsHost.AssistantAsync(editor, new { name = "Contracts", datasets = Datasets });
        var given = Investigation();
        await CompletionsHost.StreamAsync(editor, assistant, new { question = "Compare.", mode = "agentic", generation = new { temperature = 1.5, topP = 0.4, presencePenalty = -1.0, frequencyPenalty = 1.0 } });
        var own = Investigation();

        var (_, _, events, body) = await CompletionsHost.StreamAsync(editor, assistant, new { question = "Compare.", mode = "agentic" });

        events[^1].Name.Should().Be("message.completed", body);
        var asked = given.Requests[0].Options!;
        asked.Temperature.Should().Be(1.5f);
        asked.TopP.Should().Be(0.4f);
        asked.PresencePenalty.Should().Be(-1f);
        asked.FrequencyPenalty.Should().Be(1f);
        var preset = own.Requests[0].Options!;
        preset.Temperature.Should().Be(0.2f, "the assistant's preset is precise");
        preset.TopP.Should().Be(0.75f);
        preset.PresencePenalty.Should().Be(0.5f);
        preset.FrequencyPenalty.Should().Be(0.5f);
    }
}

/// <summary>An assistant's agentic settings and template (WP-7.2, FR-RET-051, FR-RET-052).</summary>
[Trait("Category", "Component")]
[Collection(ConversationsDatabaseCollection.Name)]
public sealed class AgenticTemplateTests : IClassFixture<AgenticHost>, IDisposable
{
    private readonly AgenticHost _fixture;

    public AgenticTemplateTests(AgenticHost fixture)
    {
        _fixture = fixture;
        fixture.Reset();
    }

    public void Dispose() => _fixture.Reset();

    [Fact]
    public async Task A_custom_template__is_used__and_reset_restores_the_shipped_one()
    {
        using var editor = await _fixture.MemberAsync("editor");
        var assistant = await CompletionsHost.AssistantAsync(editor, new { name = "Contracts", datasets = new[] { DatasetId.New().ToString() } });

        var (_, shipped, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Get, $"api/v1/assistants/{assistant}/agentic-template");
        var (setStatus, custom, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Put, $"api/v1/assistants/{assistant}/agentic-template", new { template = "You compare contracts clause by clause. Cite as [ID:n]." });
        var (_, flagged, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Get, $"api/v1/assistants/{assistant}");
        var model = new ScriptedChatClient().Reply("Nothing to compare.");
        _fixture.Chats.Enqueue(model);
        await CompletionsHost.StreamAsync(editor, assistant, new { question = "Compare.", mode = "agentic" });
        var (resetStatus, reset, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Delete, $"api/v1/assistants/{assistant}/agentic-template");

        shipped.GetProperty("isDefault").GetBoolean().Should().BeTrue();
        shipped.GetProperty("template").GetString().Should().Contain("You are a research assistant");
        setStatus.Should().Be(HttpStatusCode.OK);
        custom.Should().BeEquivalentTo(JsonSerializer.SerializeToElement(new { template = "You compare contracts clause by clause. Cite as [ID:n].", isDefault = false }), options => options.ComparingByMembers<JsonElement>());
        flagged.GetProperty("hasCustomAgenticTemplate").GetBoolean().Should().BeTrue();
        model.Requests[0].Options!.Instructions.Should().Contain("clause by clause").And.NotContain("You are a research assistant");
        resetStatus.Should().Be(HttpStatusCode.OK);
        reset.GetProperty("isDefault").GetBoolean().Should().BeTrue();
        reset.GetProperty("template").GetString().Should().Be(shipped.GetProperty("template").GetString());
    }

    [Fact]
    public async Task A_template__is_checked__and_another_users_assistant_is_not_found()
    {
        using var editor = await _fixture.MemberAsync("editor");
        using var other = await _fixture.MemberAsync("editor");
        var assistant = await CompletionsHost.AssistantAsync(editor, new { name = "Contracts" });

        var (blank, _, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Put, $"api/v1/assistants/{assistant}/agentic-template", new { template = "  " });
        var (long_, _, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Put, $"api/v1/assistants/{assistant}/agentic-template", new { template = new string('x', 20_001) });
        var (foreign, _, _) = await ConversationsHost.SendAsync(other, HttpMethod.Get, $"api/v1/assistants/{assistant}/agentic-template");
        var (foreignSet, _, _) = await ConversationsHost.SendAsync(other, HttpMethod.Put, $"api/v1/assistants/{assistant}/agentic-template", new { template = "Mine now." });

        blank.Should().Be(HttpStatusCode.BadRequest);
        long_.Should().Be(HttpStatusCode.BadRequest);
        foreign.Should().Be(HttpStatusCode.NotFound);
        foreignSet.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_agentic_settings__are_kept_and_checked()
    {
        using var editor = await _fixture.MemberAsync("editor");

        var (created, body, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Post, "api/v1/assistants", new { name = "Contracts", agentic = new { effort = "ULTRA", model = ConversationsHost.ChatModel } });
        var (defaulted, plain, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Post, "api/v1/assistants", new { name = "Plain" });
        var (badEffort, badEffortBody, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Post, "api/v1/assistants", new { name = "Bad", agentic = new { effort = "extreme" } });
        var (badModel, badModelBody, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Post, "api/v1/assistants", new { name = "Bad", agentic = new { model = "not a model" } });
        var (embedding, _, _) = await ConversationsHost.SendAsync(editor, HttpMethod.Post, "api/v1/assistants", new { name = "Bad", agentic = new { model = ConversationsHost.EmbeddingModel } });

        created.Should().Be(HttpStatusCode.Created);
        body.GetProperty("agentic").GetProperty("effort").GetString().Should().Be("ultra");
        body.GetProperty("agentic").GetProperty("model").GetString().Should().Be(ConversationsHost.ChatModel);
        defaulted.Should().Be(HttpStatusCode.Created);
        plain.GetProperty("agentic").GetProperty("effort").GetString().Should().Be("medium");
        plain.GetProperty("hasCustomAgenticTemplate").GetBoolean().Should().BeFalse();
        badEffort.Should().Be(HttpStatusCode.BadRequest);
        badEffortBody.ToString().Should().Contain("agentic.effort");
        badModel.Should().Be(HttpStatusCode.BadRequest);
        badModelBody.ToString().Should().Contain("agentic.model");
        embedding.Should().Be(HttpStatusCode.UnprocessableEntity);
    }
}
