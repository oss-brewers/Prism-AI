using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.WebSearch.SearXng;

[assembly: PrismRagPlugin(typeof(SearXngPlugin))]

namespace PrismRag.Plugins.WebSearch.SearXng;

/// <summary>The settings of <c>websearch.searxng</c>, read from <c>Prism:Rag:Plugins:Catalogue:websearch.searxng</c>.</summary>
public sealed class SearXngOptions
{
    /// <summary>The address of the SearXNG instance; searches fail until it is set.</summary>
    public Uri? Endpoint { get; set; }

    /// <summary>How long a search may take.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(15);
}

/// <summary>Web search through a SearXNG instance, which needs no key: its JSON API at <c>/search?format=json</c>.</summary>
public sealed class SearXngPlugin() : PrismRagPluginBase(PluginId, "SearXNG web search", PortId.WebSearch)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "websearch.searxng";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(SearXngOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddHttpClient(SearXngProvider.ClientName);
        builder.AddWebSearch<SearXngProvider>();
    }
}

/// <summary>The SearXNG search provider (TCK-WEBSEARCH).</summary>
/// <param name="clients">The host's client factory.</param>
/// <param name="options">The instance's address.</param>
public sealed class SearXngProvider(IHttpClientFactory clients, SearXngOptions options) : IWebSearchProvider
{
    /// <summary>The name of its HTTP client.</summary>
    public const string ClientName = "websearch.searxng";

    /// <inheritdoc />
    public WebSearchDescriptor Descriptor { get; } = new() { Id = "searxng", DisplayName = "SearXNG", RequiresCredential = false };

    /// <inheritdoc />
    public async Task<IReadOnlyList<WebResult>> SearchAsync(WebSearchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var endpoint = options.Endpoint ?? throw new PermanentPortException("No SearXNG instance is configured: set Prism:Rag:Plugins:Catalogue:websearch.searxng:Endpoint.");
        var query = $"search?format=json&q={Uri.EscapeDataString(request.Query)}" + (request.Language is { Length: > 0 } language ? $"&language={Uri.EscapeDataString(language)}" : string.Empty);
        var client = clients.CreateClient(ClientName);
        client.Timeout = options.Timeout;
        using var document = await SearchHttp.GetJsonAsync(client, new Uri(endpoint, query), headers: null, "SearXNG", cancellationToken).ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return [.. results.EnumerateArray()
            .Select(result => (Title: SearchHttp.Text(result, "title"), Url: SearchHttp.Text(result, "url"), Snippet: SearchHttp.Text(result, "content"), Score: result.TryGetProperty("score", out var score) && score.ValueKind == JsonValueKind.Number ? score.GetDouble() : (double?)null, Published: SearchHttp.Text(result, "publishedDate")))
            .Where(result => result.Title is not null && Uri.TryCreate(result.Url, UriKind.Absolute, out _))
            .Take(request.MaximumResults)
            .Select(result => new WebResult(result.Title!, new Uri(result.Url!), result.Snippet ?? string.Empty)
            {
                Score = result.Score,
                PublishedAt = DateTimeOffset.TryParse(result.Published, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var published) ? published : null,
            })];
    }
}
