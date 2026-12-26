using System.ComponentModel;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.Tools.Scholar;

[assembly: PrismRagPlugin(typeof(ScholarToolsPlugin))]

namespace PrismRag.Plugins.Tools.Scholar;

/// <summary>Searches of public reference services (FR-TOOL-001): Wikipedia, arXiv, PubMed and GitHub.</summary>
public sealed class ScholarToolsPlugin() : PrismRagPluginBase(PluginId, "Reference search tools", PortId.AgentTool)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "tools.scholar";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddToolProvider<ScholarToolProvider>();
    }
}

/// <summary>
/// <c>wikipedia_search</c>, <c>arxiv_search</c>, <c>pubmed_search</c> and <c>github_search</c>: each queries the public
/// API of its service through the guarded client and returns the best few results as JSON. A tool's settings may give
/// <c>baseUrl</c>, for a mirror; <c>github_search</c> sends the credential of the kind <c>github-token</c> when one is named.
/// </summary>
public sealed class ScholarToolProvider : IAgentToolProvider
{
    /// <summary>The most results a search returns.</summary>
    public const int MaximumResults = 5;

    private static readonly JsonSchemaDocument _query = JsonSchemaDocument.Parse("""{"type":"object","properties":{"query":{"type":"string","description":"What to search for."}},"required":["query"]}""");

    private static readonly JsonSchemaDocument _settings = JsonSchemaDocument.Parse("""{"type":"object","properties":{"baseUrl":{"type":"string"},"language":{"type":"string"},"credential":{"type":"string"}}}""");

    private static readonly (string Name, string Description, Uri BaseUrl)[] _tools =
    [
        ("wikipedia_search", "Searches Wikipedia and returns the titles and extracts of the best articles.", new Uri("https://en.wikipedia.org/")),
        ("arxiv_search", "Searches arXiv and returns the titles, authors, abstracts and links of the best papers.", new Uri("https://export.arxiv.org/")),
        ("pubmed_search", "Searches PubMed and returns the titles, journals, dates and links of the best articles.", new Uri("https://eutils.ncbi.nlm.nih.gov/")),
        ("github_search", "Searches GitHub repositories and returns their names, descriptions, stars and links.", new Uri("https://api.github.com/")),
    ];

    /// <inheritdoc />
    public IReadOnlyList<ToolDescriptor> Describe() =>
        [.. _tools.Select(tool => new ToolDescriptor { Name = tool.Name, Description = tool.Description, ParameterSchema = _query, SettingsSchema = _settings })];

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<AITool>> CreateToolsAsync(ToolActivationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new([.. _tools.Select(tool => (AITool)AIFunctionFactory.Create(
            ([Description("What to search for.")] string query, CancellationToken token) => SearchAsync(context, tool.Name, BaseUrl(context.Settings) ?? tool.BaseUrl, query, token),
            new AIFunctionFactoryOptions { Name = tool.Name, Description = tool.Description }))]);
    }

    /// <summary>The results of one service's search, as JSON, or why there are none.</summary>
    public static async Task<string> SearchAsync(ToolActivationContext context, string tool, Uri baseUrl, string query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(baseUrl);
        if (string.IsNullOrWhiteSpace(query))
        {
            return "Give something to search for.";
        }

        var escaped = Uri.EscapeDataString(query);
        try
        {
            object results = tool switch
            {
                "wikipedia_search" => Wikipedia(await GetJsonAsync(context, new Uri(baseUrl, $"w/api.php?action=query&format=json&generator=search&gsrlimit={MaximumResults}&gsrsearch={escaped}&prop=extracts&exintro=1&explaintext=1&exlimit=max"), null, cancellationToken).ConfigureAwait(false), baseUrl),
                "arxiv_search" => Arxiv(await GetTextAsync(context, new Uri(baseUrl, $"api/query?search_query=all:{escaped}&max_results={MaximumResults}"), cancellationToken).ConfigureAwait(false)),
                "pubmed_search" => await PubMedAsync(context, baseUrl, escaped, cancellationToken).ConfigureAwait(false),
                "github_search" => GitHub(await GetJsonAsync(context, new Uri(baseUrl, $"search/repositories?q={escaped}&per_page={MaximumResults}"), await context.GetCredentialAsync("github-token", cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false)),
                _ => throw new ArgumentOutOfRangeException(nameof(tool), tool, "Not a tool of this provider."),
            };
            return JsonSerializer.Serialize(results);
        }
        catch (HttpRequestException failure)
        {
            return $"The search failed: {failure.Message}";
        }
        catch (Exception failure) when (failure is JsonException or System.Xml.XmlException or PrismRag.Abstractions.Errors.PortException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return $"The search failed: {failure.Message}";
        }
    }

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

    private static async Task<IEnumerable<object>> PubMedAsync(ToolActivationContext context, Uri baseUrl, string escaped, CancellationToken cancellationToken)
    {
        var search = await GetJsonAsync(context, new Uri(baseUrl, $"entrez/eutils/esearch.fcgi?db=pubmed&retmode=json&retmax={MaximumResults}&term={escaped}"), null, cancellationToken).ConfigureAwait(false);
        var ids = search.TryGetProperty("esearchresult", out var result) && result.TryGetProperty("idlist", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(id => id.GetString()).OfType<string>().ToList()
            : [];
        if (ids.Count == 0)
        {
            return [];
        }

        var summary = await GetJsonAsync(context, new Uri(baseUrl, $"entrez/eutils/esummary.fcgi?db=pubmed&retmode=json&id={string.Join(',', ids)}"), null, cancellationToken).ConfigureAwait(false);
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

    private static async Task<JsonElement> GetJsonAsync(ToolActivationContext context, Uri address, string? token, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Accept.ParseAdd("application/json");
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var response = await context.HttpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        return document.RootElement.Clone();
    }

    private static async Task<string> GetTextAsync(ToolActivationContext context, Uri address, CancellationToken cancellationToken)
    {
        using var response = await context.HttpClient.GetAsync(address, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    private static Uri? BaseUrl(JsonElement? settings) =>
        settings is { ValueKind: JsonValueKind.Object } given && given.TryGetProperty("baseUrl", out var value) && Uri.TryCreate(value.GetString(), UriKind.Absolute, out var address)
            ? (address.AbsoluteUri.EndsWith('/', StringComparison.Ordinal) ? address : new Uri(address.AbsoluteUri + "/"))
            : null;

    private static string? Text(JsonElement value, string property) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var found) && found.ValueKind == JsonValueKind.String ? found.GetString() : null;

    private static string? Squash(string? text) => text is null ? null : string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
