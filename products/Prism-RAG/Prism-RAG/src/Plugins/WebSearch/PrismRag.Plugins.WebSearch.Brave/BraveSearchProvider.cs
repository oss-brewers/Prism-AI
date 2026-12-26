using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Security;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.WebSearch.Brave;

[assembly: PrismRagPlugin(typeof(BravePlugin))]

namespace PrismRag.Plugins.WebSearch.Brave;

/// <summary>The settings of <c>websearch.brave</c>, read from <c>Prism:Rag:Plugins:Catalogue:websearch.brave</c>.</summary>
public sealed class BraveOptions
{
    /// <summary>The address of the Brave Search API.</summary>
    public Uri Endpoint { get; set; } = new("https://api.search.brave.com/res/v1/");

    /// <summary>How long a search may take.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(15);
}

/// <summary>Web search through the Brave Search API, which needs a subscription key: the tool's credential of the kind <c>api-key</c>.</summary>
public sealed class BravePlugin() : PrismRagPluginBase(PluginId, "Brave web search", PortId.WebSearch)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "websearch.brave";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(BraveOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddHttpClient(BraveSearchProvider.ClientName);
        builder.AddWebSearch<BraveSearchProvider>();
    }
}

/// <summary>The Brave Search provider (TCK-WEBSEARCH): <c>web/search</c> with the key in <c>X-Subscription-Token</c>.</summary>
/// <param name="clients">The host's client factory.</param>
/// <param name="options">The API's address.</param>
/// <param name="secrets">Reveals a key given by reference.</param>
public sealed class BraveSearchProvider(IHttpClientFactory clients, BraveOptions options, ISecretStore? secrets = null) : IWebSearchProvider
{
    /// <summary>The name of its HTTP client.</summary>
    public const string ClientName = "websearch.brave";

    /// <inheritdoc />
    public WebSearchDescriptor Descriptor { get; } = new() { Id = "brave", DisplayName = "Brave Search", RequiresCredential = true };

    /// <inheritdoc />
    public async Task<IReadOnlyList<WebResult>> SearchAsync(WebSearchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var key = request.ApiKey
            ?? (request.Credential is { IsEmpty: false } reference && secrets is not null ? await secrets.RevealAsync(reference, cancellationToken).ConfigureAwait(false) : null)
            ?? throw new AuthenticationPortException("Brave Search needs a subscription key: give the tool a credential of the kind api-key.");
        var query = $"web/search?q={Uri.EscapeDataString(request.Query)}&count={Math.Clamp(request.MaximumResults, 1, 20)}"
            + (request.Language is { Length: > 0 } language ? $"&search_lang={Uri.EscapeDataString(language)}" : string.Empty)
            + (request.Region is { Length: > 0 } region ? $"&country={Uri.EscapeDataString(region)}" : string.Empty);
        var client = clients.CreateClient(ClientName);
        client.Timeout = options.Timeout;
        using var document = await SearchHttp.GetJsonAsync(client, new Uri(options.Endpoint, query), new Dictionary<string, string> { ["X-Subscription-Token"] = key }, "Brave Search", cancellationToken).ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("web", out var web) || !web.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return [.. results.EnumerateArray()
            .Select(result => (Title: SearchHttp.Text(result, "title"), Url: SearchHttp.Text(result, "url"), Snippet: SearchHttp.Text(result, "description")))
            .Where(result => result.Title is not null && Uri.TryCreate(result.Url, UriKind.Absolute, out _))
            .Take(request.MaximumResults)
            .Select(result => new WebResult(result.Title!, new Uri(result.Url!), result.Snippet ?? string.Empty))];
    }
}
