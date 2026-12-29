using System.Net.Http.Headers;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Extensions.AI;
using Prism.Studio.Extensions;
using Prism.Studio.Infrastructure.Http;
using Prism.Studio.Plans;

namespace Prism.Studio.Plugins.Tools.Scholar;

/// <summary>The reference search tools (moved from Prism-RAG by its C3.3; re-seated by T7.5): <c>scholar_search</c>, one tool source for
/// Wikipedia, arXiv, PubMed and GitHub.</summary>
public sealed class ScholarToolsPlugin : IStudioPlugin
{
    /// <inheritdoc />
    public string Id => "tools.scholar";

    /// <inheritdoc />
    public void Register(StudioPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddToolSource<ScholarSearchToolSource>();
    }
}

/// <summary><c>scholar_search</c>: searches the reference service the tool's settings name (<c>service</c>: <c>wikipedia</c>, <c>arxiv</c>,
/// <c>pubmed</c> or <c>github</c>, at its public address or the settings' <c>baseUrl</c>) through the guarded client, and answers with the best
/// results as JSON; GitHub is given the tool's credential as a token where it has one.</summary>
/// <param name="clients">The guarded client.</param>
public sealed class ScholarSearchToolSource(GuardedHttpClientFactory clients) : IToolSource
{
    /// <summary>The most results a search returns.</summary>
    public const int MaximumResults = 5;

    /// <summary>The services, with their public addresses.</summary>
    public static IReadOnlyDictionary<string, Uri> Services { get; } = new Dictionary<string, Uri>(StringComparer.Ordinal)
    {
        ["wikipedia"] = new("https://en.wikipedia.org/"),
        ["arxiv"] = new("https://export.arxiv.org/"),
        ["pubmed"] = new("https://eutils.ncbi.nlm.nih.gov/"),
        ["github"] = new("https://api.github.com/"),
    };

    /// <inheritdoc />
    public string Kind => "scholar_search";

    /// <inheritdoc />
    public JsonElement SettingsSchema { get; } = JsonElement.Parse("""
        { "type": "object", "required": ["service"], "properties": {
            "service": { "enum": ["wikipedia", "arxiv", "pubmed", "github"] }, "baseUrl": { "type": "string", "format": "uri" } } }
        """);

    /// <summary>The results of one service's search, as JSON, or why there are none.</summary>
    public async Task<string> SearchAsync(string service, Uri baseUrl, string query, string? token, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(baseUrl);
        if (string.IsNullOrWhiteSpace(query))
        {
            return "Give something to search for.";
        }

        var escaped = Uri.EscapeDataString(query);
        try
        {
            object results = service switch
            {
                "wikipedia" => Wikipedia(await GetJsonAsync(clients, new Uri(baseUrl, $"w/api.php?action=query&format=json&generator=search&gsrlimit={MaximumResults}&gsrsearch={escaped}&prop=extracts&exintro=1&explaintext=1&exlimit=max"), null, cancellationToken), baseUrl),
                "arxiv" => Arxiv(await GetTextAsync(new Uri(baseUrl, $"api/query?search_query=all:{escaped}&max_results={MaximumResults}"), cancellationToken)),
                "pubmed" => await PubMedAsync(clients, baseUrl, escaped, cancellationToken),
                "github" => GitHub(await GetJsonAsync(clients, new Uri(baseUrl, $"search/repositories?q={escaped}&per_page={MaximumResults}"), token, cancellationToken)),
                _ => throw new ArgumentOutOfRangeException(nameof(service), service, "Not a service of this tool."),
            };
            return JsonSerializer.Serialize(results);
        }
        catch (Exception failure) when (failure is HttpRequestException or JsonException or System.Xml.XmlException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return $"The search failed: {failure.Message}";
        }
    }

    /// <inheritdoc />
    public ValueTask<AIFunction> CreateAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(activation);
        var service = Text(tool.Source.Settings, "service") ?? "wikipedia";
        var baseUrl = Uri.TryCreate(Text(tool.Source.Settings, "baseUrl"), UriKind.Absolute, out var given)
            ? (given.AbsoluteUri.EndsWith('/') ? given : new Uri(given.AbsoluteUri + "/"))
            : Services.GetValueOrDefault(service) ?? Services["wikipedia"];
        return ValueTask.FromResult(AIFunctionFactory.Create(async (string query, CancellationToken token) =>
        {
            var credential = tool.Credential is { Length: > 0 } name && activation.ReadCredential is { } read ? await read(name, token) : null;
            return await SearchAsync(service, baseUrl, query, credential, token);
        }, tool.Descriptor.Name, tool.Descriptor.Description));
    }

    /// <inheritdoc />
    public ValueTask<ToolTestResult> TestAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct) =>
        ValueTask.FromResult(new ToolTestResult(true, "The reference search reaches public services; it needs no test."));

    internal static IEnumerable<object> Wikipedia(JsonElement json, Uri baseUrl) =>
        json.TryGetProperty("query", out var query) && query.TryGetProperty("pages", out var pages) && pages.ValueKind == JsonValueKind.Object
            ? pages.EnumerateObject().Select(page => page.Value)
                .OrderBy(page => page.TryGetProperty("index", out var index) ? index.GetInt32() : int.MaxValue)
                .Select(page => (object)new { title = Text(page, "title"), extract = Text(page, "extract"), url = new Uri(baseUrl, "wiki/" + Uri.EscapeDataString((Text(page, "title") ?? string.Empty).Replace(' ', '_'))).ToString() })
            : [];

    internal static IEnumerable<object> Arxiv(string atom)
    {
        XNamespace ns = "http://www.w3.org/2005/Atom";
        return XDocument.Parse(atom).Root?.Elements(ns + "entry").Select(entry => (object)new
        {
            title = Squash(entry.Element(ns + "title")?.Value),
            authors = entry.Elements(ns + "author").Select(author => author.Element(ns + "name")?.Value).OfType<string>().ToArray(),
            summary = Squash(entry.Element(ns + "summary")?.Value),
            published = entry.Element(ns + "published")?.Value,
            url = entry.Element(ns + "id")?.Value,
        }) ?? [];
    }

    internal static IEnumerable<object> GitHub(JsonElement json) =>
        json.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array
            ? items.EnumerateArray().Take(MaximumResults).Select(item => (object)new
            {
                name = Text(item, "full_name"),
                description = Text(item, "description"),
                stars = item.TryGetProperty("stargazers_count", out var stars) && stars.ValueKind == JsonValueKind.Number ? stars.GetInt32() : 0,
                url = Text(item, "html_url"),
            })
            : [];

    private static async Task<IEnumerable<object>> PubMedAsync(GuardedHttpClientFactory clients, Uri baseUrl, string escaped, CancellationToken cancellationToken)
    {
        var search = await GetJsonAsync(clients, new Uri(baseUrl, $"entrez/eutils/esearch.fcgi?db=pubmed&retmode=json&retmax={MaximumResults}&term={escaped}"), null, cancellationToken);
        var ids = search.TryGetProperty("esearchresult", out var result) && result.TryGetProperty("idlist", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(id => id.GetString()).OfType<string>().ToList()
            : [];
        if (ids.Count == 0)
        {
            return [];
        }

        var summary = await GetJsonAsync(clients, new Uri(baseUrl, $"entrez/eutils/esummary.fcgi?db=pubmed&retmode=json&id={string.Join(',', ids)}"), null, cancellationToken);
        return summary.TryGetProperty("result", out var found)
            ? ids.Where(id => found.TryGetProperty(id, out _)).Select(id => found.GetProperty(id)).Select(article => (object)new
            {
                title = Text(article, "title"),
                journal = Text(article, "fulljournalname") ?? Text(article, "source"),
                published = Text(article, "pubdate"),
                url = $"https://pubmed.ncbi.nlm.nih.gov/{Text(article, "uid")}/",
            })
            : [];
    }

    private static async Task<JsonElement> GetJsonAsync(GuardedHttpClientFactory clients, Uri address, string? token, CancellationToken cancellationToken)
    {
        using var client = clients.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.UserAgent.ParseAdd("PrismAIStudio/1.0");
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var response = await client.SendAsync(request, timeout.Token);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
        return document.RootElement.Clone();
    }

    private async Task<string> GetTextAsync(Uri address, CancellationToken cancellationToken)
    {
        using var client = clients.CreateClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var response = await client.GetAsync(address, timeout.Token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(timeout.Token);
    }

    private static string? Text(JsonElement value, string property) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var found) && found.ValueKind == JsonValueKind.String ? found.GetString() : null;

    private static string? Squash(string? text) => text is null ? null : string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
