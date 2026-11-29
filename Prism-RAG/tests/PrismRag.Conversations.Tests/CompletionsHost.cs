using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PrismRag.Client;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Conversations.Tests;

/// <summary>
/// The API host of <see cref="ConversationsHost"/> with the answers' model and retrieval scripted (<see cref="ScriptedCompletions"/>).
/// </summary>
public class CompletionsHost(PostgresFixture server) : ConversationsHost(server)
{
    /// <summary>The script of the answers.</summary>
    public ScriptedCompletions Script { get; } = new();

    /// <summary>The chat clients the next completions take, in order.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<Microsoft.Extensions.AI.IChatClient> Chats => Script.Chats;

    /// <summary>How many completions asked for a chat client.</summary>
    public int ChatRequests => Script.ChatRequests;

    /// <summary>What retrieval answers.</summary>
    public ScriptedKnowledge Knowledge => Script.Knowledge;

    /// <summary>The context window the chat model states; its own when null.</summary>
    public int? ContextWindow
    {
        get => Script.ContextWindow;
        set => Script.ContextWindow = value;
    }

    /// <summary>The settings of the host, such as the completion options.</summary>
    protected virtual IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>
    {
        ["PrismRag:Conversations:Completions:DisconnectGrace"] = "00:00:00.200",
    };

    protected override ApiTestHostOptions Options => new()
    {
        Settings = ScriptedCompletions.Settings.Concat(Settings).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
        Plugins = ScriptedCompletions.Plugins,
        Configure = Script.Configure,
    };

    /// <summary>Queues a chat client that answers with the text; it reports the tokens it counted as its usage.</summary>
    public ScriptedChatClient Answer(string text) => Script.Answer(text);

    /// <summary>Clears the script between tests.</summary>
    public void Reset() => Script.Reset();

    /// <summary>An assistant of the client's, with the settings given.</summary>
    public static async Task<string> AssistantAsync(PrismRagClient client, object settings)
    {
        var (status, body, _) = await SendAsync(client, HttpMethod.Post, "api/v1/assistants", settings);
        status.Should().Be(HttpStatusCode.Created, body.ToString());
        return body.GetProperty("id").GetString()!;
    }

    /// <summary>Asks for an answer and reads the whole event stream.</summary>
    public static async Task<(HttpStatusCode Status, string? ContentType, IReadOnlyList<CompletionStreamEvent> Events, string Body)> StreamAsync(PrismRagClient client, string assistant, object request, string? lastEventId = null)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri($"api/v1/assistants/{assistant}/completions", UriKind.Relative)) { Content = JsonContent.Create(request) };
        if (lastEventId is not null)
        {
            message.Headers.Add("Last-Event-ID", lastEventId);
        }

        using var response = await client.Http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response.StatusCode, response.Content.Headers.ContentType?.MediaType, CompletionStreamEvent.Parse(body), body);
    }
}
/// <summary>One event read from a completion stream.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Data">Its data.</param>
public sealed record CompletionStreamEvent(string Id, string Name, JsonElement Data)
{
    public static IReadOnlyList<CompletionStreamEvent> Parse(string body)
    {
        var events = new List<CompletionStreamEvent>();
        foreach (var block in body.Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            string? id = null, name = null;
            var data = new List<string>();
            foreach (var line in block.Split('\n'))
            {
                if (line.StartsWith("id: ", StringComparison.Ordinal))
                {
                    id = line[4..];
                }
                else if (line.StartsWith("event: ", StringComparison.Ordinal))
                {
                    name = line[7..];
                }
                else if (line.StartsWith("data: ", StringComparison.Ordinal))
                {
                    data.Add(line[6..]);
                }
            }

            if (id is not null && name is not null)
            {
                events.Add(new CompletionStreamEvent(id, name, JsonDocument.Parse(string.Join('\n', data)).RootElement.Clone()));
            }
        }

        return events;
    }
}
