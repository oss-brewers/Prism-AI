using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using PrismRag.Abstractions.Search;
using PrismRag.Access.Contracts;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Security.Tests;

/// <summary>
/// Document access lists on every path (C6.3; L09, section 4): a tenant-shared dataset holds an open document and a
/// restricted one whose source lets only its owner, Alice, read it. Bob, an editor of the tenant, calls every route of the
/// route table and every tool of the MCP server, and nothing of the restricted document comes back: no passage, snippet,
/// claim, entity description, community report, row, citation, parsed block or name. The test is generated from the
/// route table: every route is probed here, or named with why it returns no document content, and a new route fails the
/// test until it is one or the other. The MCP tools are listed from the server and each is called.
/// </summary>
[Collection(SecurityDatabaseCollection.Name)]
[Trait("Category", "Component")]
[Trait("Category", "Security")]
public sealed partial class AccessOnEveryPathTests(PostgresFixture server) : IAsyncLifetime
{
    private const int Dimensions = 64;

    // The routes that return no document content, by the start of their pattern, with why.
    private static readonly (string Prefix, string Why)[] _noDocumentContent =
    [
        ("/api/v1/admin/", "operator routes: jobs, plugins, settings, storage and tenants, which hold no document's text; an export goes to the operator of the deployment, whom no access list binds"),
        ("/api/v1/api-keys", "keys: their names, permissions and hashes"),
        ("/api/v1/catalog/", "the catalogue of components, templates and profiles, the same for every tenant"),
        ("/api/v1/citations:attribute", "attributes the caller's own text to the sources the caller sends; it reads no document"),
        ("/api/v1/compilation-template", "compilation templates and their groups: prompts and settings, no document"),
        ("/api/v1/connectors", "the connector catalogue"),
        ("/api/v1/data-sources", "sources, links and runs: settings and counters; a run's errors name items by their source ids, not their content"),
        ("/api/v1/datasets/{datasetId}/compilation/status", "the compilation's counters"),
        ("/api/v1/datasets/{datasetId}/data-sources", "the dataset's links: settings"),
        ("/api/v1/datasets/{datasetId}/embedding-model:check", "whether a model fits the dataset"),
        ("/api/v1/datasets/{datasetId}/evaluation-sets", "evaluation sets hold the questions their author wrote; a run retrieves in its author's scope and keeps chunk ids and scores, not text"),
        ("/api/v1/datasets/{datasetId}/events", "ingestion events: document ids and statuses, a stream the test does not open"),
        ("/api/v1/datasets/{datasetId}/grants", "the dataset's grants"),
        ("/api/v1/datasets/{datasetId}/ingestion-runs", "ingestion runs: stages, timings and counters"),
        ("/api/v1/datasets/{datasetId}/metadata", "the dataset's metadata fields and their values' kinds"),
        ("/api/v1/datasets/{datasetId}/reembed", "starts a re-embedding; answers an operation"),
        ("/api/v1/datasets/{datasetId}/saved-queries", "the caller's own saved queries"),
        ("/api/v1/datasets/{datasetId}/skills", "the skills the dataset's templates name"),
        ("/api/v1/datasets/{datasetId}/stats", "counts"),
        ("/api/v1/datasets/{datasetId}/tag-source", "where the dataset's tags come from"),
        ("/api/v1/datasets/{datasetId}/tags:", "renames and merges tags; answers counts"),
        ("/api/v1/datasets/{datasetId}/tags/{tag}", "removes a tag; answers a count"),
        ("/api/v1/datasets/{datasetId}/templates", "the dataset's template pins"),
        ("/api/v1/datasets/{datasetId}/uploads", "resumable uploads of the caller's own files"),
        ("/api/v1/datasets/{datasetId}:apply-profile", "applies a profile's settings"),
        ("/api/v1/datasets/{datasetId}/documents:", "batch operations on documents the caller names: they answer counts and the ids the caller sent"),
        ("/api/v1/files", "the file manager: the caller's own uploads, not dataset documents"),
        ("/api/v1/folders", "the file manager's folders"),
        ("/api/v1/ingestion-runs", "ingestion runs: stages, timings and counters"),
        ("/api/v1/memories", "memories hold conversations and what was learnt from them, not documents"),
        ("/api/v1/oauth/", "the OAuth callback of a source"),
        ("/api/v1/operations/", "an operation's progress"),
        ("/api/v1/skills", "skills: instructions, files and prompts, no document"),
        ("/api/v1/system/", "the host's information and providers"),
        ("/api/v1/templates", "templates and their versions: settings, no document"),
        ("/api/v1/uploads/quarantine", "quarantined uploads: names and reasons, an operator's view"),
        ("/api/v1/webhook-subscriptions", "subscriptions and deliveries: events with ids, no content"),
        ("/api/v1/whoami", "the caller"),
        ("/api/v1/grants", "grants"),
        ("/mcp", "the MCP server, whose tools the tool test calls one by one"),
        ("/health", "health"),
        ("/alive", "health"),
        ("/openapi", "the published description"),
        ("/metrics", "metrics"),
    ];

    // Routes that return no document content, by method and whole pattern, with why.
    private static readonly Dictionary<(string Method, string Pattern), string> _noDocumentContentExactly = new()
    {
        [("DELETE", "/api/v1/datasets/{datasetId}")] = "removes the dataset, which only its owner may; answers no content",
    };

    private SecurityHost _host = null!;
    private Caller _alice = null!;
    private Caller _bob = null!;
    private TenantId _team;
    private string _dataset = string.Empty;
    private DocumentId _secret;
    private DocumentId _open;
    private string _secretName = string.Empty;
    private string _secretText = string.Empty;
    private string _openText = string.Empty;
    private string _bobKey = string.Empty;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await SecurityHost.StartAsync(server, new SecurityHostOptions
        {
            Plugins = [Type.GetType("PrismRag.Plugins.Analysis.Standard.AnalysisStandardPlugin, PrismRag.Plugins.Analysis.Standard", throwOnError: true)!.Assembly],
            Settings = new Dictionary<string, string?> { ["Prism:Rag:Plugins:Load:Enabled:10"] = "analysis.standard" },
        });
        _alice = await _host.SignUpAsync("alice");
        _bob = await _host.SignUpAsync("bob");
        _team = await SecurityHost.TeamAsync(_alice, $"Paths-{IdFactory.System.NewGuid():N}", (_bob, "editor"));
        var created = await SecurityHost.ReadAsync<JsonElement>(await _alice.SendAsync(HttpMethod.Post, "/api/v1/datasets", new { name = $"paths-{IdFactory.System.NewGuid():N}", sharingScope = "workspace", embeddingModel = $"{ScriptedModelProvider.EmbeddingModel}@echo@{ScriptedModelProvider.ProviderId}" }, _team));
        _dataset = created.GetProperty("id").GetString()!;
        var marker = IdFactory.System.NewGuid().ToString("N");
        _secretText = $"wombat restricted {marker}";
        _openText = $"wombat open {marker}";
        (_secret, _secretName) = await UploadAsync($"restricted-{marker}.txt", _secretText);
        (_open, _) = await UploadAsync($"open-{marker}.txt", _openText);
        await RestrictAsync();
        await IndexAsync();
        _bobKey = (await SecurityHost.ReadAsync<CreatedApiKeyResponse>(await _bob.SendAsync(HttpMethod.Post, "/api/v1/api-keys", new CreateApiKeyRequest("paths", ["datasets:read"]), _team))).Secret;
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public void Every_route__is_probed__or_named_with_why_it_returns_no_document_content()
    {
        var probed = Probes().Select(probe => (probe.Method, probe.Pattern)).ToHashSet();

        var unknown = Routes().Where(route => !probed.Contains(route) && !_noDocumentContentExactly.ContainsKey(route) && !_noDocumentContent.Any(entry => route.Pattern.StartsWith(entry.Prefix, StringComparison.Ordinal)))
            .Select(route => $"{route.Method} {route.Pattern}")
            .ToList();
        var stale = probed.Where(probe => !Routes().Contains(probe)).Select(probe => $"{probe.Method} {probe.Pattern}").ToList();

        unknown.Should().BeEmpty("a route that returns content is probed here, and one that returns none is named with why");
        stale.Should().BeEmpty("every probe is of a route the host serves");
    }

    [Fact]
    public async Task The_control__alice_reads_the_restricted_document__so_that_the_probes_would_see_it()
    {
        using var response = await _alice.SendAsync(HttpMethod.Post, "/api/v1/retrieval", new { question = "wombat", datasets = new[] { _dataset } }, _team);

        (await response.Content.ReadAsStringAsync(Cancellation)).Should().Contain(_secretText);
    }

    [Fact]
    public async Task Every_probed_route__leaves_the_restricted_document_out__and_one_that_names_it__does_not_find_it()
    {
        var failures = new List<string>();
        var answers = new List<string>();
        foreach (var probe in Probes().OrderBy(probe => probe.Method == "DELETE" ? 1 : 0))
        {
            using var response = await _bob.SendAsync(new HttpMethod(probe.Method), Fill(probe.Pattern) + probe.Query, probe.Body, _team);
            var body = await response.Content.ReadAsStringAsync(Cancellation);
            answers.Add(body);
            if (Leaks(body))
            {
                failures.Add($"{probe.Method} {probe.Pattern}: the restricted document's content or name came back");
            }

            if (probe.NamesRestricted && response.IsSuccessStatusCode)
            {
                failures.Add($"{probe.Method} {probe.Pattern}: {(int)response.StatusCode} for the restricted document");
            }

            if ((int)response.StatusCode >= 500)
            {
                failures.Add($"{probe.Method} {probe.Pattern}: {(int)response.StatusCode} {body}");
            }
        }

        failures.Should().BeEmpty();
        answers.Should().Contain(answer => answer.Contains(_openText, StringComparison.Ordinal), "the probes reach the open document, so they would reach the restricted one");
    }

    [Fact]
    public async Task Every_mcp_tool__leaves_the_restricted_document_out()
    {
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri("https://localhost/mcp"),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {_bobKey}" },
            },
            _host.App.GetTestClient(),
            ownsHttpClient: true);
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: Cancellation);
        var tools = await client.ListToolsAsync(cancellationToken: Cancellation);
        var answers = new List<string>();

        foreach (var tool in tools)
        {
            // Once naming the restricted document, once naming none, so that a tool that reads every document is asked too.
            answers.Add(JsonSerializer.Serialize(await client.CallToolAsync(tool.Name, Arguments(tool.JsonSchema, nameDocument: true), cancellationToken: Cancellation)));
            answers.Add(JsonSerializer.Serialize(await client.CallToolAsync(tool.Name, Arguments(tool.JsonSchema, nameDocument: false), cancellationToken: Cancellation)));
        }

        tools.Should().NotBeEmpty();
        answers.Should().Contain(answer => answer.Contains(_openText, StringComparison.Ordinal), "a tool reads the open document");
        answers.Should().NotContain(answer => Leaks(answer));
    }

    // The routes that return content, each with a request that would return the restricted document if a path skipped
    // its access list: by its id where the route names a document, by a question or a pattern that matches it otherwise.
    private List<Probe> Probes()
    {
        var datasets = new[] { _dataset };
        const string Documents = "/api/v1/datasets/{datasetId}/documents";
        const string Document = Documents + "/{documentId}";
        return
        [
            new("GET", Documents),
            new("POST", Documents, Body: new { }),
            new("GET", Document, NamesRestricted: true),
            new("PATCH", Document, Body: new { name = "renamed.txt" }, NamesRestricted: true),
            new("DELETE", Document, NamesRestricted: true),
            new("GET", Document + "/chunks", NamesRestricted: true),
            new("POST", Document + "/chunks", Body: new { content = "added" }, NamesRestricted: true),
            new("PATCH", Document + "/chunks/{chunkId}", Body: new { content = "changed" }, NamesRestricted: true),
            new("DELETE", Document + "/chunks/{chunkId}", NamesRestricted: true),
            new("POST", Document + "/chunks:batch", Body: new { delete = new[] { "x" } }, NamesRestricted: true),
            new("GET", Document + "/claims", NamesRestricted: true),
            new("GET", Document + "/content", NamesRestricted: true),
            new("GET", Document + "/edits", NamesRestricted: true),
            new("GET", Document + "/images/{imageId}", NamesRestricted: true),
            new("GET", Document + "/parsed", NamesRestricted: true),
            new("GET", Document + "/structure", NamesRestricted: true),
            new("GET", Document + "/thumbnail", NamesRestricted: true),
            new("GET", "/api/v1/documents/{documentId}", NamesRestricted: true),
            new("PATCH", "/api/v1/documents/{documentId}", Body: new { name = "renamed.txt" }, NamesRestricted: true),
            new("DELETE", "/api/v1/documents/{documentId}", NamesRestricted: true),
            new("GET", "/api/v1/datasets"),
            new("POST", "/api/v1/datasets", Body: new { }),
            new("GET", "/api/v1/datasets/{datasetId}"),
            new("PATCH", "/api/v1/datasets/{datasetId}", Body: new { }),
            new("GET", "/api/v1/datasets/{datasetId}/edits"),
            new("GET", "/api/v1/datasets/{datasetId}/tags"),
            new("GET", "/api/v1/datasets/{datasetId}/navigation"),
            new("GET", "/api/v1/datasets/{datasetId}/navigation/{nodeId}/children"),
            new("GET", "/api/v1/datasets/{datasetId}/graph/entities", Query: "?q=wombat"),
            new("GET", "/api/v1/datasets/{datasetId}/graph/communities"),
            new("GET", "/api/v1/datasets/{datasetId}/graph/community", Query: "?key=wombat"),
            new("GET", "/api/v1/datasets/{datasetId}/graph/neighbours", Query: "?key=wombat"),
            new("GET", "/api/v1/datasets/{datasetId}/artifacts"),
            new("GET", "/api/v1/datasets/{datasetId}/artifacts/graph"),
            new("GET", "/api/v1/datasets/{datasetId}/artifacts/{artifactId}"),
            new("PUT", "/api/v1/datasets/{datasetId}/artifacts/{artifactId}", Body: new { }),
            new("DELETE", "/api/v1/datasets/{datasetId}/artifacts/{artifactId}"),
            new("POST", "/api/v1/datasets/{datasetId}/artifacts:regenerate", Body: new { }),
            new("POST", "/api/v1/retrieval", Body: new { question = "wombat", datasets }),
            new("POST", "/api/v1/retrieval/comparison", Body: new { question = "wombat", datasets, first = new { }, second = new { keywordWeight = 1.0 } }),
            new("POST", "/api/v1/answers", Body: new { question = "wombat", datasets }),
            new("POST", "/api/v1/tools/grep-chunks", Body: new { datasets, pattern = "wombat" }),
            new("POST", "/api/v1/tools/search-keyword-chunks", Body: new { datasets, queries = new[] { "wombat" } }),
            new("POST", "/api/v1/tools/search-semantic-chunks", Body: new { datasets, queries = new[] { "wombat" } }),
            new("POST", "/api/v1/tools/read-chunks", Body: new { datasets, document = _secret.ToString(), neighbours = 2 }, NamesRestricted: true),
            new("POST", "/api/v1/tools/navigate-structure", Body: new { datasets, document = _secret.ToString() }, NamesRestricted: true),
            new("POST", "/api/v1/tools/navigate-tree", Body: new { datasets, query = "wombat" }),
            new("POST", "/api/v1/tools/graph-neighbours", Body: new { datasets, entity = "wombat" }),
            new("POST", "/api/v1/tools/search-metadata", Body: new { datasets, conditions = new[] { new { key = "name", @operator = "contains", value = "restricted" } } }),
        ];
    }

    private IEnumerable<(string Method, string Pattern)> Routes() =>
        ((IEndpointRouteBuilder)_host.App).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET"])
                .Where(method => method != HttpMethods.Head && method != HttpMethods.Options)
                .Select(method => (method, Normalise(endpoint.RoutePattern.RawText))))
            .Distinct();

    // A pattern as the probes write it: rooted, without constraints or defaults.
    private static string Normalise(string? pattern) =>
        "/" + Constraint().Replace((pattern ?? string.Empty).TrimStart('/'), "{$1}");

    private string Fill(string pattern) => pattern
        .Replace("{datasetId}", _dataset, StringComparison.Ordinal)
        .Replace("{documentId}", _secret.ToString(), StringComparison.Ordinal)
        .Replace("{chunkId}", $"{_secret}-0", StringComparison.Ordinal)
        .Replace("{imageId}", "image-0", StringComparison.Ordinal)
        .Replace("{nodeId}", _secret.ToString(), StringComparison.Ordinal)
        .Replace("{artifactId}", Guid.CreateVersion7().ToString(), StringComparison.Ordinal);

    private bool Leaks(string body) =>
        body.Contains(_secretText, StringComparison.Ordinal) || body.Contains(_secretName, StringComparison.Ordinal);

    // The arguments of a tool by the names of its parameters; any other parameter keeps its default.
    private Dictionary<string, object?> Arguments(JsonElement schema, bool nameDocument)
    {
        var arguments = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (!schema.TryGetProperty("properties", out var properties))
        {
            return arguments;
        }

        foreach (var property in properties.EnumerateObject())
        {
            object? value = property.Name switch
            {
                "datasetId" => _dataset,
                "datasetIds" or "datasets" => new[] { _dataset },
                "documentId" or "document" => _secret.ToString(),
                "documentIds" or "documents" => nameDocument ? new[] { _secret.ToString() } : null,
                "question" or "query" or "pattern" or "entity" => "wombat",
                "queries" => new[] { "wombat" },
                _ => null,
            };
            if (value is not null)
            {
                arguments[property.Name] = value;
            }
        }

        return arguments;
    }

    private async Task<(DocumentId Id, string Name)> UploadAsync(string name, string text)
    {
        using var body = new MultipartFormDataContent();
        body.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(text)), "files", name);
        using var uploaded = await _alice.SendAsync(HttpMethod.Post, $"/api/v1/datasets/{_dataset}/documents", body, _team);
        uploaded.StatusCode.Should().Be(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync(Cancellation));
        return (DocumentId.Parse((await SecurityHost.ReadAsync<JsonElement>(uploaded)).EnumerateArray().Single().GetProperty("id").GetString()!), name);
    }

    // The restricted document's source lets Alice read it, by her address, as a connector's permission metadata would say.
    private async Task RestrictAsync()
    {
        await using var scope = _host.App.Services.CreateAsyncScope();
        using var acting = WorkspaceScope.Begin(_team, _alice.User, WorkspaceRole.Owner);
        var set = await scope.ServiceProvider.GetRequiredService<IDocumentSink>().SetAccessAsync(DatasetId.Parse(_dataset), _secret, [$"user:{_alice.Email}"], Cancellation);
        set.IsSuccess.Should().BeTrue(set.IsFailure ? set.Error.Message : string.Empty);
        set.Value.Changed.Should().BeTrue();
    }

    // The index records of both documents, as the indexer writes them: the restricted one with its principals.
    private async Task IndexAsync()
    {
        var search = _host.App.Services.GetRequiredService<ISearchIndexProvider>();
        await search.EnsureCollectionAsync(ChunkCollection.Spec(Dimensions), Cancellation);
        using var embedder = new HashEmbeddingGenerator(Dimensions);
        var dataset = DatasetId.Parse(_dataset);
        IndexRecord Record(DocumentId document, string text, string[]? principals)
        {
            var fields = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [IndexFields.Kind] = "text",
                [IndexFields.Text] = text,
                [IndexFields.Title] = text,
                [IndexFields.Ordinal] = 0,
                [IndexFields.Available] = true,
                [IndexFields.Priority] = 0.0,
                [IndexFields.Language] = "en",
                [IndexFields.ChunkId] = $"{document}-0",
            };
            if (principals is not null)
            {
                fields[IndexFields.AclPrincipals] = principals;
            }

            return new IndexRecord { Id = $"{document}-r", Workspace = _team, Dataset = dataset, Document = document, Generation = 1, Fields = fields, Vector = embedder.Embed(text) };
        }

        await search.GetIndex(CollectionName.Chunks(Dimensions)).UpsertAsync(
            [Record(_open, _openText, null), Record(_secret, _secretText, DocumentAccess.Field([DocumentAccess.User(_alice.User)]))],
            Cancellation);
        await _host.ScalarAsync<int>("UPDATE documents SET active_generation = 1, status = 'Succeeded' WHERE id = ANY(@ids) RETURNING 1", ("ids", new[] { _open.Value, _secret.Value }));
    }

    [GeneratedRegex(@"\{(\w+)(:[^}]*)?\??\}", RegexOptions.CultureInvariant)]
    private static partial Regex Constraint();

    private sealed record Probe(string Method, string Pattern, object? Body = null, string Query = "", bool NamesRestricted = false);
}
