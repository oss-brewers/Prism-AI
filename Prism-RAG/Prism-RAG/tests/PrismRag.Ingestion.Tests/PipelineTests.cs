using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Search;
using PrismRag.Abstractions.Storage;
using PrismRag.AI.Canvas;
using PrismRag.Client;
using PrismRag.Ingestion.Contracts;
using PrismRag.Ingestion.Domain;
using PrismRag.Ingestion.Pipeline;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using Generated = PrismRag.Client.Generated.Models;

namespace PrismRag.Ingestion.Tests;

/// <summary>The canvases of the pipeline tests, built as JSON.</summary>
internal static class PipelineCanvases
{
    public static object Node(string id, string type, object? config = null) => config is null ? new { id, type } : new { id, type, config };

    public static object Edge(string from, string to) => new { from, to };

    public static string Of(object[] nodes, object[] edges) => JsonSerializer.Serialize(new { schemaVersion = "1.0", kind = "pipeline", nodes, edges });

    /// <summary>Begin, Parser, a chunker, Transformer, Indexer, in a line.</summary>
    public static string Line(string chunker = PipelineNodeTypes.TokenChunker, object? chunkerConfig = null) => Of(
        [Node("begin", "begin"), Node("parse", "parser"), Node("chunk", chunker, chunkerConfig), Node("enrich", "transformer"), Node("index", "indexer")],
        [Edge("begin", "parse"), Edge("parse", "chunk"), Edge("chunk", "enrich"), Edge("enrich", "index")]);

    public static NodeCatalog Catalog() => new(
    [
        new BeginNodeFactory(), new ParserNodeFactory(), new ChunkerNodeFactory(), new TitleChunkerNodeFactory(), new TransformerNodeFactory(), new IndexerNodeFactory(),
    ]);
}

[Trait("Category", "Unit")]
public sealed class PipelineTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);

    private static IngestionPipeline New(string draft = "{\"v\":1}") =>
        IngestionPipeline.Create(Guid.CreateVersion7(), WorkspaceId.New(), UserId.New(), "Contracts", "For contracts", SharingScope.Private, draft, "hash-1", _now).Value;

    [Fact]
    public void Publishing__needs_a_checklist_without_errors()
    {
        var pipeline = New();

        var refused = pipeline.Publish(Guid.CreateVersion7(), checklistHasErrors: true, null, UserId.New(), _now);

        refused.IsFailure.Should().BeTrue();
        refused.Error.Code.Should().Be(PipelineErrors.ChecklistErrors);
        pipeline.LatestVersion.Should().BeNull();
    }

    [Fact]
    public void A_version__keeps_the_draft_it_was_published_from__and_the_numbers_go_up()
    {
        var pipeline = New("{\"v\":1}");

        var first = pipeline.Publish(Guid.CreateVersion7(), false, "  First  ", UserId.New(), _now).Value;
        pipeline.SaveDraft("{\"v\":2}", "hash-2", _now.AddMinutes(1));
        var second = pipeline.Publish(Guid.CreateVersion7(), false, " ", UserId.New(), _now.AddMinutes(2)).Value;

        first.Number.Should().Be(1);
        first.Definition.Should().Be("{\"v\":1}", "a published version never changes");
        first.Notes.Should().Be("First");
        second.Number.Should().Be(2);
        second.Definition.Should().Be("{\"v\":2}");
        second.DefinitionHash.Should().Be("hash-2");
        second.Notes.Should().BeNull();
        pipeline.LatestVersion.Should().Be(2);
    }

    [Fact]
    public void A_name__notes_and_a_description__are_checked__and_an_update_keeps_what_it_does_not_name()
    {
        var created = IngestionPipeline.Create(Guid.CreateVersion7(), WorkspaceId.New(), UserId.New(), " ", null, SharingScope.Private, "{}", "h", _now);
        var pipeline = New();

        var longNotes = pipeline.Publish(Guid.CreateVersion7(), false, new string('n', IngestionPipelineVersion.MaximumNotesLength + 1), UserId.New(), _now);
        var longDescription = pipeline.Update(null, new string('d', IngestionPipeline.MaximumDescriptionLength + 1), null, _now);
        var renamed = pipeline.Update("Invoices", null, SharingScope.Workspace, _now);
        var cleared = pipeline.Update(null, string.Empty, null, _now);
        pipeline.Delete(_now);
        pipeline.Delete(_now.AddDays(1));

        created.IsFailure.Should().BeTrue();
        longNotes.IsFailure.Should().BeTrue();
        longDescription.IsFailure.Should().BeTrue();
        renamed.IsSuccess.Should().BeTrue();
        cleared.IsSuccess.Should().BeTrue();
        pipeline.Name.Should().Be("Invoices");
        pipeline.Description.Should().BeNull();
        pipeline.SharingScope.Should().Be(SharingScope.Workspace);
        pipeline.DeletedAt.Should().Be(_now, "a pipeline is deleted once");
    }
}

[Trait("Category", "Unit")]
public sealed class PipelineValidationTests
{
    private static IReadOnlyList<ValidationIssue> Issues(string canvas) => new CanvasValidator(PipelineCanvases.Catalog()).Validate(CanvasSerializer.Deserialize(canvas));

    [Fact]
    public void A_whole_pipeline__has_no_errors()
    {
        Issues(PipelineCanvases.Line()).Should().NotContain(issue => issue.Severity == IssueSeverity.Error);
        Issues(PipelineCanvases.Line(PipelineNodeTypes.TitleChunker)).Should().NotContain(issue => issue.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void The_cardinality_rules__are_checklist_items()
    {
        var noIndexer = PipelineCanvases.Of(
            [PipelineCanvases.Node("begin", "begin"), PipelineCanvases.Node("parse", "parser"), PipelineCanvases.Node("chunk", "chunker.token")],
            [PipelineCanvases.Edge("begin", "parse"), PipelineCanvases.Edge("parse", "chunk")]);
        var twoParsers = PipelineCanvases.Of(
            [PipelineCanvases.Node("begin", "begin"), PipelineCanvases.Node("p1", "parser"), PipelineCanvases.Node("p2", "parser"), PipelineCanvases.Node("chunk", "chunker.token"), PipelineCanvases.Node("index", "indexer")],
            [PipelineCanvases.Edge("begin", "p1"), PipelineCanvases.Edge("p1", "p2"), PipelineCanvases.Edge("p2", "chunk"), PipelineCanvases.Edge("chunk", "index")]);

        Issues(noIndexer).Should().Contain(issue => issue.Code == CanvasIssueCodes.PipelineCardinality && issue.Message.Contains("Indexer", StringComparison.Ordinal));
        Issues(twoParsers).Should().Contain(issue => issue.Code == CanvasIssueCodes.PipelineCardinality && issue.Message.Contains("Parser", StringComparison.Ordinal));
    }

    [Fact]
    public void A_chunker_after_a_chunker__is_rejected()
    {
        var chained = PipelineCanvases.Of(
            [PipelineCanvases.Node("begin", "begin"), PipelineCanvases.Node("parse", "parser"), PipelineCanvases.Node("tokens", "chunker.token"), PipelineCanvases.Node("titles", "chunker.title"), PipelineCanvases.Node("index", "indexer")],
            [PipelineCanvases.Edge("begin", "parse"), PipelineCanvases.Edge("parse", "tokens"), PipelineCanvases.Edge("tokens", "titles"), PipelineCanvases.Edge("titles", "index")]);

        var issues = Issues(chained);

        issues.Should().Contain(issue => issue.Code == CanvasIssueCodes.PipelineOrder && issue.NodeId == "titles");
        issues.Should().Contain(issue => issue.Code == CanvasIssueCodes.PipelineCardinality, "a pipeline has exactly one chunker");
    }

    [Fact]
    public void A_custom_pipeline__keeps_its_nodes_settings__and_a_node_without_settings_takes_the_datasets()
    {
        var canvas = CanvasSerializer.Deserialize(PipelineCanvases.Line(PipelineNodeTypes.TitleChunker, new { chunker = "title", level = 2 }));
        var mode = new PrismRag.Knowledge.Contracts.ParsingMode("general", Guid.CreateVersion7(), new PrismRag.Knowledge.Contracts.ParserSettings(), new PrismRag.Knowledge.Contracts.ChunkerSettings(256, 0, ["\n"]), new PrismRag.Knowledge.Contracts.IndexerSettings(0.1, ["text"]));

        var resolved = BuiltInPipelineResolver.Custom(canvas, EffectiveConfiguration.From(mode));

        resolved.Nodes.Single(node => node.Id == "chunk").Config.GetProperty("level").GetInt32().Should().Be(2);
        resolved.Nodes.Single(node => node.Id == "index").Config.GetProperty("filenameWeight").GetDouble().Should().Be(0.1);
        new PrismRag.Ingestion.Application.BuiltInPipelineCatalog().RefFor(EffectiveConfiguration.From(mode)).Should().Be($"pipeline:{mode.PipelineVersionId:D}");
    }
}

/// <summary>What the pipeline component and integration tests share.</summary>
internal static class Pipelines
{
    public static async Task<string> CreateAsync(PrismRagClient client, string canvas, string sharing = "private", string name = "Custom")
    {
        var (status, body) = await IngestionApiHost.SendAsync(client, HttpMethod.Post, "api/v1/pipelines", JsonDocument.Parse($$"""{"name":"{{name}}","sharingScope":"{{sharing}}","canvas":{{canvas}}}""").RootElement);
        status.Should().Be(HttpStatusCode.Created, body.ToString());
        return body.GetProperty("id").GetString()!;
    }

    public static async Task<JsonElement> PublishAsync(PrismRagClient client, string pipeline, string? notes = null)
    {
        var (status, body) = await IngestionApiHost.SendAsync(client, HttpMethod.Post, $"api/v1/pipelines/{pipeline}:publish", new { notes });
        status.Should().Be(HttpStatusCode.Created, body.ToString());
        return body;
    }

    public static async Task<PrismRagClient> MemberAsync(IngestionApiHost host)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var email = $"member-{IdFactory.System.NewGuid():N}@example.com";
        using (var anonymous = host.Connect())
        {
            await anonymous.V1.Auth.Register.PostAsync(new Generated.RegisterRequest { Email = email, Password = ApiTestHost.Password, DisplayName = "Member" }, cancellationToken: cancellation);
        }

        using var owner = await host.OwnerAsync();
        var invitation = await owner.V1.Workspaces[host.Team].Invitations.PostAsync(new Generated.InviteMemberRequest { Email = email, Role = "editor" }, cancellationToken: cancellation);
        var member = host.Connect();
        await member.V1.Auth.SignIn.PostAsync(new Generated.SignInRequest { Email = email, Password = ApiTestHost.Password }, cancellationToken: cancellation);
        await member.V1.Invitations[Uri.UnescapeDataString(invitation!.Link!.Split("token=")[1])].Accept.PostAsync(cancellationToken: cancellation);
        member.Workspace = host.Team;
        return member;
    }

    /// <summary>Runs a test of a pipeline on a sample and answers its events, the last of them its result.</summary>
    public static async Task<(HttpStatusCode Status, List<(string Type, JsonElement Data)> Events, string Text)> TestAsync(PrismRagClient client, string pipeline, string name, byte[] sample, int? version = null)
    {
        var path = $"api/v1/pipelines/{pipeline}:test?name={Uri.EscapeDataString(name)}" + (version is { } number ? $"&version={number}" : string.Empty);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative)) { Content = new ByteArrayContent(sample) };
        using var response = await client.Http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var events = new List<(string, JsonElement)>();
        foreach (var block in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var lines = block.Split('\n');
            var type = lines.FirstOrDefault(line => line.StartsWith("event: ", StringComparison.Ordinal))?[7..];
            var data = lines.FirstOrDefault(line => line.StartsWith("data: ", StringComparison.Ordinal))?[6..];
            if (type is not null && data is not null)
            {
                events.Add((type, JsonDocument.Parse(data).RootElement.Clone()));
            }
        }

        return (response.StatusCode, events, text);
    }

    /// <summary>Changes a dataset with the entity tag it was read with, as a client does.</summary>
    public static async Task<(HttpStatusCode Status, JsonElement Body)> PatchDatasetAsync(PrismRagClient client, string path, object body)
    {
        var cancellation = TestContext.Current.CancellationToken;
        using var read = await client.Http.GetAsync(new Uri(path, UriKind.Relative), cancellation);
        using var request = new HttpRequestMessage(HttpMethod.Patch, new Uri(path, UriKind.Relative)) { Content = System.Net.Http.Json.JsonContent.Create(body) };
        if (read.Headers.ETag is { } tag)
        {
            request.Headers.IfMatch.Add(tag);
        }

        using var response = await client.Http.SendAsync(request, cancellation);
        var text = await response.Content.ReadAsStringAsync(cancellation);
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    /// <summary>Every record of the host's dataset.</summary>
    public static async Task<int> RecordCountAsync(IngestionApiHost host)
    {
        var search = host.Host.App.Services.GetRequiredService<ISearchIndexProvider>();
        var count = 0;
        try
        {
            var scan = new ScanRequest(new IndexScope(WorkspaceId.Parse(host.Team), DatasetId.Parse(host.Dataset))) { IncludeUnavailable = true };
            await foreach (var _ in search.GetIndex(CollectionName.Chunks(64)).ScanAsync(scan, TestContext.Current.CancellationToken))
            {
                count++;
            }
        }
        catch (PrismRag.Abstractions.Errors.PermanentPortException)
        {
            // No collection yet: no records.
        }

        return count;
    }
}

[Trait("Category", "Component")]
public sealed class PipelineTestRunTests
{
    private static readonly byte[] _sample = Encoding.UTF8.GetBytes("# Orchard\n\nThe orchard grows apples and pears.\n\n## Harvest\n\nThe harvest begins in September.\n");

    [Fact]
    public async Task A_test_run__returns_each_stages_output__leaves_the_index_as_it_was__and_removes_its_blobs()
    {
        await using var host = await IngestionApiHost.StartAsync(runsJobs: true, realPipeline: true);
        using var owner = await host.OwnerAsync();
        await host.UploadFilesAsync(owner, [("kept.md", Encoding.UTF8.GetBytes("# Kept\n\nA document already indexed."))]);
        await host.SettledAsync(owner);
        var before = await Pipelines.RecordCountAsync(host);
        var pipeline = await Pipelines.CreateAsync(owner, PipelineCanvases.Line());

        var (status, events, text) = await Pipelines.TestAsync(owner, pipeline, "orchard.md", _sample);
        var after = await Pipelines.RecordCountAsync(host);
        var blobs = host.Host.App.Services.GetRequiredService<IBlobStore>();
        var left = new List<string>();
        await foreach (var blob in blobs.ListAsync(BlobPrefix.ForWorkspace(WorkspaceId.Parse(host.Team)), TestContext.Current.CancellationToken))
        {
            left.Add(blob.Key.Value);
        }

        var (_, documents) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{host.Dataset}/documents");

        status.Should().Be(HttpStatusCode.OK, text);
        events.Select(item => item.Type).Should().Contain("stage.started").And.Contain("stage.completed");
        var (type, result) = events[^1];
        type.Should().Be("test.completed");
        result.GetProperty("status").GetString().Should().Be("succeeded", text);
        var stages = result.GetProperty("stages").EnumerateArray().ToList();
        stages.Select(stage => stage.GetProperty("stage").GetString()).Should().Equal("parser", "chunker", "indexer");
        stages[0].GetProperty("nodeId").GetString().Should().Be("parse");
        stages[0].GetProperty("output").GetProperty("blocks").EnumerateArray().Select(block => block.GetProperty("text").GetString()).Should().Contain("The orchard grows apples and pears.");
        stages[1].GetProperty("output").GetProperty("chunks").EnumerateArray().Should().NotBeEmpty();
        string.Concat(stages[1].GetProperty("output").GetProperty("chunks").EnumerateArray().Select(chunk => chunk.GetProperty("text").GetString())).Should().Contain("harvest begins in September");
        stages[2].GetProperty("output").GetProperty("indexed").GetBoolean().Should().BeFalse();
        after.Should().Be(before, "a test run writes nothing to the index");
        before.Should().BePositive();
        left.Should().NotContain(key => key.Contains("/pipeline-test-", StringComparison.Ordinal), "the sample and the hand-off are removed");
        var documentIds = documents.GetProperty("items").EnumerateArray().Select(document => document.GetProperty("id").GetString()!).ToHashSet(StringComparer.Ordinal);
        left.Where(key => key.Contains("/doc/", StringComparison.Ordinal)).Select(key => key.Split("/doc/")[1].Split('/')[0])
            .Should().OnlyContain(document => documentIds.Contains(document), "the test run's stage results are removed with it");
    }

    [Fact]
    public async Task A_version__a_draft_with_errors__a_missing_sample__and_an_unknown_pipeline__are_answered()
    {
        await using var host = await IngestionApiHost.StartAsync(runsJobs: true, realPipeline: true);
        using var owner = await host.OwnerAsync();
        var pipeline = await Pipelines.CreateAsync(owner, PipelineCanvases.Line(PipelineNodeTypes.TitleChunker));
        await Pipelines.PublishAsync(owner, pipeline);
        var broken = await Pipelines.CreateAsync(owner, PipelineCanvases.Of([PipelineCanvases.Node("begin", "begin")], []));

        var (versionStatus, versionEvents, versionText) = await Pipelines.TestAsync(owner, pipeline, "orchard.md", _sample, version: 1);
        var (missingVersion, _, _) = await Pipelines.TestAsync(owner, pipeline, "orchard.md", _sample, version: 9);
        var (withErrors, _, errorsText) = await Pipelines.TestAsync(owner, broken, "orchard.md", _sample);
        var (empty, _, _) = await Pipelines.TestAsync(owner, pipeline, "orchard.md", []);
        var (unnamed, _, _) = await Pipelines.TestAsync(owner, pipeline, " ", _sample);
        var (unknown, _, _) = await Pipelines.TestAsync(owner, IdFactory.System.NewGuid().ToString(), "orchard.md", _sample);
        var (unsupported, unsupportedEvents, _) = await Pipelines.TestAsync(owner, pipeline, "orchard.xyz", _sample);

        versionStatus.Should().Be(HttpStatusCode.OK, versionText);
        versionEvents[^1].Data.GetProperty("status").GetString().Should().Be("succeeded", versionText);
        missingVersion.Should().Be(HttpStatusCode.NotFound);
        withErrors.Should().Be(HttpStatusCode.UnprocessableEntity, errorsText);
        empty.Should().Be(HttpStatusCode.BadRequest);
        unnamed.Should().Be(HttpStatusCode.BadRequest);
        unknown.Should().Be(HttpStatusCode.NotFound);
        unsupportedEvents[^1].Data.GetProperty("status").GetString().Should().Be("failed");
        unsupportedEvents[^1].Data.GetProperty("error").GetString().Should().NotBeNullOrEmpty();
    }
}

[Trait("Category", "Component")]
public sealed class PipelineTestRunEnrichmentTests
{
    [Fact]
    public async Task A_test_run_with_a_transformer__returns_the_enriched_chunks()
    {
        await using var host = await IngestionApiHost.StartAsync(runsJobs: true, realPipeline: true, extra: new Dictionary<string, string?>
        {
            ["PrismRag:Plugins:Load:Enabled:7"] = "enrichment.builtin",
        }, plugins: [typeof(PrismRag.Plugins.Enrichment.EnrichmentPlugin).Assembly]);
        using var owner = await host.OwnerAsync();
        (await IngestionApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/provider-instances", new { providerId = PrismRag.Testing.Models.ScriptedModelProvider.ProviderId, name = "echo", apiKey = PrismRag.Testing.Models.ScriptedModelProvider.ValidKey, settings = new Dictionary<string, string> { ["mode"] = "echo" } })).Status.Should().Be(HttpStatusCode.Created);
        var model = $"{PrismRag.Testing.Models.ScriptedModelProvider.ChatModel}@echo@{PrismRag.Testing.Models.ScriptedModelProvider.ProviderId}";
        var canvas = PipelineCanvases.Of(
            [PipelineCanvases.Node("begin", "begin"), PipelineCanvases.Node("parse", "parser"), PipelineCanvases.Node("chunk", "chunker.token"), PipelineCanvases.Node("enrich", "transformer", new { questions = new { count = 2 }, model }), PipelineCanvases.Node("index", "indexer")],
            [PipelineCanvases.Edge("begin", "parse"), PipelineCanvases.Edge("parse", "chunk"), PipelineCanvases.Edge("chunk", "enrich"), PipelineCanvases.Edge("enrich", "index")]);
        var pipeline = await Pipelines.CreateAsync(owner, canvas);

        var (status, events, text) = await Pipelines.TestAsync(owner, pipeline, "hours.txt", Encoding.UTF8.GetBytes("The office opens at eight and closes at six."));

        status.Should().Be(HttpStatusCode.OK, text);
        var result = events[^1].Data;
        result.GetProperty("status").GetString().Should().Be("succeeded", text);
        var transformer = result.GetProperty("stages").EnumerateArray().Single(stage => stage.GetProperty("stage").GetString() == "transformer");
        transformer.GetProperty("nodeId").GetString().Should().Be("enrich");
        var chunks = transformer.GetProperty("output").GetProperty("chunks").EnumerateArray().ToList();
        chunks.Should().NotBeEmpty(text);
        chunks.All(chunk => chunk.GetProperty("fields").TryGetProperty("questions", out _)).Should().BeTrue(text);
    }
}

[Trait("Category", "Component")]
public sealed class PipelineEndpointTests
{
    [Fact]
    public async Task A_pipeline__is_created__edited__validated__published__listed__exported__imported_and_deleted()
    {
        await using var host = await IngestionApiHost.StartAsync(realPipeline: true);
        using var owner = await host.OwnerAsync();

        var (created, pipeline) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/pipelines", new { name = "Blank" });
        var id = pipeline.GetProperty("id").GetString()!;
        var (_, draft) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/pipelines/{id}/draft");
        var (renamed, updated) = await IngestionApiHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/pipelines/{id}", new { name = "Contracts", description = "For contracts", sharingScope = "workspace" });
        var (savedBroken, broken) = await IngestionApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/pipelines/{id}/draft", new { canvas = JsonDocument.Parse(PipelineCanvases.Of([PipelineCanvases.Node("begin", "begin")], [])).RootElement });
        var (refused, refusal) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/pipelines/{id}:publish", new { });
        var (_, checklist) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/pipelines/{id}:validate");
        var (notPipeline, _) = await IngestionApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/pipelines/{id}/draft", new { canvas = new { schemaVersion = "1.0", kind = "agent", nodes = Array.Empty<object>(), edges = Array.Empty<object>() } });
        await IngestionApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/pipelines/{id}/draft", new { canvas = JsonDocument.Parse(PipelineCanvases.Line(PipelineNodeTypes.TitleChunker, new { chunker = "title" })).RootElement });
        var version = await Pipelines.PublishAsync(owner, id, "First");
        var (_, versions) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/pipelines/{id}/versions");
        var (_, detail) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/pipelines/{id}/versions/1");
        var (missingVersion, _) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/pipelines/{id}/versions/7");
        var (_, list) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, "api/v1/pipelines");
        var (_, builtIn) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, "api/v1/pipelines?type=builtin");
        var (_, exported) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/pipelines/{id}/export?version=1");
        var (missingExport, _) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/pipelines/{id}/export?version=5");
        var (imported, import) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/pipelines/import", exported);
        var (badImport, _) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/pipelines/import", new { format = "other/1", name = "x", canvas = new { }, models = Array.Empty<string>() });
        var (deleted, _) = await IngestionApiHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/pipelines/{id}");
        var (gone, _) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/pipelines/{id}");

        created.Should().Be(HttpStatusCode.Created, pipeline.ToString());
        pipeline.GetProperty("kind").GetString().Should().Be("custom");
        draft.GetProperty("canvas").GetProperty("nodes").EnumerateArray().Select(node => node.GetProperty("type").GetString()).Should().Contain("indexer", "a blank pipeline starts as the general one");
        draft.GetProperty("checklist").GetProperty("hasErrors").GetBoolean().Should().BeFalse();
        renamed.Should().Be(HttpStatusCode.OK);
        updated.GetProperty("name").GetString().Should().Be("Contracts");
        updated.GetProperty("sharingScope").GetString().Should().Be("workspace");
        savedBroken.Should().Be(HttpStatusCode.OK, "a draft is saved whatever its checklist says");
        broken.GetProperty("checklist").GetProperty("hasErrors").GetBoolean().Should().BeTrue();
        refused.Should().Be(HttpStatusCode.UnprocessableEntity);
        refusal.GetProperty("code").GetString().Should().Be(PipelineErrors.ChecklistErrors);
        checklist.GetProperty("items").EnumerateArray().Should().Contain(item => item.GetProperty("code").GetString() == CanvasIssueCodes.PipelineCardinality);
        notPipeline.Should().Be(HttpStatusCode.BadRequest);
        version.GetProperty("number").GetInt32().Should().Be(1);
        version.GetProperty("notes").GetString().Should().Be("First");
        versions.EnumerateArray().Should().ContainSingle();
        detail.GetProperty("canvas").GetProperty("nodes").EnumerateArray().Should().Contain(node => node.GetProperty("type").GetString() == "chunker.title");
        missingVersion.Should().Be(HttpStatusCode.NotFound);
        list.EnumerateArray().Should().Contain(item => item.GetProperty("id").GetString() == id && item.GetProperty("latestVersion").GetInt32() == 1);
        builtIn.EnumerateArray().Select(item => item.GetProperty("id").GetString()).Should().Contain("builtin:general").And.Contain("builtin:qa");
        exported.GetProperty("format").GetString().Should().Be(PipelineExport.CurrentFormat);
        missingExport.Should().Be(HttpStatusCode.NotFound);
        imported.Should().Be(HttpStatusCode.Created, import.ToString());
        import.GetProperty("pipeline").GetProperty("name").GetString().Should().Be("Contracts");
        import.GetProperty("missing").EnumerateArray().Should().BeEmpty();
        badImport.Should().Be(HttpStatusCode.BadRequest);
        deleted.Should().Be(HttpStatusCode.NoContent);
        gone.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_import__reports_the_models_and_node_types_the_workspace_does_not_have()
    {
        await using var host = await IngestionApiHost.StartAsync(realPipeline: true);
        using var owner = await host.OwnerAsync();
        var canvas = JsonDocument.Parse(PipelineCanvases.Of(
            [PipelineCanvases.Node("begin", "begin"), PipelineCanvases.Node("parse", "parser", new { vision = new { enabled = true, model = "eyes@nowhere@scripted" } }), PipelineCanvases.Node("chunk", "chunker.laws"), PipelineCanvases.Node("index", "indexer")],
            [PipelineCanvases.Edge("begin", "parse"), PipelineCanvases.Edge("parse", "chunk"), PipelineCanvases.Edge("chunk", "index")])).RootElement;

        var (status, body) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/pipelines/import", new { format = PipelineExport.CurrentFormat, name = "Laws", canvas, models = new[] { "summary@nowhere@scripted" } });
        var id = body.GetProperty("pipeline").GetProperty("id").GetString();
        var (_, checklist) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/pipelines/{id}:validate");

        status.Should().Be(HttpStatusCode.Created, body.ToString());
        body.GetProperty("missing").EnumerateArray().Select(item => $"{item.GetProperty("kind").GetString()}:{item.GetProperty("name").GetString()}")
            .Should().BeEquivalentTo("model:eyes@nowhere@scripted", "model:summary@nowhere@scripted", "node:chunker.laws");
        checklist.GetProperty("items").EnumerateArray().Should().Contain(item => item.GetProperty("code").GetString() == CanvasIssueCodes.ModelMissing && item.GetProperty("nodeId").GetString() == "parse");
    }
}

[Trait("Category", "Component")]
public sealed class DatasetPipelinePinningTests
{
    [Fact]
    public async Task A_dataset__keeps_its_pinned_version_after_a_new_publish__and_only_published_versions_are_selectable()
    {
        await using var host = await IngestionApiHost.StartAsync(realPipeline: true);
        using var owner = await host.OwnerAsync();
        var pipeline = await Pipelines.CreateAsync(owner, PipelineCanvases.Line());
        var draftOnly = await Pipelines.CreateAsync(owner, PipelineCanvases.Line(), name: "Draft only");
        var first = (await Pipelines.PublishAsync(owner, pipeline)).GetProperty("id").GetString();

        var (pinned, dataset) = await Pipelines.PatchDatasetAsync(owner, $"api/v1/datasets/{host.Dataset}", new { pipelineVersionId = first });
        await IngestionApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/pipelines/{pipeline}/draft", new { canvas = JsonDocument.Parse(PipelineCanvases.Line(PipelineNodeTypes.TitleChunker)).RootElement });
        var second = (await Pipelines.PublishAsync(owner, pipeline)).GetProperty("id").GetString();
        var (_, still) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{host.Dataset}");
        var (templateChanged, changed) = await Pipelines.PatchDatasetAsync(owner, $"api/v1/datasets/{host.Dataset}", new { template = "qa" });
        var (unknown, unknownBody) = await Pipelines.PatchDatasetAsync(owner, $"api/v1/datasets/{host.Dataset}", new { pipelineVersionId = draftOnly });
        var (created, createdBody) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = "Pinned from the start", embeddingModel = $"{PrismRag.Testing.Models.ScriptedModelProvider.EmbeddingModel}@main@{PrismRag.Testing.Models.ScriptedModelProvider.ProviderId}", pipelineVersionId = second });
        var (unpinned, unpinnedBody) = await Pipelines.PatchDatasetAsync(owner, $"api/v1/datasets/{host.Dataset}", new { pipelineVersionId = Guid.Empty });

        pinned.Should().Be(HttpStatusCode.OK, dataset.ToString());
        dataset.GetProperty("parsingMode").GetProperty("pipelineVersionId").GetString().Should().Be(first);
        still.GetProperty("parsingMode").GetProperty("pipelineVersionId").GetString().Should().Be(first, "a new publish does not change a dataset pinned to an earlier version");
        templateChanged.Should().Be(HttpStatusCode.OK, changed.ToString());
        changed.GetProperty("parsingMode").GetProperty("pipelineVersionId").GetString().Should().Be(first, "a change of template keeps the pin");
        unknown.Should().Be(HttpStatusCode.NotFound, "a pipeline's id, or a draft, is no published version");
        unknownBody.GetProperty("code").GetString().Should().Be(PrismRag.Knowledge.Contracts.KnowledgeErrors.PipelineVersionNotFound);
        created.Should().Be(HttpStatusCode.Created, createdBody.ToString());
        createdBody.GetProperty("parsingMode").GetProperty("pipelineVersionId").GetString().Should().Be(second);
        unpinned.Should().Be(HttpStatusCode.OK);
        unpinnedBody.GetProperty("parsingMode").TryGetProperty("pipelineVersionId", out var cleared).Should().BeTrue();
        cleared.ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_shared_pipeline__is_selectable_by_members__and_a_private_one_only_by_its_owner()
    {
        await using var host = await IngestionApiHost.StartAsync(realPipeline: true);
        using var owner = await host.OwnerAsync();
        using var member = await Pipelines.MemberAsync(host);
        var privatePipeline = await Pipelines.CreateAsync(owner, PipelineCanvases.Line(), "private", "Mine");
        var sharedPipeline = await Pipelines.CreateAsync(owner, PipelineCanvases.Line(), "workspace", "Ours");
        var privateVersion = (await Pipelines.PublishAsync(owner, privatePipeline)).GetProperty("id").GetString();
        var sharedVersion = (await Pipelines.PublishAsync(owner, sharedPipeline)).GetProperty("id").GetString();
        var (_, memberDataset) = await IngestionApiHost.SendAsync(member, HttpMethod.Post, "api/v1/datasets", new { name = "Member's", embeddingModel = $"{PrismRag.Testing.Models.ScriptedModelProvider.EmbeddingModel}@main@{PrismRag.Testing.Models.ScriptedModelProvider.ProviderId}" });
        var datasetId = memberDataset.GetProperty("id").GetString();

        var (refused, _) = await Pipelines.PatchDatasetAsync(member, $"api/v1/datasets/{datasetId}", new { pipelineVersionId = privateVersion });
        var (allowed, body) = await Pipelines.PatchDatasetAsync(member, $"api/v1/datasets/{datasetId}", new { pipelineVersionId = sharedVersion });
        var (_, seen) = await IngestionApiHost.SendAsync(member, HttpMethod.Get, "api/v1/pipelines");
        var (hidden, _) = await IngestionApiHost.SendAsync(member, HttpMethod.Get, $"api/v1/pipelines/{privatePipeline}");

        refused.Should().Be(HttpStatusCode.NotFound);
        allowed.Should().Be(HttpStatusCode.OK, body.ToString());
        seen.EnumerateArray().Select(item => item.GetProperty("id").GetString()).Should().Contain(sharedPipeline).And.NotContain(privatePipeline);
        hidden.Should().Be(HttpStatusCode.NotFound);
    }
}

[Trait("Category", "Integration")]
public sealed class CustomPipelineEndToEndTests
{
    [Fact]
    public async Task Begin_Parser_Title_chunker_Transformer_Indexer__ingests_a_fixture_document()
    {
        await using var host = await IngestionApiHost.StartAsync(runsJobs: true, realPipeline: true);
        using var owner = await host.OwnerAsync();
        var pipeline = await Pipelines.CreateAsync(owner, PipelineCanvases.Line(PipelineNodeTypes.TitleChunker));
        var version = (await Pipelines.PublishAsync(owner, pipeline)).GetProperty("id").GetString();
        (await Pipelines.PatchDatasetAsync(owner, $"api/v1/datasets/{host.Dataset}", new { pipelineVersionId = version })).Status.Should().Be(HttpStatusCode.OK);

        var uploaded = await host.UploadFilesAsync(owner, [("handbook.md", Encoding.UTF8.GetBytes("# Leave\n\nStaff have twenty-five days of leave.\n\n## Carry-over\n\nFive days may be carried over.\n\n# Travel\n\nBook travel through the portal.\n"))]);
        var settled = await host.SettledAsync(owner);
        var (_, runs) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{host.Dataset}/ingestion-runs");
        settled[uploaded["handbook.md"]].GetProperty("status").GetString().Should().Be("succeeded", runs.ToString());
        var records = await host.RecordsAsync(uploaded["handbook.md"]);

        var texts = records.Select(record => (string?)record.Fields[IndexFields.Text] ?? string.Empty).ToList();
        texts.Should().HaveCountGreaterThan(1, "the title chunker cuts the document at its headings, where the token chunker would keep it whole");
        texts.Should().Contain(text => text.Contains("Five days may be carried over.", StringComparison.Ordinal) && !text.Contains("Book travel", StringComparison.Ordinal));
    }
}

[Trait("Category", "Component")]
public sealed class PipelineServiceTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_pipeline_that_is_not_there__is_not_found_by_every_operation__and_a_caller_without_a_user_is_refused()
    {
        await using var host = await IngestionApiHost.StartAsync(realPipeline: true);
        using var owner = await host.OwnerAsync();
        var (_, me) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, "api/v1/me");
        var user = UserId.Parse(me.GetProperty("id").GetString()!);
        var team = WorkspaceId.Parse(host.Team);
        var missing = IdFactory.System.NewGuid();
        var canvas = JsonDocument.Parse(PipelineCanvases.Line()).RootElement;

        using (PrismRag.Infrastructure.Tenancy.WorkspaceScope.Begin(team, user, WorkspaceRole.Owner))
        {
            await using var scope = host.Host.App.Services.CreateAsyncScope();
            var pipelines = scope.ServiceProvider.GetRequiredService<PrismRag.Ingestion.Application.Pipelines>();
            var tests = scope.ServiceProvider.GetRequiredService<PrismRag.Ingestion.Application.PipelineTestRuns>();
            var directory = scope.ServiceProvider.GetRequiredService<PrismRag.Knowledge.Contracts.IPipelineVersionDirectory>();

            var results = new[]
            {
                (await pipelines.GetAsync(missing, Cancellation)).IsFailure,
                (await pipelines.UpdateAsync(missing, new UpdatePipelineRequest { Name = "x" }, Cancellation)).IsFailure,
                (await pipelines.DeleteAsync(missing, Cancellation)).IsFailure,
                (await pipelines.GetDraftAsync(missing, Cancellation)).IsFailure,
                (await pipelines.SaveDraftAsync(missing, new SavePipelineDraftRequest(canvas), Cancellation)).IsFailure,
                (await pipelines.ValidateAsync(missing, Cancellation)).IsFailure,
                (await pipelines.PublishAsync(missing, new PublishPipelineRequest(), Cancellation)).IsFailure,
                (await pipelines.VersionsAsync(missing, Cancellation)).IsFailure,
                (await pipelines.VersionAsync(missing, 1, Cancellation)).IsFailure,
                (await pipelines.ExportAsync(missing, null, Cancellation)).IsFailure,
                (await tests.PrepareAsync(missing, null, "a.md", new MemoryStream([1]), Cancellation)).IsFailure,
            };
            var badScope = await pipelines.CreateAsync(new CreatePipelineRequest("Scoped") { SharingScope = "everyone" }, Cancellation);
            var badCanvas = await pipelines.CreateAsync(new CreatePipelineRequest("Bad") { Canvas = JsonDocument.Parse("""{"nodes":"no"}""").RootElement }, Cancellation);
            var created = (await pipelines.CreateAsync(new CreatePipelineRequest("Edited"), Cancellation)).Value;
            var id = Guid.Parse(created.Id);
            var badUpdateScope = await pipelines.UpdateAsync(id, new UpdatePipelineRequest { SharingScope = "everyone" }, Cancellation);
            var badUpdateName = await pipelines.UpdateAsync(id, new UpdatePipelineRequest { Name = new string('n', 300) }, Cancellation);
            var badDraft = await pipelines.SaveDraftAsync(id, new SavePipelineDraftRequest(JsonDocument.Parse("""{"nodes":1}""").RootElement), Cancellation);
            var badImport = await pipelines.ImportAsync(new PipelineExport(PipelineExport.CurrentFormat, "x", null, JsonDocument.Parse("""{"kind":"agent","schemaVersion":"1.0","nodes":[],"edges":[]}""").RootElement, []), Cancellation);
            var tooLong = await pipelines.ImportAsync(new PipelineExport(PipelineExport.CurrentFormat, new string('n', 300), null, canvas, []), Cancellation);

            results.Should().AllSatisfy(failed => failed.Should().BeTrue());
            (await directory.SelectableAsync(missing, Cancellation)).Should().BeFalse();
            badScope.IsFailure.Should().BeTrue();
            badCanvas.IsFailure.Should().BeTrue();
            badUpdateScope.IsFailure.Should().BeTrue();
            badUpdateName.IsFailure.Should().BeTrue();
            badDraft.IsFailure.Should().BeTrue();
            badImport.Error.Code.Should().Be(PipelineErrors.ImportInvalid);
            tooLong.IsFailure.Should().BeTrue();
        }

        using (PrismRag.Infrastructure.Tenancy.WorkspaceScope.Begin(team))
        {
            await using var scope = host.Host.App.Services.CreateAsyncScope();
            var pipelines = scope.ServiceProvider.GetRequiredService<PrismRag.Ingestion.Application.Pipelines>();
            var created = await pipelines.CreateAsync(new CreatePipelineRequest("No user"), Cancellation);

            created.IsFailure.Should().BeTrue("a pipeline is made by a member");
        }

        await using (var unscoped = host.Host.App.Services.CreateAsyncScope())
        {
            var tests = unscoped.ServiceProvider.GetRequiredService<PrismRag.Ingestion.Application.PipelineTestRuns>();
            (await tests.PrepareAsync(missing, null, "a.md", new MemoryStream([1]), Cancellation)).IsFailure.Should().BeTrue("a test runs in a workspace");
        }
    }
}

[Trait("Category", "Unit")]
public sealed class PipelineTestOutputTests
{
    [Fact]
    public void Each_block__has_its_kind_and_its_text__in_a_test_runs_output()
    {
        Block[] blocks =
        [
            new HeadingBlock(1, "Title") { Order = 0 },
            new ParagraphBlock("Body") { Order = 0 },
            new ListItemBlock(0, false, "Item") { Order = 0 },
            new TableBlock("<table/>", [], "Caption") { Order = 0 },
            new TableBlock("<table>rows</table>", []) { Order = 0 },
            new FigureBlock("img-1", "A chart") { Order = 0 },
            new FigureBlock("img-2", null, "Described") { Order = 0 },
            new FormulaBlock("x^2") { Order = 0 },
        ];

        blocks.Select(PrismRag.Ingestion.Application.PipelineTestRuns.KindOf).Should().Equal("heading", "paragraph", "list_item", "table", "table", "figure", "figure", "other");
        blocks.Select(PrismRag.Ingestion.Application.PipelineTestRuns.TextOf).Should().Equal("Title", "Body", "Item", "Caption", "<table>rows</table>", "A chart", "Described", null);
    }

    [Fact]
    public void A_failed_run__says_its_detail__or_its_title__or_that_it_failed()
    {
        static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

        PrismRag.Ingestion.Application.PipelineTestRuns.FailureOf(Json("""{"detail":"No parser.","title":"Failed"}""")).Should().Be("No parser.");
        PrismRag.Ingestion.Application.PipelineTestRuns.FailureOf(Json("""{"title":"The run was cancelled."}""")).Should().Be("The run was cancelled.");
        PrismRag.Ingestion.Application.PipelineTestRuns.FailureOf(Json("""{"detail":1}""")).Should().Be("The test run failed.");
        PrismRag.Ingestion.Application.PipelineTestRuns.FailureOf(Json("[]")).Should().Be("The test run failed.");
    }

    [Fact]
    public void A_samples_media_type__follows_its_extension()
    {
        PrismRag.Ingestion.Application.PipelineTestRuns.MediaTypeOf("notes.md").Should().Be("text/markdown");
        PrismRag.Ingestion.Application.PipelineTestRuns.MediaTypeOf("report.pdf").Should().Be("application/pdf");
        PrismRag.Ingestion.Application.PipelineTestRuns.MediaTypeOf("blob.unknownext").Should().Be("application/octet-stream");
    }
}
