using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Prism.Studio.Extensions;
using Prism.Studio.Infrastructure.Http;
using Prism.Studio.Plans;

namespace Prism.Studio.Plugins.Tools.Web;

/// <summary>The web tools (moved from Prism-RAG by its C3.3; re-seated by T7.5): <c>web_search</c> and <c>web_page</c>, each a tool source.</summary>
public sealed class WebToolsPlugin : IStudioPlugin
{
    /// <inheritdoc />
    public string Id => "tools.web";

    /// <inheritdoc />
    public void Register(StudioPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddToolSource<WebSearchToolSource>().AddToolSource<WebPageToolSource>();
    }
}

/// <summary>What the web tools share.</summary>
internal static class WebText
{
    public static string? Text(JsonElement value, string property) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var found) && found.ValueKind == JsonValueKind.String ? found.GetString() : null;

    public static int Integer(JsonElement value, string property, int fallback, int most) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var found) && found.TryGetInt32(out var number) ? Math.Clamp(number, 1, most) : fallback;

    public static async Task<string> GetAsync(GuardedHttpClientFactory clients, Uri address, string? bearer, int maximumBytes, CancellationToken ct)
    {
        using var client = clients.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        if (bearer is not null)
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"{address.Host} answered {(int)response.StatusCode}.", null, response.StatusCode);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, timeout.Token)) > 0 && buffer.Length < maximumBytes)
        {
            await buffer.WriteAsync(chunk.AsMemory(0, (int)Math.Min(read, maximumBytes - buffer.Length)), timeout.Token);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}

/// <summary>
/// <c>web_search</c>: searches the web through a search service with a SearXNG-style JSON interface (<c>GET {endpoint}?q=…&amp;format=json</c>,
/// answering <c>{ results: [{ title, url, content }] }</c>), the one the tool's settings name; a service that wants a key is given the tool's
/// credential as a bearer token. It answers with the titles, addresses and snippets of the best pages.
/// </summary>
/// <param name="clients">The guarded client: no private address unless the deployment allows it.</param>
public sealed class WebSearchToolSource(GuardedHttpClientFactory clients) : IToolSource
{
    /// <summary>The most results a search returns.</summary>
    public const int MaximumResults = 10;

    /// <inheritdoc />
    public string Kind => "web_search";

    /// <inheritdoc />
    public JsonElement SettingsSchema { get; } = JsonElement.Parse("""
        { "type": "object", "required": ["endpoint"], "properties": {
            "endpoint": { "type": "string", "format": "uri" }, "maxResults": { "type": "integer", "minimum": 1, "maximum": 10 } } }
        """);

    /// <summary>The results of a search service's answer.</summary>
    public static IReadOnlyList<object> Results(JsonElement answer, int most) =>
        answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array
            ? [.. results.EnumerateArray().Take(most).Select(r => (object)new { title = WebText.Text(r, "title"), url = WebText.Text(r, "url"), snippet = WebText.Text(r, "content") ?? WebText.Text(r, "snippet") })]
            : [];

    /// <inheritdoc />
    public ValueTask<AIFunction> CreateAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(activation);
        var settings = tool.Source.Settings;
        var most = WebText.Integer(settings, "maxResults", 5, MaximumResults);
        return ValueTask.FromResult(AIFunctionFactory.Create(async (string query, CancellationToken token) =>
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return "Give a query to search for.";
            }

            if (!Uri.TryCreate(WebText.Text(settings, "endpoint"), UriKind.Absolute, out var endpoint))
            {
                return "The search service's address is not set.";
            }

            var key = tool.Credential is { Length: > 0 } credential && activation.ReadCredential is { } read ? await read(credential, token) : null;
            try
            {
                var answer = await WebText.GetAsync(clients, new Uri($"{endpoint.AbsoluteUri.TrimEnd('?')}{(endpoint.Query.Length > 0 ? "&" : "?")}q={Uri.EscapeDataString(query)}&format=json"), key, 2 * 1024 * 1024, token);
                return JsonSerializer.Serialize(Results(JsonElement.Parse(answer), most));
            }
            catch (Exception exception) when (exception is HttpRequestException or JsonException or TaskCanceledException && !token.IsCancellationRequested)
            {
                return $"The search failed: {exception.Message}";
            }
        }, tool.Descriptor.Name, tool.Descriptor.Description));
    }

    /// <inheritdoc />
    public async ValueTask<ToolTestResult> TestAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct)
    {
        var function = await CreateAsync(tool, activation, ct);
        var answer = (await function.InvokeAsync(new AIFunctionArguments { ["query"] = "test" }, ct))?.ToString() ?? string.Empty;
        return new ToolTestResult(answer.StartsWith('['), answer.Length <= 2000 ? answer : answer[..2000]);
    }
}

/// <summary><c>web_page</c>: fetches a page by its address through the guarded client and answers with its main text: the page without its
/// scripts, styles, navigation, headers and footers, its block elements as lines, cut at 12,000 characters.</summary>
/// <param name="clients">The guarded client.</param>
public sealed partial class WebPageToolSource(GuardedHttpClientFactory clients) : IToolSource
{
    /// <summary>The most characters of a page's text.</summary>
    public const int MaximumCharacters = 12_000;

    /// <inheritdoc />
    public string Kind => "web_page";

    /// <inheritdoc />
    public JsonElement SettingsSchema { get; } = JsonElement.Parse("""{ "type": "object" }""");

    /// <summary>The main text of an HTML page.</summary>
    public static string MainText(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        var text = Removed().Replace(html, " ");
        text = Blocks().Replace(text, "\n");
        text = Tags().Replace(text, " ");
        text = WebUtility.HtmlDecode(text);
        var lines = text.Split('\n').Select(line => Spaces().Replace(line, " ").Trim()).Where(line => line.Length > 0);
        return string.Join("\n", lines);
    }

    /// <inheritdoc />
    public ValueTask<AIFunction> CreateAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tool);
        return ValueTask.FromResult(AIFunctionFactory.Create(async (string url, CancellationToken token) =>
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https"))
            {
                return "Give an absolute http or https address.";
            }

            try
            {
                var page = await WebText.GetAsync(clients, address, null, 2 * 1024 * 1024, token);
                var text = page.TrimStart().StartsWith('<') ? MainText(page) : page;
                return text.Length > MaximumCharacters ? text[..MaximumCharacters] + "\n[The page was cut.]" : text;
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException && !token.IsCancellationRequested)
            {
                return $"The page could not be fetched: {exception.Message}";
            }
        }, tool.Descriptor.Name, tool.Descriptor.Description));
    }

    /// <inheritdoc />
    public ValueTask<ToolTestResult> TestAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct) =>
        ValueTask.FromResult(new ToolTestResult(true, "The page tool fetches the address it is given; it needs no test."));

    [GeneratedRegex(@"<(script|style|noscript|nav|header|footer|aside|svg|template)\b[^>]*>.*?</\1\s*>|<!--.*?-->", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Removed();

    [GeneratedRegex(@"</?(p|div|br|li|h[1-6]|tr|section|article|blockquote|pre|ul|ol|table)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex Blocks();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"[ \t\r\f\v]+")]
    private static partial Regex Spaces();
}
