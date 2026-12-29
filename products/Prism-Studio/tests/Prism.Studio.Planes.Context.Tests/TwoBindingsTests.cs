using System.Net;
using Npgsql;
using Prism.Studio.E2E.Tests;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Planes.Context.Tests;

/// <summary>Two of Prism-RAG's hosts, each its own deployment: what a solution with context layers of two deployments needs (STU-CTX-11).</summary>
public sealed class PrismRagHostPair : IAsyncLifetime
{
    public PrismRagHost East { get; } = new();

    public PrismRagHost West { get; } = new();

    /// <summary>Why the two could not be started; null when both run.</summary>
    public string? Unavailable => East.Unavailable ?? West.Unavailable;

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(East.InitializeAsync().AsTask(), West.InitializeAsync().AsTask());
    }

    public async ValueTask DisposeAsync()
    {
        await East.DisposeAsync();
        await West.DisposeAsync();
    }
}

[CollectionDefinition(Name)]
public sealed class PrismRagHostPairCollection : ICollectionFixture<PrismRagHostPair>, ICollectionFixture<PostgreSqlFixture>
{
    public const string Name = "prism-rag-host-pair";
}

/// <summary>T12.2 (STU-CTX-11): one solution with context layers of two Prism-RAG deployments, each layer bound by its binding's slug (T10.1), and an
/// agent with knowledge of both. Each layer validates against its own deployment's catalogue, is published into it and activated there, and the
/// agent publishes with both; the agent's chat runs from T10.5 (<see cref="GalleryConditions.AgentKnowledgeRuns"/>). Skipped when Prism-RAG's images
/// are not on this machine.</summary>
[Collection(PrismRagHostPairCollection.Name)]
[Trait("Category", "E2E")]
public sealed class TwoBindingsTests(PrismRagHostPair rag, PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Layer(string binding, string dataset) => new
    {
        schemaVersion = "2.0",
        kind = "context",
        settings = new { binding },
        variables = new { conversation = Array.Empty<object>(), environment = Array.Empty<object>() },
        nodes = new object[]
        {
            new { id = "ds", type = "dataset", config = new { dataset } }, new { id = "all", type = "route" }, new { id = "parse", type = "parse" },
            new { id = "chunk", type = "chunk", config = new { chunker = "token" } }, new { id = "embed", type = "embed" }, new { id = "index", type = "index" },
            new { id = "search", type = "strategy", config = new { strategy = "hybrid", topK = 5 } }, new { id = "answer", type = "answer-settings", config = new { citations = "inline" } },
        },
        edges = new object[]
        {
            new { from = "ds", to = "all" }, new { from = "all", to = "parse" }, new { from = "parse", to = "chunk" }, new { from = "chunk", to = "embed" },
            new { from = "embed", to = "index" }, new { from = "search", to = "answer" },
        },
        layout = new { },
    };

    private static object Agent() => new
    {
        schemaVersion = "2.0",
        kind = "agent",
        variables = new { conversation = Array.Empty<object>(), environment = Array.Empty<object>() },
        nodes = new object[]
        {
            new { id = "agent", type = "agent", config = new { instructions = "Answer from the policies of both offices, citing each passage.", model = "default" } },
            new { id = "east", type = "knowledge", config = new { layer = "east-policies" } },
            new { id = "west", type = "knowledge", config = new { layer = "west-policies" } },
        },
        edges = new object[] { new { from = "east", to = "agent", port = "context" }, new { from = "west", to = "agent", port = "context" } },
        layout = new { },
    };

    [Fact]
    public async Task One_solution_has_layers_of_two_deployments_and_an_agent_with_knowledge_of_both()
    {
        if (rag.Unavailable is { } why)
        {
            Assert.Skip(why);
        }

        await using var host = await GalleryHost.StartAsync(postgres, new Dictionary<string, PrismRagHost> { ["east"] = rag.East, ["west"] = rag.West });
        await host.SendAsync(HttpMethod.Post, "solutions", new { slug = "offices", name = "Offices" }, HttpStatusCode.Created);
        foreach (var (slug, kind, document) in new (string, string, object)[]
                 {
                     ("east-policies", "context", Layer("east", "east-policies")), ("west-policies", "context", Layer("west", "west-policies")), ("assistant", "agent", Agent()),
                 })
        {
            var path = $"solutions/offices/designs/{slug}";
            await host.SendAsync(HttpMethod.Post, "solutions/offices/designs", new { slug, name = slug, kind }, HttpStatusCode.Created);
            var empty = await host.SendAsync(HttpMethod.Get, $"{path}/draft", null, HttpStatusCode.OK);
            var saved = await host.SendAsync(HttpMethod.Put, $"{path}/draft", new { baseHash = empty.GetProperty("documentHash").GetString(), document }, HttpStatusCode.OK);
            var hash = saved.GetProperty("documentHash").GetString();
            var checklist = await host.SendAsync(HttpMethod.Post, $"{path}/draft:validate", new { baseHash = hash }, HttpStatusCode.OK);
            checklist.GetProperty("counts").GetProperty("error").GetInt32().Should().Be(0, $"{slug}: {checklist}");
            await host.SendAsync(HttpMethod.Post, $"{path}:publish", new { draftHash = hash }, HttpStatusCode.Created);
            if (kind == "context")
            {
                (await host.SendAsync(HttpMethod.Post, $"{path}:activate", new { version = 1 }, HttpStatusCode.OK)).GetProperty("activated").GetBoolean().Should().BeTrue();
            }
        }

        // Each layer's version records the binding it was published into, and its own templates there.
        (await BindingOfAsync(host, "east-policies")).Should().Be("east");
        (await BindingOfAsync(host, "west-policies")).Should().Be("west");

        if (!GalleryConditions.AgentKnowledgeRuns)
        {
            Assert.Skip(GalleryConditions.AgentKnowledgeWaits);
        }

        host.Model.Then(new ScriptedModelServer.Turn("Both offices refund within five days [1][2]."), new ScriptedModelServer.Turn("Refunds"));
        var run = await host.AskAsync("offices/assistant", "How long do refunds take in each office?");
        run.GetProperty("status").GetString().Should().Be("completed", run.ToString());
    }

    private static async Task<string?> BindingOfAsync(GalleryHost host, string design)
    {
        await using var db = new NpgsqlConnection(host.Owner);
        await db.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT v.artefacts->>'binding' FROM prism_studio.design_versions v JOIN prism_studio.designs d ON d.id = v.design_id WHERE d.slug = @slug", db);
        command.Parameters.AddWithValue("slug", design);
        return (string?)await command.ExecuteScalarAsync(Ct);
    }
}
