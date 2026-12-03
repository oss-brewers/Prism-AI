using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Conformance;
using PrismRag.Plugins.Nodes;
using PrismRag.Plugins.Tools.Email;
using PrismRag.Plugins.Tools.Retrieval;
using PrismRag.Plugins.Tools.Scholar;
using PrismRag.Plugins.Tools.Web;
using PrismRag.Plugins.WebSearch.Brave;
using PrismRag.Plugins.WebSearch.SearXng;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Tools.Tests;

// ---- TCK-TOOL ----------------------------------------------------------------------------------------------------

public sealed class WebSearchToolFixture : AgentToolFixture
{
    public FakeSearch Search { get; } = new(requiresKey: true);

    public override IAgentToolProvider Provider => new WebSearchToolProvider([Search]);

    public override IReadOnlyList<ToolKitCall> ValidCalls { get; } = [new("web_search", new Dictionary<string, object?> { ["query"] = "ferries" })];

    public override IReadOnlyList<ToolKitCall> InvalidCalls { get; } = [new("web_search", new Dictionary<string, object?> { ["query"] = "" })];

    public override IReadOnlyDictionary<string, string> Credentials { get; } = new Dictionary<string, string> { ["api-key"] = "kit-secret-search-key" };
}

public sealed class WebFetchToolFixture : AgentToolFixture
{
    private readonly ProviderHttpScript _script = new();

    public override IAgentToolProvider Provider { get; } = new WebFetchToolProvider();

    public override HttpClient Client { get; } = KitClients.Kit();

    public override IReadOnlyList<ScriptedHttpRequest> Requests => _script.Requests;

    public override IReadOnlyList<ToolKitCall> ValidCalls => [new("web_fetch", new Dictionary<string, object?> { ["url"] = new Uri(_script.Address, "guide.html").ToString() })];

    public override IReadOnlyList<ToolKitCall> InvalidCalls { get; } = [new("web_fetch", new Dictionary<string, object?> { ["url"] = "not an address" }), new("web_fetch", new Dictionary<string, object?> { ["url"] = "ftp://example.org/file" })];

    public override ValueTask InitializeAsync()
    {
        for (var i = 0; i < 10; i++)
        {
            _script.Enqueue("/guide.html", new ScriptedHttpResponse(200, "<html><body><nav>Menu</nav><main><h1>Guide</h1><p>Take the evening train.</p></main></body></html>", "text/html"));
        }

        return base.InitializeAsync();
    }

    public override async ValueTask DisposeAsync()
    {
        _script.Dispose();
        Client.Dispose();
        await base.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}

public sealed class RetrievalToolFixture : AgentToolFixture
{
    private readonly FakeRetrieval _retrieval = new(FakeRetrieval.Chunk("The archive opens at nine."));

    public override IAgentToolProvider Provider { get; } = new RetrievalToolProvider();

    public override IReadOnlyList<ToolKitCall> ValidCalls { get; } = [new("search_datasets", new Dictionary<string, object?> { ["query"] = "opening hours" })];

    public override IReadOnlyList<ToolKitCall> InvalidCalls { get; } = [new("search_datasets", new Dictionary<string, object?> { ["query"] = " " })];

    public override JsonElement? Settings(string tool) => JsonSerializer.SerializeToElement(new { datasets = new[] { DatasetId.New().ToString() }, topN = 3 });

    public override object? Service(Type serviceType) => serviceType == typeof(IRetrievalService) ? _retrieval : null;
}

public sealed class ScholarToolFixture : AgentToolFixture
{
    private readonly ProviderHttpScript _script = new();

    public override IAgentToolProvider Provider { get; } = new ScholarToolProvider();

    public override HttpClient Client { get; } = KitClients.Kit();

    public override IReadOnlyList<ScriptedHttpRequest> Requests => _script.Requests;

    public override IReadOnlyDictionary<string, string> Credentials { get; } = new Dictionary<string, string> { ["github-token"] = "kit-secret-github-token" };

    public override IReadOnlyList<ToolKitCall> ValidCalls { get; } =
    [
        new("wikipedia_search", new Dictionary<string, object?> { ["query"] = "ferry" }),
        new("arxiv_search", new Dictionary<string, object?> { ["query"] = "retrieval" }),
        new("pubmed_search", new Dictionary<string, object?> { ["query"] = "sleep" }),
        new("github_search", new Dictionary<string, object?> { ["query"] = "workflow" }),
    ];

    public override IReadOnlyList<ToolKitCall> InvalidCalls { get; } = [new("wikipedia_search", new Dictionary<string, object?> { ["query"] = "" })];

    public override JsonElement? Settings(string tool) => JsonSerializer.SerializeToElement(new { baseUrl = _script.Address.ToString() });

    public override ValueTask InitializeAsync()
    {
        for (var i = 0; i < 10; i++)
        {
            _script.Enqueue("/w/api.php", new ScriptedHttpResponse(200, """{"query":{"pages":{"12":{"title":"Ferry","index":1,"extract":"A ferry carries passengers."}}}}"""));
            _script.Enqueue("/api/query", new ScriptedHttpResponse(200, """<feed xmlns="http://www.w3.org/2005/Atom"><entry><id>http://arxiv.org/abs/2401.00001</id><title>Dense  retrieval</title><summary>We study it.</summary><published>2024-01-01T00:00:00Z</published><author><name>A. Author</name></author></entry></feed>""", "application/atom+xml"));
            _script.Enqueue("/entrez/eutils/esearch.fcgi", new ScriptedHttpResponse(200, """{"esearchresult":{"idlist":["111"]}}"""));
            _script.Enqueue("/entrez/eutils/esummary.fcgi", new ScriptedHttpResponse(200, """{"result":{"uids":["111"],"111":{"uid":"111","title":"Sleep and memory","fulljournalname":"Journal of Sleep","pubdate":"2024 Jan"}}}"""));
            _script.Enqueue("/search/repositories", new ScriptedHttpResponse(200, """{"items":[{"full_name":"org/flow","description":"Workflows","stargazers_count":42,"html_url":"https://github.com/org/flow"}]}"""));
        }

        return base.InitializeAsync();
    }

    public override async ValueTask DisposeAsync()
    {
        _script.Dispose();
        Client.Dispose();
        await base.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}

public sealed class EmailToolFixture : AgentToolFixture
{
    public RecordingSender Sender { get; } = new();

    public override IAgentToolProvider Provider => new SendEmailToolProvider(Sender);

    public override IReadOnlyDictionary<string, string> Credentials { get; } = new Dictionary<string, string> { ["smtp"] = """{"host":"smtp.example.org","port":587,"from":"agent@example.org","username":"agent","password":"kit-secret-smtp-password"}""" };

    public override IReadOnlyList<ToolKitCall> ValidCalls { get; } = [new("send_email", new Dictionary<string, object?> { ["to"] = "someone@example.org", ["subject"] = "Hello", ["body"] = "A note." })];

    public override IReadOnlyList<ToolKitCall> InvalidCalls { get; } = [new("send_email", new Dictionary<string, object?> { ["to"] = "not an address", ["subject"] = "s", ["body"] = "b" }), new("send_email", new Dictionary<string, object?> { ["to"] = "a@example.org", ["subject"] = " ", ["body"] = "b" })];
}

public sealed class RecordingSender : ISmtpSender
{
    private readonly List<(SmtpSettings Settings, string To)> _sent = [];

    public IReadOnlyList<(SmtpSettings Settings, string To)> Sent => _sent;

    public Task SendAsync(SmtpSettings settings, string to, string subject, string body, CancellationToken cancellationToken)
    {
        _sent.Add((settings, to));
        return Task.CompletedTask;
    }
}

public sealed class BuiltInToolFixture : AgentToolFixture
{
    public override IAgentToolProvider Provider { get; } = new BuiltInToolProvider(new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 9, 30, 0, TimeSpan.Zero)));

    public override IReadOnlyList<ToolKitCall> ValidCalls { get; } = [new("current_time", new Dictionary<string, object?> { ["timeZone"] = null }), new("calculator", new Dictionary<string, object?> { ["expression"] = "2 + 3 * (4 - 1)" })];

    public override IReadOnlyList<ToolKitCall> InvalidCalls { get; } = [new("calculator", new Dictionary<string, object?> { ["expression"] = "2 +" }), new("current_time", new Dictionary<string, object?> { ["timeZone"] = "Nowhere/City" })];
}

public sealed class AgenticRetrievalToolFixture : AgentToolFixture
{
    private readonly FakeChunkReader _reader = new();

    public AgenticRetrievalToolFixture() => _reader.Hits.Add(FakeChunkReader.Hit("chunk1", "The archive opens at nine.", DocumentId.New()));

    public override IAgentToolProvider Provider { get; } = new AgenticRetrievalToolProvider();

    public override IReadOnlyList<ToolKitCall> ValidCalls { get; } =
    [
        new(AgenticToolNames.Grep, new Dictionary<string, object?> { ["pattern"] = "archive" }),
        new(AgenticToolNames.Keyword, new Dictionary<string, object?> { ["queries"] = new[] { "opening hours" } }),
        new(AgenticToolNames.Semantic, new Dictionary<string, object?> { ["queries"] = new[] { "when does the archive open" } }),
        new(AgenticToolNames.Metadata, new Dictionary<string, object?> { ["conditions"] = new[] { new Dictionary<string, object?> { ["key"] = "year", ["operator"] = "=", ["value"] = 2025 } } }),
        new(AgenticToolNames.List, new Dictionary<string, object?> { ["doc_id"] = "d1", ["chunk_ids"] = new[] { "1" } }),
        new(AgenticToolNames.Think, new Dictionary<string, object?> { ["thought"] = "Search first." }),
        new(AgenticToolNames.Script, new Dictionary<string, object?> { ["code"] = "console.log(6 * 7)" }),
    ];

    public override IReadOnlyList<ToolKitCall> InvalidCalls { get; } =
    [
        new(AgenticToolNames.Grep, new Dictionary<string, object?> { ["pattern"] = "" }),
        new(AgenticToolNames.Keyword, new Dictionary<string, object?> { ["queries"] = Array.Empty<string>() }),
        new(AgenticToolNames.List, new Dictionary<string, object?> { ["doc_id"] = "d1", ["chunk_ids"] = Array.Empty<string>() }),
        new(AgenticToolNames.Script, new Dictionary<string, object?> { ["code"] = "" }),
    ];

    public override JsonElement? Settings(string tool) => JsonSerializer.SerializeToElement(new { datasets = new[] { DatasetId.New().ToString() } });

    public override object? Service(Type serviceType) => serviceType == typeof(IChunkReader) ? _reader : null;
}

[Trait("Category", "Conformance")]
public sealed class WebSearchToolConformance(WebSearchToolFixture fixture) : AgentToolConformanceTests<WebSearchToolFixture>(fixture), IClassFixture<WebSearchToolFixture>;

[Trait("Category", "Conformance")]
public sealed class WebFetchToolConformance(WebFetchToolFixture fixture) : AgentToolConformanceTests<WebFetchToolFixture>(fixture), IClassFixture<WebFetchToolFixture>;

[Trait("Category", "Conformance")]
public sealed class AgenticRetrievalToolConformance(AgenticRetrievalToolFixture fixture) : AgentToolConformanceTests<AgenticRetrievalToolFixture>(fixture), IClassFixture<AgenticRetrievalToolFixture>;

[Trait("Category", "Conformance")]
public sealed class RetrievalToolConformance(RetrievalToolFixture fixture) : AgentToolConformanceTests<RetrievalToolFixture>(fixture), IClassFixture<RetrievalToolFixture>;

[Trait("Category", "Conformance")]
public sealed class ScholarToolConformance(ScholarToolFixture fixture) : AgentToolConformanceTests<ScholarToolFixture>(fixture), IClassFixture<ScholarToolFixture>;

[Trait("Category", "Conformance")]
public sealed class EmailToolConformance(EmailToolFixture fixture) : AgentToolConformanceTests<EmailToolFixture>(fixture), IClassFixture<EmailToolFixture>;

[Trait("Category", "Conformance")]
public sealed class BuiltInToolConformance(BuiltInToolFixture fixture) : AgentToolConformanceTests<BuiltInToolFixture>(fixture), IClassFixture<BuiltInToolFixture>;

// ---- TCK-WEBSEARCH -----------------------------------------------------------------------------------------------

/// <summary>The wire of a search API over the HTTP script: each answer at the provider's path, in the provider's shape.</summary>
public sealed class ScriptedSearchWire(ProviderHttpScript script, string path, Func<IReadOnlyList<(string Title, string Url, string Snippet)>, string> shape) : IWebSearchWire
{
    public IReadOnlyList<ScriptedHttpRequest> Requests => script.Requests;

    public void Reset() => script.Reset();

    public void Results(IReadOnlyList<(string Title, string Url, string Snippet)> results) => script.Enqueue(path, new ScriptedHttpResponse(200, shape(results)));

    public void Error(int status, TimeSpan? retryAfter = null) =>
        script.Enqueue(path, new ScriptedHttpResponse(status, """{"error":"scripted"}""") { Headers = retryAfter is { } wait ? new Dictionary<string, string> { ["Retry-After"] = ((int)wait.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture) } : new Dictionary<string, string>() });
}

public sealed class SearXngFixture : WebSearchFixture
{
    private readonly ProviderHttpScript _script = new();

    public SearXngFixture()
    {
        Provider = new SearXngProvider(KitClients.Factory, new SearXngOptions { Endpoint = _script.Address });
        Wire = new ScriptedSearchWire(_script, "/search", results => JsonSerializer.Serialize(new { results = results.Select(result => new { title = result.Title, url = result.Url, content = result.Snippet, score = 1.0 }) }));
    }

    public override IWebSearchProvider Provider { get; }

    public override IWebSearchWire Wire { get; }

    public override async ValueTask DisposeAsync()
    {
        _script.Dispose();
        await base.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}

public sealed class BraveFixture : WebSearchFixture
{
    private readonly ProviderHttpScript _script = new();

    public BraveFixture()
    {
        Provider = new BraveSearchProvider(KitClients.Factory, new BraveOptions { Endpoint = new Uri(_script.Address, "res/v1/") });
        Wire = new ScriptedSearchWire(_script, "/res/v1/web/search", results => JsonSerializer.Serialize(new { web = new { results = results.Select(result => new { title = result.Title, url = result.Url, description = result.Snippet }) } }));
    }

    public override IWebSearchProvider Provider { get; }

    public override IWebSearchWire Wire { get; }

    public override string? ApiKey => "kit-brave-key";

    public override async ValueTask DisposeAsync()
    {
        _script.Dispose();
        await base.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}

[Trait("Category", "Conformance")]
public sealed class SearXngConformance(SearXngFixture fixture) : WebSearchConformanceTests<SearXngFixture>(fixture), IClassFixture<SearXngFixture>;

[Trait("Category", "Conformance")]
public sealed class BraveConformance(BraveFixture fixture) : WebSearchConformanceTests<BraveFixture>(fixture), IClassFixture<BraveFixture>;
