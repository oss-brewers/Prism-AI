using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using OpenAI;
using OpenAI.Chat;
using PrismRag.Abstractions.Operations;
using PrismRag.Client;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;
using Generated = PrismRag.Client.Generated.Models;

namespace PrismRag.Api.Tests.OpenAICompat;

[CollectionDefinition(Name)]
public sealed class OpenAIDatabaseCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "OpenAI-compatible database";
}

/// <summary>
/// The API host with the answers scripted, a team whose owner has the scripted provider's models as defaults, an
/// assistant of the owner's, and an API key of the owner with <c>chat:use</c>.
/// </summary>
public sealed class OpenAIHost(PostgresFixture server) : IAsyncLifetime
{
    private const string Email = "openai-owner@example.com";

    private ApiTestHost? _host;

    public ApiTestHost Host => _host ?? throw new InvalidOperationException("The host was not started.");

    public ScriptedCompletions Script { get; } = new();

    public string Team { get; private set; } = string.Empty;

    /// <summary>An assistant of the owner's, without datasets.</summary>
    public string Assistant { get; private set; } = string.Empty;

    /// <summary>An assistant of the owner's with a dataset, whose retrieval the script answers.</summary>
    public string KnowledgeAssistant { get; private set; } = string.Empty;

    /// <summary>A published agent of the owner's that answers with a fixed text.</summary>
    public string Agent { get; private set; } = string.Empty;

    /// <summary>The owner's key, with <c>chat:use</c> and <c>agents:run</c>.</summary>
    public string AgentKey { get; private set; } = string.Empty;

    /// <summary>The owner's key, with <c>chat:use</c>.</summary>
    public string Key { get; private set; } = string.Empty;

    public static string ChatModel => $"{ScriptedModelProvider.ChatModel}@main@{ScriptedModelProvider.ProviderId}";

    /// <summary>The chat model of the instance that answers every prompt with itself, through the real gateway.</summary>
    public static string EchoModel => $"{ScriptedModelProvider.ChatModel}@echo@{ScriptedModelProvider.ProviderId}";

    /// <summary>The embedding model of the scripted provider.</summary>
    public static string EmbeddingModel => $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}";

    /// <summary>What the gateway metered.</summary>
    public RecordingUsageSink Usage { get; } = new();

    /// <summary>The owner, whose key calls.</summary>
    public UserId Owner { get; private set; }

    public async ValueTask InitializeAsync()
    {
        var settings = new Dictionary<string, string?>(ScriptedCompletions.Settings)
        {
            ["PrismRag:Models:Gateway:UsageFlushInterval"] = "00:00:00.050",
            ["PrismRag:Plugins:Load:Enabled:6"] = PrismRag.Plugins.Nodes.NodesPlugin.PluginId,
        };
        _host = await ApiTestHost.StartAsync(
            server,
            new ApiTestHostOptions
            {
                Settings = settings,
                Plugins = [.. ScriptedCompletions.Plugins, typeof(PrismRag.Plugins.Nodes.NodesPlugin).Assembly],
                Configure = builder =>
                {
                    Script.Configure(builder);
                    builder.Services.AddSingleton<IUsageSink>(Usage);
                },
            },
            TestContext.Current.CancellationToken);
        using (var anonymous = Connect())
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new Generated.BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Owner" }, cancellationToken: TestContext.Current.CancellationToken);
        }

        using var owner = await SignedInAsync(Email);
        Team = (await owner.V1.Workspaces.PostAsync(new Generated.CreateWorkspaceRequest { Name = "OpenAI team" }, cancellationToken: TestContext.Current.CancellationToken))!.Id!;
        owner.Workspace = Team;
        await SendAsync(owner, HttpMethod.Post, "api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey });
        await SendAsync(owner, HttpMethod.Post, "api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = "echo", apiKey = ScriptedModelProvider.ValidKey, settings = new Dictionary<string, string> { ["mode"] = "echo" } });
        Owner = UserId.Parse((await owner.Http.GetFromJsonAsync<JsonElement>(new Uri("api/v1/me", UriKind.Relative), TestContext.Current.CancellationToken)).GetProperty("id").GetString()!);
        await SendAsync(owner, HttpMethod.Put, "api/v1/default-models/chat", new { model = ChatModel });
        await SendAsync(owner, HttpMethod.Put, "api/v1/default-models/embedding", new { model = $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}" });
        Assistant = (await SendAsync(owner, HttpMethod.Post, "api/v1/assistants", new { name = "Helper" })).GetProperty("id").GetString()!;
        KnowledgeAssistant = (await SendAsync(owner, HttpMethod.Post, "api/v1/assistants", new { name = "Handbook", datasets = new[] { DatasetId.New().ToString() } })).GetProperty("id").GetString()!;
        Key = (await SendAsync(owner, HttpMethod.Post, "api/v1/api-keys", new { name = "openai", scopes = new[] { "chat:use" } })).GetProperty("secret").GetString()!;
        AgentKey = (await SendAsync(owner, HttpMethod.Post, "api/v1/api-keys", new { name = "openai-agents", scopes = new[] { "chat:use", "agents:run" } })).GetProperty("secret").GetString()!;
        Agent = await PublishedAgentAsync(owner, "Greeter", "Hello from the agent.");
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    public PrismRagClient Connect() => PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, Transport = Host.CreateHandler(), MaxRetries = 0 });

    public async Task<PrismRagClient> SignedInAsync(string email, string? workspace = null)
    {
        var client = Connect();
        await client.V1.Auth.SignIn.PostAsync(new Generated.SignInRequest { Email = email, Password = ApiTestHost.Password }, cancellationToken: TestContext.Current.CancellationToken);
        client.Workspace = workspace;
        return client;
    }

    public Task<PrismRagClient> OwnerAsync() => SignedInAsync(Email, Team);

    /// <summary>A user who joins the team as an editor, signed in.</summary>
    public async Task<PrismRagClient> MemberAsync()
    {
        var email = $"member-{IdFactory.System.NewGuid():N}@example.com";
        using (var anonymous = Connect())
        {
            await anonymous.V1.Auth.Register.PostAsync(new Generated.RegisterRequest { Email = email, Password = ApiTestHost.Password, DisplayName = "Member" }, cancellationToken: TestContext.Current.CancellationToken);
        }

        using var owner = await OwnerAsync();
        var invitation = await owner.V1.Workspaces[Team].Invitations.PostAsync(new Generated.InviteMemberRequest { Email = email, Role = "editor" }, cancellationToken: TestContext.Current.CancellationToken);
        var member = await SignedInAsync(email);
        await member.V1.Invitations[Uri.UnescapeDataString(invitation!.Link!.Split("token=")[1])].Accept.PostAsync(cancellationToken: TestContext.Current.CancellationToken);
        member.Workspace = Team;
        return member;
    }

    /// <summary>An HTTP client that calls with the key, as an OpenAI client does.</summary>
    public HttpClient KeyClient(string? key = null)
    {
        var client = Host.App.GetTestClient();
        client.BaseAddress = Host.Address;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key ?? Key);
        return client;
    }

    public static async Task<JsonElement> SendAsync(PrismRagClient client, HttpMethod method, string path, object body)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = JsonContent.Create(body) };
        using var response = await client.Http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.IsSuccessStatusCode.Should().BeTrue(text);
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>An agent whose published version answers with the text given.</summary>
    public static async Task<string> PublishedAgentAsync(PrismRagClient owner, string name, string text)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var agent = (await SendAsync(owner, HttpMethod.Post, "api/v1/agents", new { name })).GetProperty("id").GetString()!;
        using var draft = await owner.Http.GetAsync(new Uri($"api/v1/agents/{agent}/draft", UriKind.Relative), TestContext.Current.CancellationToken);
        var canvas = new
        {
            schemaVersion = "1.0",
            kind = "agent",
            variables = new { },
            nodes = new object[] { new { id = "begin", type = "begin", config = new { mode = "conversational", inputs = Array.Empty<object>() } }, new { id = "say", type = "message", config = new { text } } },
            edges = new[] { new { from = "begin", to = "say" } },
        };
        using var save = new HttpRequestMessage(HttpMethod.Put, new Uri($"api/v1/agents/{agent}/draft", UriKind.Relative)) { Content = JsonContent.Create(new { canvas }) };
        save.Headers.IfMatch.Add(draft.Headers.ETag!);
        using (var saved = await owner.Http.SendAsync(save, TestContext.Current.CancellationToken))
        {
            saved.IsSuccessStatusCode.Should().BeTrue(await saved.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }

        await SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}:publish", new { });
        return agent;
    }

    /// <summary>Posts a chat completion request with the key and reads the answer.</summary>
    public async Task<(HttpStatusCode Status, string? ContentType, string Body)> ChatAsync(object request, string? key = null)
    {
        using var client = KeyClient(key);
        using var response = await client.PostAsJsonAsync(new Uri("openai/v1/chat/completions", UriKind.Relative), request, TestContext.Current.CancellationToken);
        return (response.StatusCode, response.Content.Headers.ContentType?.MediaType, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>The <c>data:</c> lines of a stream, as JSON, until <c>[DONE]</c>.</summary>
    public static IReadOnlyList<JsonElement> Chunks(string body, out bool done)
    {
        var lines = body.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Where(line => line.StartsWith("data: ", StringComparison.Ordinal)).Select(line => line[6..]).ToList();
        done = lines.Count > 0 && lines[^1] == "[DONE]";
        return [.. lines.Where(line => line != "[DONE]").Select(line => JsonDocument.Parse(line).RootElement.Clone())];
    }
}

/// <summary><c>POST /openai/v1/chat/completions</c> with an assistant as the model (FR-API-010).</summary>
[Trait("Category", "Component")]
[Collection(OpenAIDatabaseCollection.Name)]
public sealed class ChatCompletionsEndpointTests : IClassFixture<OpenAIHost>, IDisposable
{
    private readonly OpenAIHost _fixture;

    public ChatCompletionsEndpointTests(OpenAIHost fixture)
    {
        _fixture = fixture;
        fixture.Script.Reset();
    }

    public void Dispose() => _fixture.Script.Reset();

    private string Model => $"assistant/{_fixture.Assistant}";

    private void Leave() => _fixture.Script.Knowledge.Chunks = [ScriptedKnowledge.Chunk("c1", "Every employee has twenty five days of annual leave each year.")];

    [Fact]
    public async Task A_completion__has_the_openai_shape__with_its_usage()
    {
        _fixture.Script.Answer("Hello there.");

        var (status, contentType, body) = await _fixture.ChatAsync(new { model = Model, messages = new[] { new { role = "user", content = "Hi" } } });

        status.Should().Be(HttpStatusCode.OK, body);
        contentType.Should().Be("application/json");
        var completion = JsonDocument.Parse(body).RootElement;
        completion.GetProperty("id").GetString().Should().StartWith("chatcmpl-");
        completion.GetProperty("object").GetString().Should().Be("chat.completion");
        completion.GetProperty("model").GetString().Should().Be(Model);
        completion.GetProperty("created").GetInt64().Should().BePositive();
        var choice = completion.GetProperty("choices").EnumerateArray().Should().ContainSingle().Subject;
        choice.GetProperty("index").GetInt32().Should().Be(0);
        choice.GetProperty("message").GetProperty("role").GetString().Should().Be("assistant");
        choice.GetProperty("message").GetProperty("content").GetString().Should().Be("Hello there.");
        choice.GetProperty("finish_reason").GetString().Should().Be("stop");
        var usage = completion.GetProperty("usage");
        usage.GetProperty("total_tokens").GetInt64().Should().Be(usage.GetProperty("prompt_tokens").GetInt64() + usage.GetProperty("completion_tokens").GetInt64()).And.BePositive();
        completion.GetProperty("conversation_id").ValueKind.Should().Be(JsonValueKind.Null, "a request without a conversation is not stored");
    }

    [Fact]
    public async Task A_stream__is_chunks_from_the_role_to_the_finish_reason__then_done()
    {
        _fixture.Script.AnswerStreaming("Hello", " there", ".");

        var (status, contentType, body) = await _fixture.ChatAsync(new { model = Model, stream = true, stream_options = new { include_usage = true }, messages = new[] { new { role = "user", content = "Hi" } } });

        status.Should().Be(HttpStatusCode.OK, body);
        contentType.Should().Be("text/event-stream");
        var chunks = OpenAIHost.Chunks(body, out var done);
        done.Should().BeTrue();
        chunks.Should().OnlyContain(chunk => chunk.GetProperty("object").GetString() == "chat.completion.chunk");
        chunks.Select(chunk => chunk.GetProperty("id").GetString()).Distinct().Should().ContainSingle();
        chunks[0].GetProperty("choices")[0].GetProperty("delta").GetProperty("role").GetString().Should().Be("assistant");
        var text = string.Concat(chunks.Where(chunk => chunk.GetProperty("choices").GetArrayLength() > 0)
            .Select(chunk => chunk.GetProperty("choices")[0].GetProperty("delta"))
            .Where(delta => delta.TryGetProperty("content", out _))
            .Select(delta => delta.GetProperty("content").GetString()));
        text.Should().Be("Hello there.");
        var finished = chunks.Where(chunk => chunk.GetProperty("choices").GetArrayLength() > 0 && chunk.GetProperty("choices")[0].GetProperty("finish_reason").ValueKind == JsonValueKind.String).Should().ContainSingle().Subject;
        finished.GetProperty("choices")[0].GetProperty("finish_reason").GetString().Should().Be("stop");
        chunks[^1].GetProperty("choices").GetArrayLength().Should().Be(0, "the usage chunk comes last, without choices");
        chunks[^1].GetProperty("usage").GetProperty("completion_tokens").GetInt64().Should().BePositive();
    }

    [Fact]
    public async Task Citations__are_inline_markers_by_default__and_reference_adds_the_sources()
    {
        Leave();
        _fixture.Script.Answer("You have twenty five days of annual leave [ID:1].");
        var knowledge = $"assistant/{_fixture.KnowledgeAssistant}";

        var (_, _, plain) = await _fixture.ChatAsync(new { model = knowledge, messages = new[] { new { role = "user", content = "How much leave?" } } });
        Leave();
        _fixture.Script.AnswerStreaming("You have twenty five days ", "of annual leave [ID", ":1].");
        var (_, _, streamed) = await _fixture.ChatAsync(new { model = knowledge, stream = true, reference = true, messages = new[] { new { role = "user", content = "How much leave?" } } });

        var completion = JsonDocument.Parse(plain).RootElement;
        completion.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString().Should().Be("You have twenty five days of annual leave [1].");
        completion.TryGetProperty("reference", out _).Should().BeFalse("the sources are given when asked for");
        var chunks = OpenAIHost.Chunks(streamed, out _);
        var text = string.Concat(chunks.Where(chunk => chunk.GetProperty("choices").GetArrayLength() > 0 && chunk.GetProperty("choices")[0].GetProperty("delta").TryGetProperty("content", out _))
            .Select(chunk => chunk.GetProperty("choices")[0].GetProperty("delta").GetProperty("content").GetString()));
        text.Should().Be("You have twenty five days of annual leave [1].", "a marker split over chunks is written whole");
        var reference = chunks.Single(chunk => chunk.TryGetProperty("reference", out _)).GetProperty("reference");
        reference.GetProperty("sources").EnumerateArray().Should().ContainSingle().Which.GetProperty("chunkId").GetString().Should().Be("c1");
        reference.GetProperty("citations").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task Earlier_messages__are_the_history__and_a_conversation_id_continues_the_stored_one()
    {
        var first = _fixture.Script.Answer("Paris.");
        var (_, _, stateless) = await _fixture.ChatAsync(new
        {
            model = Model,
            messages = new object[] { new { role = "system", content = "Ignored." }, new { role = "user", content = "Capital of France?" }, new { role = "assistant", content = "It is Paris." }, new { role = "user", content = "Its population?" } },
        });
        using var owner = await _fixture.OwnerAsync();
        var conversation = (await OpenAIHost.SendAsync(owner, HttpMethod.Post, $"api/v1/assistants/{_fixture.Assistant}/conversations", new { })).GetProperty("id").GetString();
        _fixture.Script.Answer("Stored answer.");
        await _fixture.ChatAsync(new { model = Model, conversation_id = conversation, messages = new[] { new { role = "user", content = "Stored question?" } } });
        var follow = _fixture.Script.Answer("Follow-up answer.");

        var (_, _, continued) = await _fixture.ChatAsync(new { model = Model, conversation_id = conversation, messages = new[] { new { role = "user", content = "Ignored history." }, new { role = "assistant", content = "Ignored." }, new { role = "user", content = "And then?" } } });

        JsonDocument.Parse(stateless).RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString().Should().Be("Paris.");
        first.Requests[0].Messages.Select(message => message.Text).Should().ContainInOrder("Capital of France?", "It is Paris.", "Its population?").And.NotContain("Ignored.");
        follow.Requests[0].Messages.Select(message => message.Text).Should().ContainInOrder("Stored question?", "Stored answer.", "And then?").And.NotContain("Ignored history.");
        JsonDocument.Parse(continued).RootElement.GetProperty("conversation_id").GetString().Should().Be(conversation);
    }

    [Fact]
    public async Task An_unknown_model__an_assistant_of_another_member__and_an_unknown_conversation__are_404_in_the_openai_shape()
    {
        using var member = await _fixture.MemberAsync();
        var theirs = (await OpenAIHost.SendAsync(member, HttpMethod.Post, "api/v1/assistants", new { name = "Theirs" })).GetProperty("id").GetString();

        var answers = new[]
        {
            await _fixture.ChatAsync(new { model = "gpt-4o", messages = new[] { new { role = "user", content = "Hi" } } }),
            await _fixture.ChatAsync(new { model = $"assistant/{theirs}", messages = new[] { new { role = "user", content = "Hi" } } }),
            await _fixture.ChatAsync(new { model = Model, conversation_id = "not-an-id", messages = new[] { new { role = "user", content = "Hi" } } }),
        };

        answers.Should().OnlyContain(answer => answer.Status == HttpStatusCode.NotFound);
        var error = JsonDocument.Parse(answers[0].Body).RootElement.GetProperty("error");
        error.GetProperty("code").GetString().Should().Be("model_not_found");
        error.GetProperty("type").GetString().Should().Be("not_found_error");
        error.GetProperty("param").GetString().Should().Be("model");
        error.GetProperty("message").GetString().Should().Contain("gpt-4o");
        JsonDocument.Parse(answers[1].Body).RootElement.GetProperty("error").GetProperty("code").GetString().Should().Be("model_not_found");
    }

    [Fact]
    public async Task An_unknown_field__is_400_listing_the_extension_fields__and_a_malformed_request_is_400()
    {
        var (status, _, body) = await _fixture.ChatAsync(new { model = Model, temperatur = 0.2, messages = new[] { new { role = "user", content = "Hi" } } });
        var answers = new[]
        {
            await _fixture.ChatAsync(new { model = Model, messages = Array.Empty<object>() }),
            await _fixture.ChatAsync(new { model = Model, messages = new[] { new { role = "assistant", content = "Last" } } }),
            await _fixture.ChatAsync(new { model = Model, n = 2, messages = new[] { new { role = "user", content = "Hi" } } }),
            await _fixture.ChatAsync(new { model = Model, tools = new[] { new { type = "function" } }, messages = new[] { new { role = "user", content = "Hi" } } }),
            await _fixture.ChatAsync(new { model = Model, temperature = 5, messages = new[] { new { role = "user", content = "Hi" } } }),
            await _fixture.ChatAsync(new { model = Model, variables = new { role = 1 }, messages = new[] { new { role = "user", content = "Hi" } } }),
            await _fixture.ChatAsync(new { model = Model, messages = new[] { new { role = "tool", content = "x" } } }),
        };
        using var client = _fixture.KeyClient();
        using var broken = await client.PostAsync(new Uri("openai/v1/chat/completions", UriKind.Relative), new StringContent("{not json", Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);
        using var array = await client.PostAsync(new Uri("openai/v1/chat/completions", UriKind.Relative), new StringContent("[]", Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);

        status.Should().Be(HttpStatusCode.BadRequest);
        var error = JsonDocument.Parse(body).RootElement.GetProperty("error");
        error.GetProperty("message").GetString().Should().Contain("temperatur").And.Contain("conversation_id").And.Contain("reference").And.Contain("variables");
        error.GetProperty("type").GetString().Should().Be("invalid_request_error");
        error.GetProperty("param").GetString().Should().Be("temperatur");
        answers.Should().OnlyContain(answer => answer.Status == HttpStatusCode.BadRequest && answer.Body.Contains("\"error\"", StringComparison.Ordinal));
        broken.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        array.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Sampling_parameters__and_variables__reach_the_answer()
    {
        using var owner = await _fixture.OwnerAsync();
        var assistant = (await OpenAIHost.SendAsync(owner, HttpMethod.Post, "api/v1/assistants", new { name = "Role play", systemPrompt = "You are {role}.", variables = new[] { new { key = "role", optional = false } } })).GetProperty("id").GetString();
        var client = _fixture.Script.Answer("Ahoy.");

        var (status, _, body) = await _fixture.ChatAsync(new { model = $"assistant/{assistant}", temperature = 1.5, top_p = 0.5, max_tokens = 64, presence_penalty = 1, frequency_penalty = -1, variables = new { role = "a pirate" }, messages = new[] { new { role = "user", content = "Hi" } } });
        var (missing, _, missingBody) = await _fixture.ChatAsync(new { model = $"assistant/{assistant}", messages = new[] { new { role = "user", content = "Hi" } } });

        status.Should().Be(HttpStatusCode.OK, body);
        var options = client.Requests[0].Options!;
        options.Temperature.Should().Be(1.5f);
        options.TopP.Should().Be(0.5f);
        options.MaxOutputTokens.Should().Be(64);
        options.PresencePenalty.Should().Be(1f);
        options.FrequencyPenalty.Should().Be(-1f);
        (options.Instructions + string.Concat(client.Requests[0].Messages.Select(message => message.Text))).Should().Contain("You are a pirate.");
        missing.Should().Be(HttpStatusCode.BadRequest);
        JsonDocument.Parse(missingBody).RootElement.GetProperty("error").GetProperty("param").GetString().Should().Be("variables.role");
    }

    [Fact]
    public async Task A_key_without_chat_use__is_refused_in_the_openai_shape()
    {
        using var owner = await _fixture.OwnerAsync();
        var reader = (await OpenAIHost.SendAsync(owner, HttpMethod.Post, "api/v1/api-keys", new { name = "reader", scopes = new[] { "datasets:read" } })).GetProperty("secret").GetString();

        var (status, _, body) = await _fixture.ChatAsync(new { model = Model, messages = new[] { new { role = "user", content = "Hi" } } }, reader);

        status.Should().Be(HttpStatusCode.Forbidden);
        JsonDocument.Parse(body).RootElement.GetProperty("error").GetProperty("type").GetString().Should().Be("permission_error");
    }

    [Fact]
    public async Task A_failing_model__is_an_error_in_the_openai_shape__streamed_or_not()
    {
        _fixture.Script.Chats.Enqueue(new ScriptedChatClient().Throw(new PrismRag.Abstractions.Errors.TransientPortException("Down.")));
        _fixture.Script.Chats.Enqueue(new ScriptedChatClient().Throw(new PrismRag.Abstractions.Errors.TransientPortException("Down.")));

        var (status, _, body) = await _fixture.ChatAsync(new { model = Model, messages = new[] { new { role = "user", content = "Hi" } } });
        var (_, _, streamed) = await _fixture.ChatAsync(new { model = Model, stream = true, messages = new[] { new { role = "user", content = "Hi" } } });

        ((int)status).Should().BeGreaterThanOrEqualTo(400);
        JsonDocument.Parse(body).RootElement.TryGetProperty("error", out _).Should().BeTrue(body);
        OpenAIHost.Chunks(streamed, out var done).Any(chunk => chunk.TryGetProperty("error", out _)).Should().BeTrue(streamed);
        done.Should().BeTrue();
    }
}

/// <summary><c>GET /openai/v1/models</c>: the assistants the caller may use.</summary>
[Trait("Category", "Component")]
[Collection(OpenAIDatabaseCollection.Name)]
public sealed class ModelsEndpointTests(OpenAIHost fixture) : IClassFixture<OpenAIHost>
{
    [Fact]
    public async Task The_list__has_the_callers_own_assistants__and_the_workspaces_chat_and_embedding_models()
    {
        using var member = await fixture.MemberAsync();
        await OpenAIHost.SendAsync(member, HttpMethod.Post, "api/v1/assistants", new { name = "Not yours" });
        using var client = fixture.KeyClient();

        var list = await client.GetFromJsonAsync<JsonElement>(new Uri("openai/v1/models", UriKind.Relative), TestContext.Current.CancellationToken);

        list.GetProperty("object").GetString().Should().Be("list");
        var models = list.GetProperty("data").EnumerateArray().ToList();
        var assistants = models.Where(model => model.GetProperty("id").GetString()!.StartsWith("assistant/", StringComparison.Ordinal)).ToList();
        assistants.Select(model => model.GetProperty("id").GetString()).Should().BeEquivalentTo($"assistant/{fixture.Assistant}", $"assistant/{fixture.KnowledgeAssistant}");
        assistants.Should().OnlyContain(model => model.GetProperty("object").GetString() == "model" && model.GetProperty("owned_by").GetString() == "prismrag");
        models.Select(model => model.GetProperty("name").GetString()).Should().NotContain("Not yours");
        models.Select(model => model.GetProperty("id").GetString()).Should().Contain([OpenAIHost.ChatModel, OpenAIHost.EmbeddingModel, OpenAIHost.EchoModel]);
        models.Single(model => model.GetProperty("id").GetString() == OpenAIHost.ChatModel).GetProperty("owned_by").GetString().Should().Be(ScriptedModelProvider.ProviderId);
        models.Should().NotContain(model => model.GetProperty("id").GetString()!.StartsWith("agent/", StringComparison.Ordinal), "the key has no agents:run");
    }

    [Fact]
    public async Task A_key_limited_to_one_assistant__lists_and_answers_as_that_one_only()
    {
        // Journey J4 found the OpenAI-compatible routes answering with any of the owner's assistants for such a key.
        string key;
        using (var owner = await fixture.OwnerAsync())
        {
            key = (await OpenAIHost.SendAsync(owner, HttpMethod.Post, "api/v1/api-keys", new { name = "one assistant", scopes = new[] { "chat:use" }, resourceScope = new[] { $"assistant:{fixture.Assistant}" } })).GetProperty("secret").GetString()!;
        }

        using var client = fixture.KeyClient(key);
        var list = await client.GetFromJsonAsync<JsonElement>(new Uri("openai/v1/models", UriKind.Relative), TestContext.Current.CancellationToken);
        fixture.Script.Reset();
        fixture.Script.Answer("Hello.");
        var (refused, _, body) = await fixture.ChatAsync(new { model = $"assistant/{fixture.KnowledgeAssistant}", messages = new[] { new { role = "user", content = "Hi" } } }, key);
        var (answered, _, _) = await fixture.ChatAsync(new { model = $"assistant/{fixture.Assistant}", messages = new[] { new { role = "user", content = "Hi" } } }, key);
        fixture.Script.Reset();

        list.GetProperty("data").EnumerateArray().Select(model => model.GetProperty("id").GetString()).Where(id => id!.StartsWith("assistant/", StringComparison.Ordinal))
            .Should().Equal($"assistant/{fixture.Assistant}");
        refused.Should().Be(HttpStatusCode.NotFound, body);
        JsonDocument.Parse(body).RootElement.GetProperty("error").GetProperty("code").GetString().Should().Be("model_not_found");
        answered.Should().Be(HttpStatusCode.OK);
    }
}

/// <summary>The official OpenAI .NET client against <c>/openai/v1</c> (exit criterion 4 of Phase 4), with a scripted model.</summary>
[Trait("Category", "E2E")]
[Trait("Smoke", "true")]
[Collection(OpenAIDatabaseCollection.Name)]
public sealed class OpenAIClientCompatibilityTests : IClassFixture<OpenAIHost>, IDisposable
{
    private readonly OpenAIHost _fixture;

    public OpenAIClientCompatibilityTests(OpenAIHost fixture)
    {
        _fixture = fixture;
        fixture.Script.Reset();
    }

    public void Dispose() => _fixture.Script.Reset();

    private ChatClient Client(string assistant) => Client($"assistant/{assistant}", _fixture.Key);

    private ChatClient Client(string model, string key) => new(
        model,
        new ApiKeyCredential(key),
        new OpenAIClientOptions
        {
            Endpoint = new Uri(_fixture.Host.Address, "openai/v1"),
            Transport = new HttpClientPipelineTransport(_fixture.Host.App.GetTestClient()),
            RetryPolicy = new ClientRetryPolicy(0),
        });

    [Fact]
    public async Task The_official_client__completes_a_chat()
    {
        _fixture.Script.Answer("Hello from the assistant.");

        ChatCompletion completion = await Client(_fixture.Assistant).CompleteChatAsync([new UserChatMessage("Hi")], cancellationToken: TestContext.Current.CancellationToken);

        completion.Content[0].Text.Should().Be("Hello from the assistant.");
        completion.Role.Should().Be(ChatMessageRole.Assistant);
        completion.FinishReason.Should().Be(ChatFinishReason.Stop);
        completion.Usage.TotalTokenCount.Should().BePositive();
        completion.Model.Should().Be($"assistant/{_fixture.Assistant}");
    }

    [Fact]
    public async Task The_official_client__completes_a_streamed_chat_with_citations()
    {
        _fixture.Script.Knowledge.Chunks = [ScriptedKnowledge.Chunk("c1", "Every employee has twenty five days of annual leave each year.")];
        _fixture.Script.AnswerStreaming("You have twenty five ", "days of annual leave [ID:1].");
        var text = new StringBuilder();
        ChatFinishReason? finish = null;

        await foreach (var update in Client(_fixture.KnowledgeAssistant).CompleteChatStreamingAsync([new SystemChatMessage("Be brief."), new UserChatMessage("How much leave do I get?")], new ChatCompletionOptions { Temperature = 0.2f }, TestContext.Current.CancellationToken))
        {
            foreach (var part in update.ContentUpdate)
            {
                text.Append(part.Text);
            }

            finish = update.FinishReason ?? finish;
        }

        text.ToString().Should().Be("You have twenty five days of annual leave [1].");
        finish.Should().Be(ChatFinishReason.Stop);
    }
}

/// <summary>The official OpenAI .NET client against a published agent (FR-API-010).</summary>
[Trait("Category", "E2E")]
[Collection(OpenAIDatabaseCollection.Name)]
public sealed class OpenAIClientAgentCompatibilityTests(OpenAIHost fixture) : IClassFixture<OpenAIHost>
{
    [Fact]
    public async Task The_official_client__streams_an_agent_answer()
    {
        var client = new ChatClient(
            $"agent/{fixture.Agent}",
            new ApiKeyCredential(fixture.AgentKey),
            new OpenAIClientOptions
            {
                Endpoint = new Uri(fixture.Host.Address, "openai/v1"),
                Transport = new HttpClientPipelineTransport(fixture.Host.App.GetTestClient()),
                RetryPolicy = new ClientRetryPolicy(0),
            });
        var text = new StringBuilder();
        ChatFinishReason? finish = null;

        await foreach (var update in client.CompleteChatStreamingAsync([new UserChatMessage("Hi")], cancellationToken: TestContext.Current.CancellationToken))
        {
            foreach (var part in update.ContentUpdate)
            {
                text.Append(part.Text);
            }

            finish = update.FinishReason ?? finish;
        }

        ChatCompletion whole = await client.CompleteChatAsync([new UserChatMessage("Again")], cancellationToken: TestContext.Current.CancellationToken);

        text.ToString().Should().Be("Hello from the agent.");
        finish.Should().Be(ChatFinishReason.Stop);
        whole.Content[0].Text.Should().Be("Hello from the agent.");
        whole.Model.Should().Be($"agent/{fixture.Agent}");
    }
}
