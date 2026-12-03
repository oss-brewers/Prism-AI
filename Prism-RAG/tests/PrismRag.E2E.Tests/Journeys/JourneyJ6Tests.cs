using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using PrismRag.Plugins.Chunking;
using PrismRag.Plugins.Parsing.Text;
using PrismRag.Plugins.Tools.Retrieval;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.E2E.Tests.Journeys;

/// <summary>
/// Journey J6 (product document 04): a question that needs investigation. Two contracts are ingested; Eli asks, in the
/// agentic mode at medium effort, how the warranty changed between them; the steps stream as progress lines (searching,
/// reading each contract), and the answer compares both, citing a passage of each, and calls out what it did not find.
/// The documents, the index and the agentic tools are real; the model is scripted.
/// </summary>
[Trait("Category", "E2E")]
public sealed class JourneyJ6Tests : IAsyncLifetime
{
    private const string Email = "eli@example.com";

    private readonly PostgresFixture _server = new();
    private readonly ScriptedCompletions _script = new() { ScriptRetrieval = false };
    private ApiTestHost? _host;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _server.InitializeAsync();
        _host = await ApiTestHost.StartAsync(
            _server,
            new ApiTestHostOptions
            {
                Settings = new Dictionary<string, string?>(ScriptedCompletions.Settings)
                {
                    ["PrismRag:Host:Roles"] = "ingestion",
                    ["PrismRag:Jobs:Queues:ingestion:Concurrency"] = "2",
                    ["PrismRag:Plugins:Load:Enabled:1"] = "parsing.text",
                    ["PrismRag:Plugins:Load:Enabled:2"] = "chunking.builtin",
                    ["PrismRag:Plugins:Load:Enabled:9"] = RetrievalToolPlugin.PluginId,
                    ["PrismRag:Ingestion:Indexing:GuardDelay"] = "00:00:00.100",
                    ["PrismRag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.050",
                },
                Plugins = [.. ScriptedCompletions.Plugins, typeof(ParsingTextPlugin).Assembly, typeof(ChunkingPlugin).Assembly, typeof(RetrievalToolPlugin).Assembly],
                Configure = _script.Configure,
            },
            Cancellation);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        await _server.DisposeAsync();
    }

    [Fact]
    public async Task Eli_asks_how_the_warranty_changed__sees_the_steps__and_gets_an_answer_citing_both_contracts()
    {
        var host = _host!;
        using (var anonymous = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = host.Address, MaxRetries = 0, Transport = host.CreateHandler() }))
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Eli" }, cancellationToken: Cancellation);
        }

        using var eli = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = host.Address, MaxRetries = 0, Transport = host.CreateHandler() });
        await eli.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: Cancellation);
        (await eli.Http.PostAsJsonAsync(new Uri("api/v1/provider-instances", UriKind.Relative), new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey }, Cancellation)).EnsureSuccessStatusCode();
        var chat = $"{ScriptedModelProvider.ChatModel}@main@{ScriptedModelProvider.ProviderId}";
        var embedding = $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}";
        (await eli.Http.PutAsJsonAsync(new Uri("api/v1/default-models/chat", UriKind.Relative), new { model = chat }, Cancellation)).EnsureSuccessStatusCode();
        (await eli.Http.PutAsJsonAsync(new Uri("api/v1/default-models/embedding", UriKind.Relative), new { model = embedding }, Cancellation)).EnsureSuccessStatusCode();

        // The two contracts, the older one first, so that the tools show it first.
        using var created = await eli.Http.PostAsJsonAsync(new Uri("api/v1/datasets", UriKind.Relative), new { name = "Supplier contracts", embeddingModel = embedding }, Cancellation);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Cancellation));
        var dataset = (await created.Content.ReadFromJsonAsync<JsonElement>(Cancellation)).GetProperty("id").GetString()!;
        await UploadAsync(eli, dataset, "contract-2023.txt", "Supply contract of 2023. Warranty: the supplier repairs defects for twelve months from delivery.");
        await UploadAsync(eli, dataset, "contract-2025.txt", "Supply contract of 2025. Warranty: the supplier repairs defects for twenty-four months from delivery, parts included.");
        await SettledAsync(eli, dataset);

        using var assistantCreated = await eli.Http.PostAsJsonAsync(new Uri("api/v1/assistants", UriKind.Relative), new { name = "Contracts", datasets = new[] { dataset } }, Cancellation);
        assistantCreated.StatusCode.Should().Be(HttpStatusCode.Created, await assistantCreated.Content.ReadAsStringAsync(Cancellation));
        var assistant = (await assistantCreated.Content.ReadFromJsonAsync<JsonElement>(Cancellation)).GetProperty("id").GetString()!;
        var model = new ScriptedChatClient()
            .CallTool("grep_chunks", new Dictionary<string, object?> { ["pattern"] = "warranty" })
            .CallTool("list_chunks", new Dictionary<string, object?> { ["doc_id"] = "d1", ["chunk_ids"] = new[] { "1" } })
            .CallTool("list_chunks", new Dictionary<string, object?> { ["doc_id"] = "d2", ["chunk_ids"] = new[] { "2" } })
            .Reply("In 2023 the supplier repaired defects for twelve months [ID:1]. The 2025 contract doubles that to twenty-four months and includes parts [ID:2]. A refund clause was not found in either contract.");
        _script.Chats.Enqueue(model);

        // Step 1: the question, in the agentic mode at medium effort.
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"api/v1/assistants/{assistant}/completions", UriKind.Relative))
        {
            Content = JsonContent.Create(new { question = "How did the warranty terms change between the 2023 and 2025 contracts?", mode = "agentic", effort = "medium" }),
        };
        using var response = await eli.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Cancellation);
        var body = await response.Content.ReadAsStringAsync(Cancellation);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var events = Events(body);

        // Step 2: progress lines before the answer.
        var progress = events.Where(found => found.Name == "progress").Select(found => found.Data.GetProperty("text").GetString()).ToList();
        progress.Should().Equal("Searching for “warranty”", "Reading contract-2023.txt", "Reading contract-2025.txt");
        events.FindIndex(found => found.Name == "progress").Should().BeLessThan(events.FindIndex(found => found.Name == "content.delta"));

        // Step 3: the answer compares both, citing each contract, and says what it did not find.
        var references = events.Single(found => found.Name == "citations").Data.GetProperty("references").EnumerateArray().ToList();
        references.Select(reference => reference.GetProperty("documentName").GetString()).Should().BeEquivalentTo(["contract-2023.txt", "contract-2025.txt"]);
        var answer = events.Single(found => found.Name == "message.completed").Data.GetProperty("answer");
        answer.GetProperty("mode").GetString().Should().Be("agentic");
        answer.GetProperty("content").GetString().Should().Contain("twelve months").And.Contain("twenty-four months").And.Contain("was not found");
        answer.GetProperty("citations").GetArrayLength().Should().Be(2);
        model.Requests[1].Messages.SelectMany(message => message.Contents).OfType<Microsoft.Extensions.AI.FunctionResultContent>().Single().Result!.ToString()
            .Should().Contain("[ref=1] contract-2023.txt · doc d1").And.Contain("[ref=2] contract-2025.txt · doc d2");
    }

    private static async Task UploadAsync(PrismRagClient client, string dataset, string name, string text)
    {
        using var body = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(text)), "files", name } };
        using var response = await client.Http.PostAsync(new Uri($"api/v1/datasets/{dataset}/documents?autoParse=true", UriKind.Relative), body, Cancellation);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Cancellation));
    }

    private static async Task SettledAsync(PrismRagClient client, string dataset)
    {
        await Eventually.BecomesTrueAsync(
            async () =>
            {
                var page = await client.Http.GetFromJsonAsync<JsonElement>(new Uri($"api/v1/datasets/{dataset}/documents?limit=10", UriKind.Relative), Cancellation);
                var items = page.GetProperty("items").EnumerateArray().ToList();
                items.Should().NotContain(item => item.GetProperty("status").GetString() == "failed");
                return items.Count == 2 && items.All(item => item.GetProperty("status").GetString() == "succeeded");
            },
            "both contracts are ingested",
            TimeSpan.FromSeconds(90),
            Cancellation);
    }

    private static List<(string Name, JsonElement Data)> Events(string body)
    {
        var events = new List<(string, JsonElement)>();
        foreach (var block in body.Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var name = block.Split('\n').FirstOrDefault(line => line.StartsWith("event: ", StringComparison.Ordinal))?[7..];
            var data = block.Split('\n').FirstOrDefault(line => line.StartsWith("data: ", StringComparison.Ordinal))?[6..];
            if (name is not null && data is not null)
            {
                events.Add((name, JsonDocument.Parse(data).RootElement.Clone()));
            }
        }

        return events;
    }
}
