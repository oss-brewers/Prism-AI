using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using PrismRag.Client;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Tests;

/// <summary>The Responses-style endpoint for published agents (FR-API-011): a run as a response with its output items.</summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class ResponsesEndpointTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_run__is_a_completed_response__whose_message_item_holds_the_answer()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("Hello from the agent."));
        using var client = await KeyAsync(owner, "chat:use", "agents:run");

        var (status, body) = await RespondAsync(client, new { model = $"agent/{agent}", input = "Hi" });
        var response = JsonDocument.Parse(body).RootElement;

        status.Should().Be(HttpStatusCode.OK, body);
        response.GetProperty("object").GetString().Should().Be("response");
        response.GetProperty("status").GetString().Should().Be("completed");
        response.GetProperty("model").GetString().Should().Be($"agent/{agent}");
        var message = response.GetProperty("output").EnumerateArray().Single(item => item.GetProperty("type").GetString() == "message");
        message.GetProperty("role").GetString().Should().Be("assistant");
        message.GetProperty("content")[0].GetProperty("type").GetString().Should().Be("output_text");
        message.GetProperty("content")[0].GetProperty("text").GetString().Should().Be("Hello from the agent.");
        response.GetProperty("conversation_id").GetString().Should().NotBeNullOrEmpty();
        response.GetProperty("run_id").GetString().Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task A_streamed_run__sends_created__the_text_deltas__the_items__and_completed__then_done()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("Streamed answer."));
        using var client = await KeyAsync(owner, "chat:use", "agents:run");

        var (status, body) = await RespondAsync(client, new { model = $"agent/{agent}", input = new[] { new { role = "user", content = new[] { new { type = "input_text", text = "Hi" } } } }, stream = true });
        var events = Events(body, out var done);

        status.Should().Be(HttpStatusCode.OK, body);
        done.Should().BeTrue();
        var types = events.Select(e => e.GetProperty("type").GetString()).ToList();
        types.First().Should().Be("response.created");
        types.Last().Should().Be("response.completed");
        types.Should().ContainInOrder("response.created", "response.output_item.added", "response.output_text.delta", "response.output_text.done", "response.output_item.done", "response.completed");
        string.Concat(events.Where(e => e.GetProperty("type").GetString() == "response.output_text.delta").Select(e => e.GetProperty("delta").GetString())).Should().Be("Streamed answer.");
        events.Select(e => e.GetProperty("sequence_number").GetInt32()).Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task A_conversation_id__continues_the_callers_session()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("Noted."));
        using var client = await KeyAsync(owner, "chat:use", "agents:run");

        var (_, first) = await RespondAsync(client, new { model = $"agent/{agent}", input = "First" });
        var session = JsonDocument.Parse(first).RootElement.GetProperty("conversation_id").GetString();
        var (status, second) = await RespondAsync(client, new { model = $"agent/{agent}", input = "Second", conversation_id = session });

        status.Should().Be(HttpStatusCode.OK, second);
        JsonDocument.Parse(second).RootElement.GetProperty("conversation_id").GetString().Should().Be(session);
    }

    [Fact]
    public async Task A_model_that_is_not_an_agent__tools__no_question__and_an_unknown_field__are_refused_in_the_openai_shape()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("x"));
        var draft = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("x"), publish: false);
        using var client = await KeyAsync(owner, "chat:use", "agents:run");
        using var chatOnly = await KeyAsync(owner, "chat:use");

        var (model, modelBody) = await RespondAsync(client, new { model = AgentsHost.ChatModel, input = "Hi" });
        var (unpublished, _) = await RespondAsync(client, new { model = $"agent/{draft}", input = "Hi" });
        var (tools, _) = await RespondAsync(client, new { model = $"agent/{agent}", input = "Hi", tools = new[] { new { type = "function", name = "f" } } });
        var (noQuestion, _) = await RespondAsync(client, new { model = $"agent/{agent}", input = new[] { new { role = "assistant", content = "Hi" } } });
        var (unknown, unknownBody) = await RespondAsync(client, new { model = $"agent/{agent}", input = "Hi", colour = "blue" });
        var (withoutScope, _) = await RespondAsync(chatOnly, new { model = $"agent/{agent}", input = "Hi" });

        model.Should().Be(HttpStatusCode.NotFound);
        JsonDocument.Parse(modelBody).RootElement.GetProperty("error").GetProperty("param").GetString().Should().Be("model");
        unpublished.Should().Be(HttpStatusCode.NotFound);
        tools.Should().Be(HttpStatusCode.BadRequest);
        noQuestion.Should().Be(HttpStatusCode.BadRequest);
        unknown.Should().Be(HttpStatusCode.BadRequest);
        JsonDocument.Parse(unknownBody).RootElement.GetProperty("error").GetProperty("param").GetString().Should().Be("colour");
        withoutScope.Should().Be(HttpStatusCode.Forbidden);
    }

    private async Task<PrismRagClient> KeyAsync(PrismRagClient owner, params string[] scopes)
    {
        var (status, body, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/api-keys", new { name = $"responses-{IdFactory.System.NewGuid():N}", scopes });
        status.Should().Be(HttpStatusCode.Created, body.ToString());
        var client = fixture.Connect();
        client.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.GetProperty("secret").GetString());
        return client;
    }

    private static async Task<(HttpStatusCode Status, string Body)> RespondAsync(PrismRagClient client, object request)
    {
        using var response = await client.Http.PostAsJsonAsync(new Uri("openai/v1/responses", UriKind.Relative), request, Cancellation);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Cancellation));
    }

    private static List<JsonElement> Events(string body, out bool done)
    {
        var lines = body.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Where(line => line.StartsWith("data: ", StringComparison.Ordinal)).Select(line => line[6..]).ToList();
        done = lines.Count > 0 && lines[^1] == "[DONE]";
        return [.. lines.Where(line => line != "[DONE]").Select(line => JsonDocument.Parse(line).RootElement.Clone())];
    }
}
