using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using PrismRag.Client;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Tests;

/// <summary>A published agent behind the OpenAI-compatible API, as <c>agent/{id}</c> (FR-API-010).</summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class AgentCompletionAdapterTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_agent_run__streams_as_chunks__from_the_role_to_the_finish_reason__then_done()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("Hello from the agent."));
        using var client = await KeyAsync(owner, "chat:use", "agents:run");

        var (status, body) = await ChatAsync(client, new { model = $"agent/{agent}", messages = new[] { new { role = "user", content = "Hi" } }, stream = true, stream_options = new { include_usage = true } });
        var chunks = Chunks(body, out var done);

        status.Should().Be(HttpStatusCode.OK, body);
        done.Should().BeTrue();
        chunks[0].GetProperty("choices")[0].GetProperty("delta").GetProperty("role").GetString().Should().Be("assistant");
        string.Concat(chunks.Where(chunk => chunk.GetProperty("choices").GetArrayLength() > 0 && chunk.GetProperty("choices")[0].GetProperty("delta").TryGetProperty("content", out _))
            .Select(chunk => chunk.GetProperty("choices")[0].GetProperty("delta").GetProperty("content").GetString())).Should().Be("Hello from the agent.");
        var last = chunks.Last(chunk => chunk.GetProperty("choices").GetArrayLength() > 0);
        last.GetProperty("choices")[0].GetProperty("finish_reason").GetString().Should().Be("stop");
        last.GetProperty("conversation_id").GetString().Should().NotBeNullOrEmpty();
        last.GetProperty("run_id").GetString().Should().NotBeNullOrEmpty();
        chunks[^1].GetProperty("usage").GetProperty("total_tokens").GetInt64().Should().Be(0);
        chunks.Should().OnlyContain(chunk => chunk.GetProperty("model").GetString() == $"agent/{agent}");
    }

    [Fact]
    public async Task A_conversation_id__continues_the_callers_session()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("Noted."));
        using var client = await KeyAsync(owner, "chat:use", "agents:run");

        var (_, first) = await ChatAsync(client, new { model = $"agent/{agent}", messages = new[] { new { role = "user", content = "First" } } });
        var session = JsonDocument.Parse(first).RootElement.GetProperty("conversation_id").GetString();
        var (status, second) = await ChatAsync(client, new { model = $"agent/{agent}", messages = new[] { new { role = "user", content = "Second" } }, conversation_id = session });
        var (_, detail, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/sessions/{session}");

        status.Should().Be(HttpStatusCode.OK, second);
        var answer = JsonDocument.Parse(second).RootElement;
        answer.GetProperty("object").GetString().Should().Be("chat.completion");
        answer.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString().Should().Be("Noted.");
        answer.GetProperty("conversation_id").GetString().Should().Be(session);
        detail.GetProperty("messages").EnumerateArray().Select(message => message.GetProperty("content").GetString()).Should().Equal("First", "Noted.", "Second", "Noted.");
    }

    [Fact]
    public async Task A_run_that_waits__ends_with_a_message_saying_so__and_the_request_to_answer()
    {
        using var owner = await fixture.OwnerAsync();
        var canvas = RunCanvases.Of(
            [RunCanvases.Begin(), RunCanvases.Node("ask", "test.ask", new { prompt = "Which colour?" }), RunCanvases.Node("say", "test.say", new { text = "You chose {{ask.answer}}" })],
            [RunCanvases.Edge("begin", "ask"), RunCanvases.Edge("ask", "say")]);
        var agent = await AgentsHost.PublishedAgentAsync(owner, canvas);
        using var client = await KeyAsync(owner, "chat:use", "agents:run");

        var (status, body) = await ChatAsync(client, new { model = $"agent/{agent}", messages = new[] { new { role = "user", content = "Start" } } });
        var answer = JsonDocument.Parse(body).RootElement;
        var pending = answer.GetProperty("pending_request");
        var run = pending.GetProperty("run_id").GetString();
        var reply = await AgentsHost.StreamAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs/{run}/responses", new { requestId = pending.GetProperty("request_id").GetString(), payload = "blue" });
        var (_, streamed) = await ChatAsync(client, new { model = $"agent/{agent}", messages = new[] { new { role = "user", content = "Again" } }, stream = true });
        var last = Chunks(streamed, out _).Last(chunk => chunk.GetProperty("choices").GetArrayLength() > 0);

        status.Should().Be(HttpStatusCode.OK, body);
        answer.GetProperty("choices")[0].GetProperty("finish_reason").GetString().Should().Be("stop");
        answer.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString().Should().Contain("Which colour?").And.Contain(pending.GetProperty("request_id").GetString());
        pending.GetProperty("kind").GetString().Should().Be("input");
        pending.GetProperty("node_id").GetString().Should().Be("ask");
        answer.GetProperty("run_id").GetString().Should().Be(run);
        reply.Status.Should().Be(HttpStatusCode.OK, reply.Text);
        reply.Content.Should().Be("You chose blue");
        last.GetProperty("pending_request").GetProperty("request_id").GetString().Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task An_unpublished_agent__another_members_agent__and_an_unknown_session__are_404__and_a_key_without_agents_run_is_403()
    {
        using var owner = await fixture.OwnerAsync();
        var draft = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("x"), publish: false);
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("x"));
        using var member = await fixture.MemberAsync("editor");
        var other = await AgentsHost.PublishedAgentAsync(member, RunCanvases.Saying("x"));
        using var client = await KeyAsync(owner, "chat:use", "agents:run");
        using var chatOnly = await KeyAsync(owner, "chat:use");
        var messages = new[] { new { role = "user", content = "Hi" } };

        var (unpublished, unpublishedBody) = await ChatAsync(client, new { model = $"agent/{draft}", messages });
        var (someoneElses, _) = await ChatAsync(client, new { model = $"agent/{other}", messages });
        var (unknownSession, sessionBody) = await ChatAsync(client, new { model = $"agent/{agent}", messages, conversation_id = IdFactory.System.NewGuid().ToString() });
        var (badSession, _) = await ChatAsync(client, new { model = $"agent/{agent}", messages, conversation_id = "not-a-session" });
        var (withoutScope, scopeBody) = await ChatAsync(chatOnly, new { model = $"agent/{agent}", messages });
        var (tools, _) = await ChatAsync(client, new { model = $"agent/{agent}", messages, tools = new[] { new { type = "function", function = new { name = "f" } } } });
        var (choices, _) = await ChatAsync(client, new { model = $"agent/{agent}", messages, n = 2 });
        var (noQuestion, _) = await ChatAsync(client, new { model = $"agent/{agent}", messages = new[] { new { role = "assistant", content = "Hi" } } });

        unpublished.Should().Be(HttpStatusCode.NotFound);
        JsonDocument.Parse(unpublishedBody).RootElement.GetProperty("error").GetProperty("code").GetString().Should().Be("model_not_found");
        someoneElses.Should().Be(HttpStatusCode.NotFound);
        unknownSession.Should().Be(HttpStatusCode.NotFound);
        JsonDocument.Parse(sessionBody).RootElement.GetProperty("error").GetProperty("code").GetString().Should().Be("agent.session_not_found");
        badSession.Should().Be(HttpStatusCode.NotFound);
        withoutScope.Should().Be(HttpStatusCode.Forbidden, scopeBody);
        JsonDocument.Parse(scopeBody).RootElement.GetProperty("error").GetProperty("type").GetString().Should().Be("permission_error");
        tools.Should().Be(HttpStatusCode.BadRequest);
        choices.Should().Be(HttpStatusCode.BadRequest);
        noQuestion.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_models__list_the_published_agents_the_key_may_run__and_none_without_agents_run()
    {
        using var owner = await fixture.OwnerAsync();
        var draft = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("x"), publish: false);
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("x"));
        using var client = await KeyAsync(owner, "chat:use", "agents:run");
        using var chatOnly = await KeyAsync(owner, "chat:use");

        var ids = await ModelsAsync(client);
        var withoutScope = await ModelsAsync(chatOnly);

        ids.Should().Contain($"agent/{agent}").And.NotContain($"agent/{draft}");
        ids.Should().Contain(AgentsHost.EmbeddingModel, "the workspace's models are listed beside its agents");
        withoutScope.Should().NotContain(id => id.StartsWith("agent/", StringComparison.Ordinal));
    }

    private async Task<PrismRagClient> KeyAsync(PrismRagClient owner, params string[] scopes)
    {
        var (status, body, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/api-keys", new { name = $"openai-{IdFactory.System.NewGuid():N}", scopes });
        status.Should().Be(HttpStatusCode.Created, body.ToString());
        var client = fixture.Connect();
        client.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.GetProperty("secret").GetString());
        return client;
    }

    private static async Task<(HttpStatusCode Status, string Body)> ChatAsync(PrismRagClient client, object request)
    {
        using var response = await client.Http.PostAsJsonAsync(new Uri("openai/v1/chat/completions", UriKind.Relative), request, Cancellation);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Cancellation));
    }

    private static async Task<IReadOnlyList<string>> ModelsAsync(PrismRagClient client)
    {
        using var response = await client.Http.GetAsync(new Uri("openai/v1/models", UriKind.Relative), Cancellation);
        var text = await response.Content.ReadAsStringAsync(Cancellation);
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        return [.. JsonDocument.Parse(text).RootElement.GetProperty("data").EnumerateArray().Select(model => model.GetProperty("id").GetString()!)];
    }

    private static List<JsonElement> Chunks(string body, out bool done)
    {
        var lines = body.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Where(line => line.StartsWith("data: ", StringComparison.Ordinal)).Select(line => line[6..]).ToList();
        done = lines.Count > 0 && lines[^1] == "[DONE]";
        return [.. lines.Where(line => line != "[DONE]").Select(line => JsonDocument.Parse(line).RootElement.Clone())];
    }
}
