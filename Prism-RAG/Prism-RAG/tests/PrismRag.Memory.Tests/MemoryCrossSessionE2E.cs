using System.Net;
using System.Text.Json;
using PrismRag.Testing.Models;

namespace PrismRag.Memory.Tests;

/// <summary>
/// An agent with a memory (exit criterion 3 of Phase 7; FR-MEM-006, FR-MEM-007): in one session the user states a
/// preference; the exchange is kept and its fact extracted in the background; in a new session the agent is given that
/// fact with the user's question and answers with it. The nodes, the memory, the extraction job and the search are the
/// product's; the chat model is scripted.
/// </summary>
[Trait("Category", "E2E")]
public sealed class MemoryCrossSessionE2E(MemoryApiHost host) : IClassFixture<MemoryApiHost>
{
    private static string Canvas(string memory) => JsonSerializer.Serialize(new
    {
        schemaVersion = "1.0",
        kind = "agent",
        variables = new { },
        nodes = new object[]
        {
            new { id = "begin", type = "begin", config = new { mode = "conversational" } },
            new { id = "assistant", type = "agent", config = new { systemPrompt = "You are a concierge.", memory = new[] { memory }, history = false } },
        },
        edges = new[] { new { from = "begin", to = "assistant" } },
    });

    // What the model was given: its instructions and its messages.
    private static string Prompt(ScriptedChatRequest request) => request.Options?.Instructions + "\n" + string.Join("\n", request.Messages.Select(message => message.Text));

    [Fact]
    public async Task An_agent_learns_a_preference_in_one_session__and_uses_it_in_a_later_one()
    {
        using var owner = await host.OwnerAsync();
        var (created, memory) = await MemoryApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/memories", new { name = "Guests", isolation = "per_user" });
        created.Should().Be(HttpStatusCode.Created, memory.ToString());
        var memoryId = memory.GetProperty("id").GetString()!;
        var (_, agent) = await MemoryApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/agents", new { name = "Concierge" });
        var agentId = agent.GetProperty("id").GetString()!;
        var (_, _, etag) = await MemoryApiHost.SendWithTagAsync(owner, HttpMethod.Get, $"api/v1/agents/{agentId}/draft");
        var (saved, draft, _) = await MemoryApiHost.SendWithTagAsync(owner, HttpMethod.Put, $"api/v1/agents/{agentId}/draft", $$"""{"canvas":{{Canvas(memoryId)}}}""", etag);
        saved.Should().Be(HttpStatusCode.OK, draft.ToString());
        (await MemoryApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agentId}:publish", new { })).Status.Should().Be(HttpStatusCode.Created);

        // Session one: the agent answers; then the extraction finds the preference.
        var first = host.Script.Answer("Noted: green tea in the afternoon.");
        var extraction = new ScriptedChatClient().Reply("""{"items":[{"content":"The user prefers green tea in the afternoon.","sources":[1],"at":null,"validFrom":null,"validTo":null}]}""");
        host.Script.Chats.Enqueue(extraction);
        var (ran, run) = await MemoryApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agentId}/runs", new { query = "In the afternoon I always prefer green tea.", stream = false });
        ran.Should().Be(HttpStatusCode.OK, run.ToString());
        var session = run.GetProperty("session").GetString();
        await MemoryApiHost.WaitForAsync(owner, $"api/v1/memories/{memoryId}/items", body => body.GetProperty("items").GetArrayLength() == 1, "the extraction of the first session");

        // Session two, a new one: the agent is given the preference with the question.
        var second = host.Script.Answer("Green tea, as you like it in the afternoon.");
        var (again, answer) = await MemoryApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agentId}/runs", new { query = "What should I drink this afternoon?", stream = false });

        again.Should().Be(HttpStatusCode.OK, answer.ToString());
        answer.GetProperty("session").GetString().Should().NotBe(session, "the second question is asked in a session of its own");
        answer.GetProperty("content").GetString().Should().Be("Green tea, as you like it in the afternoon.");
        var prompt = Prompt(second.Requests.Single());
        prompt.Should().Contain("<memory type=\"semantic\"").And.Contain("The user prefers green tea in the afternoon.");
        Prompt(first.Requests.Single()).Should().NotContain("<memory", "nothing was remembered before the first session");
        extraction.Requests.Single().Messages[^1].Text.Should().Contain("In the afternoon I always prefer green tea.").And.Contain("Noted: green tea in the afternoon.");
        var (_, messages) = await MemoryApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/memories/{memoryId}/messages");
        messages.GetProperty("items").EnumerateArray().Select(message => message.GetProperty("sessionId").GetString()).Distinct().Should().HaveCount(2, "each session's exchange is kept, tagged with its session");
        messages.GetProperty("items").EnumerateArray().Should().OnlyContain(message => message.GetProperty("agentId").GetString() == agentId);
    }
}
