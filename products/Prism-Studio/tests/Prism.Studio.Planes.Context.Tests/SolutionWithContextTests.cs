using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Prism.Studio.E2E.Tests;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Planes.Context.Tests;

/// <summary>T10's exit, milestone "A solution with one" (design 09, section 5.2): with Prism-RAG connected, a builder draws a context layer, tries
/// its extraction on a sample, publishes and activates it, uploads documents to it, and gives an agent knowledge of it; the chat answer cites a
/// passage, and the citation opens at its place in the document. Everything goes through Studio's own API, Prism-RAG's routes by Studio's
/// forwarding as the web client calls them. The milestone's other half, the same deployment without the context role, is
/// <c>./build.ps1 test-without-context</c>. Skipped when Prism-RAG's images are not on this machine.</summary>
[Collection(PrismRagHostCollection.Name)]
[Trait("Category", "E2E")]
public sealed class SolutionWithContextTests(PrismRagHost rag, PostgreSqlFixture postgres)
{
    private const string Handbook = "solutions/handbook";
    private const string Rag = "context/main/rag/v1";
    private const string Leave = "Annual leave is twenty-five days a year, booked through the holiday portal. Parental leave is paid for twenty-six weeks.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A layer drawn as the canvas draws one: its dataset, parsing, chunks, an extraction of fields from each document, embeddings and the index;
    // hybrid retrieval, and answers with inline citations.
    private static object Layer() => new
    {
        schemaVersion = "2.0",
        kind = "context",
        settings = new { binding = "main" },
        variables = new { conversation = Array.Empty<object>(), environment = Array.Empty<object>() },
        nodes = new object[]
        {
            new { id = "ds", type = "dataset", config = (object)new { dataset = "policies" } },
            new { id = "all", type = "route", config = (object)new { } },
            new { id = "parse", type = "parse", config = (object)new { } },
            new { id = "chunk", type = "chunk", config = (object)new { chunker = "token" } },
            new
            {
                id = "fields",
                type = "extract",
                config = (object)new
                {
                    scope = "document",
                    target = "metadata",
                    instructions = "Give the document's title and a summary of one sentence.",
                    fields = new object[] { new { name = "title", type = "string" }, new { name = "summary", type = "string" } },
                },
            },
            new { id = "embed", type = "embed", config = (object)new { } },
            new { id = "index", type = "index", config = (object)new { } },
            new { id = "search", type = "strategy", config = (object)new { strategy = "hybrid", topK = 8 } },
            new { id = "answer", type = "answer-settings", config = (object)new { citations = "inline" } },
        },
        edges = new object[]
        {
            new { from = "ds", to = "all" }, new { from = "all", to = "parse" }, new { from = "parse", to = "chunk" }, new { from = "chunk", to = "fields" },
            new { from = "fields", to = "embed" }, new { from = "embed", to = "index" }, new { from = "search", to = "answer" },
        },
        layout = new { },
    };

    private static object Assistant() => new
    {
        schemaVersion = "2.0",
        kind = "agent",
        settings = new { },
        variables = new { conversation = Array.Empty<object>(), environment = Array.Empty<object>() },
        nodes = new object[]
        {
            new { id = "agent", type = "agent", name = "Assistant", config = (object)new { instructions = "Answer from the handbook you are given, and cite each passage you use.", model = "default" } },
            new { id = "knowledge", type = "knowledge", name = (string?)null, config = (object)new { layer = "policies", mode = "provider" } },
        },
        edges = new object[] { new { from = "knowledge", to = "agent", port = "context" } },
        layout = new { },
    };

    [Fact]
    public async Task A_drawn_context_layer_over_uploaded_documents_gives_an_agent_answers_that_cite_their_place_in_the_document()
    {
        if (rag.Unavailable is { } why)
        {
            Assert.Skip(why);
        }

        await using var host = await GalleryHost.StartAsync(postgres, new Dictionary<string, PrismRagHost> { ["main"] = rag });
        (await host.SendAsync(HttpMethod.Get, "catalog/capabilities", null, HttpStatusCode.OK)).GetProperty("context").GetBoolean().Should().BeTrue();

        // Drawn: the layer and the assistant, each saved and validated without an error.
        await host.SendAsync(HttpMethod.Post, "solutions", new { slug = "handbook", name = "Handbook" }, HttpStatusCode.Created);
        var hashes = new Dictionary<string, string>();
        foreach (var (slug, kind, drawn) in new (string, string, object)[] { ("policies", "context", Layer()), ("assistant", "agent", Assistant()) })
        {
            await host.SendAsync(HttpMethod.Post, $"{Handbook}/designs", new { slug, name = slug, kind }, HttpStatusCode.Created);
            var empty = await host.SendAsync(HttpMethod.Get, $"{Handbook}/designs/{slug}/draft", null, HttpStatusCode.OK);
            var saved = await host.SendAsync(HttpMethod.Put, $"{Handbook}/designs/{slug}/draft", new { baseHash = empty.GetProperty("documentHash").GetString(), document = drawn }, HttpStatusCode.OK);
            hashes[slug] = saved.GetProperty("documentHash").GetString()!;
            var checklist = await host.SendAsync(HttpMethod.Post, $"{Handbook}/designs/{slug}/draft:validate", new { baseHash = hashes[slug] }, HttpStatusCode.OK);
            checklist.GetProperty("counts").GetProperty("error").GetInt32().Should().Be(0, $"{slug}: {checklist}");
        }

        // The extraction tried on a sample before anything is published.
        using (var form = new MultipartFormDataContent())
        {
            var file = new ByteArrayContent(Encoding.UTF8.GetBytes("Travel policy. Economy class for every flight under six hours."));
            file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
            form.Add(file, "file", "travel.txt");
            var sample = await host.SendAsync(HttpMethod.Post, $"{Handbook}/designs/policies/draft:sample", form, HttpStatusCode.OK);
            sample.ToString().Should().Contain("fields", "the extraction stage ran on the sample");
        }

        // Published and activated: the layer first, then the agent that names it.
        await host.SendAsync(HttpMethod.Post, $"{Handbook}/designs/policies:publish", new { draftHash = hashes["policies"], notes = "The handbook's layer." }, HttpStatusCode.Created);
        var activated = await host.SendAsync(HttpMethod.Post, $"{Handbook}/designs/policies:activate", new { version = 1 }, HttpStatusCode.OK);
        activated.GetProperty("activated").GetBoolean().Should().BeTrue(activated.ToString());
        await host.SendAsync(HttpMethod.Post, $"{Handbook}/designs/assistant:publish", new { draftHash = hashes["assistant"], notes = "The assistant." }, HttpStatusCode.Created);

        // The handbook uploaded to the layer's dataset through Studio's forwarding, and followed until Prism-RAG has indexed it.
        var datasets = await host.SendAsync(HttpMethod.Get, $"{Rag}/datasets", null, HttpStatusCode.OK);
        var named = Items(datasets).Where(d => d.GetProperty("name").GetString()!.Contains("policies", StringComparison.Ordinal)).ToList();
        named.Should().ContainSingle(datasets.ToString());
        var dataset = named[0].GetProperty("id").GetString()!;
        JsonElement uploaded;
        using (var form = new MultipartFormDataContent())
        {
            var file = new ByteArrayContent(Encoding.UTF8.GetBytes(Leave));
            file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
            form.Add(file, "files", "Handbook.txt");
            uploaded = await host.SendAsync(HttpMethod.Post, $"{Rag}/datasets/{dataset}/documents?autoParse=true", form, HttpStatusCode.Created);
        }

        var document = Items(uploaded).Single().GetProperty("id").GetString()!;
        await IndexedAsync(host, dataset, document);

        // Asked in a chat app: the model is given the handbook's passage, and its answer cites it.
        await host.SendAsync(HttpMethod.Post, "apps", new { slug = "hr", name = "HR", kind = "chat", design = "handbook/assistant" }, HttpStatusCode.Created);
        await host.SendAsync(HttpMethod.Put, "apps/hr/live", new { version = 1, reason = "The handbook's assistant." }, HttpStatusCode.OK);
        host.Model.Then(new ScriptedModelServer.Turn("Annual leave is twenty-five days a year [1]."), new ScriptedModelServer.Turn("Annual leave"));
        var started = await host.SendAsync(HttpMethod.Post, "apps/hr/sessions/new/messages", new { text = "How many days of annual leave do I get?" }, HttpStatusCode.Accepted);
        var run = await EndedAsync(host, started.GetProperty("runId").GetString()!);
        run.GetProperty("status").GetString().Should().Be("completed", run.ToString());
        host.Model.Requests.First().ToJsonString().Should().Contain("twenty-five days a year", "the agent was given the passage retrieved from the layer");

        // The answer in the transcript carries its citation; the source names the binding, the dataset, the document and the passage.
        var session = started.GetProperty("sessionId").GetString()!;
        var source = await CitedSourceAsync(host, session);
        source.GetProperty("documentName").GetString().Should().Be("Handbook.txt");
        source.GetProperty("dataset").GetString().Should().Be(dataset);
        source.GetProperty("document").GetString().Should().Be(document);
        var chunk = source.GetProperty("chunkId").GetString()!;

        // Opened at its place: the Context area reads the document's passages through the forwarding, and the cited one is there with the text.
        var chunks = await host.SendAsync(HttpMethod.Get, $"{Rag}/datasets/{dataset}/documents/{document}/chunks", null, HttpStatusCode.OK);
        Items(chunks).Should().Contain(c => c.GetProperty("id").GetString() == chunk && c.ToString().Contains("twenty-five days a year"), chunks.ToString());
    }

    // A list answer: an array, or an object with its items.
    private static IEnumerable<JsonElement> Items(JsonElement body) => body.ValueKind == JsonValueKind.Array
        ? body.EnumerateArray()
        : (body.TryGetProperty("items", out var items) ? items : body.TryGetProperty("data", out var data) ? data : body.GetProperty("chunks")).EnumerateArray();

    private static async Task IndexedAsync(GalleryHost host, string dataset, string document)
    {
        for (var attempt = 0; attempt < 240; attempt++)
        {
            var state = await host.SendAsync(HttpMethod.Get, $"{Rag}/datasets/{dataset}/documents/{document}", null, HttpStatusCode.OK);
            switch (state.GetProperty("status").GetString())
            {
                case "succeeded":
                    return;
                case "failed" or "cancelled":
                    Assert.Fail($"Prism-RAG could not ingest the handbook: {state}");
                    break;
            }

            await Task.Delay(500, Ct);
        }

        Assert.Fail("Prism-RAG did not ingest the handbook in two minutes.");
    }

    private static async Task<JsonElement> EndedAsync(GalleryHost host, string run)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(120);
        JsonElement body = default;
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var response = await host.Client.GetAsync(new Uri($"/api/v1/workspaces/acme/runs/{run}", UriKind.Relative), Ct);
            body = JsonElement.Parse(await response.Content.ReadAsStringAsync(Ct));
            if (response.IsSuccessStatusCode && body.GetProperty("status").GetString() is "completed" or "failed" or "cancelled")
            {
                return body;
            }

            await Task.Delay(500, Ct);
        }

        return body;
    }

    // The citations are attributed after the run ends, when its turn is written: the transcript is read until the answer carries them.
    private static async Task<JsonElement> CitedSourceAsync(GalleryHost host, string session)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
        JsonElement messages = default;
        while (DateTimeOffset.UtcNow < deadline)
        {
            messages = await host.SendAsync(HttpMethod.Get, $"apps/hr/sessions/{session}/messages", null, HttpStatusCode.OK);
            var answer = Items(messages).LastOrDefault(m => m.GetProperty("role").GetString() == "assistant");
            if (answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("citations", out var citations) && citations.ValueKind == JsonValueKind.Object
                && citations.TryGetProperty("sources", out var sources) && sources.GetArrayLength() > 0)
            {
                citations.GetProperty("citations").GetArrayLength().Should().BeGreaterThan(0, answer.ToString());
                return sources[0];
            }

            await Task.Delay(500, Ct);
        }

        Assert.Fail($"The answer carries no citation: {messages}");
        return default;
    }
}
