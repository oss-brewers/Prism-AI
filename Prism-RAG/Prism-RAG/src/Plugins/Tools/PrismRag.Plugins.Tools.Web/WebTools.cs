using System.ComponentModel;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Plugins.Parsing.Web;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.Tools.Web;

[assembly: PrismRagPlugin(typeof(WebToolsPlugin))]

namespace PrismRag.Plugins.Tools.Web;

/// <summary>The web tools (FR-TOOL-001): a search of the web through the deployment's search providers, and a page fetched as its main text.</summary>
public sealed class WebToolsPlugin() : PrismRagPluginBase(PluginId, "Web search and fetch tools", PortId.AgentTool)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "tools.web";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddToolProvider<WebSearchToolProvider>().AddToolProvider<WebFetchToolProvider>();
    }
}

/// <summary>
/// <c>web_search</c>: searches the web through one of the deployment's search providers, the one its settings name
/// (<c>provider</c>) or the first; a provider that needs a key is given the credential its settings name.
/// </summary>
/// <param name="providers">The web search providers of the plugins.</param>
public sealed class WebSearchToolProvider(IEnumerable<IWebSearchProvider> providers) : IAgentToolProvider
{
    /// <summary>The tool's name.</summary>
    public const string Name = "web_search";

    /// <summary>The kind of credential a keyed provider is given.</summary>
    public const string CredentialKind = "api-key";

    /// <summary>The most results a search returns.</summary>
    public const int MaximumResults = 10;

    /// <inheritdoc />
    public IReadOnlyList<ToolDescriptor> Describe() =>
    [
        new ToolDescriptor
        {
            Name = Name,
            Description = "Searches the web and returns the titles, addresses and snippets of the best pages.",
            ParameterSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"query":{"type":"string","description":"What to search for."}},"required":["query"]}"""),
            SettingsSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"provider":{"type":"string"},"maxResults":{"type":"integer","minimum":1,"maximum":10},"credential":{"type":"string"}}}"""),
        },
    ];

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<AITool>> CreateToolsAsync(ToolActivationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var settings = context.Settings;
        var named = Text(settings, "provider");
        var provider = providers.FirstOrDefault(candidate => named is null || candidate.Descriptor.Id == named);
        var most = settings is { ValueKind: JsonValueKind.Object } given && given.TryGetProperty("maxResults", out var count) && count.TryGetInt32(out var value) ? Math.Clamp(value, 1, MaximumResults) : 5;
        return new(
        [
            AIFunctionFactory.Create(
                async ([Description("What to search for.")] string query, CancellationToken token) =>
                {
                    if (provider is null)
                    {
                        return named is null ? "No web search provider is configured." : $"The web search provider '{named}' is not configured.";
                    }

                    if (string.IsNullOrWhiteSpace(query))
                    {
                        return "Give a query to search for.";
                    }

                    var key = provider.Descriptor.RequiresCredential ? await context.GetCredentialAsync(CredentialKind, token).ConfigureAwait(false) : null;
                    var results = await provider.SearchAsync(new WebSearchRequest(query) { MaximumResults = most, ApiKey = key }, token).ConfigureAwait(false);
                    return JsonSerializer.Serialize(results.Take(most).Select(result => new { title = result.Title, url = result.Url.ToString(), snippet = result.Snippet }));
                },
                new AIFunctionFactoryOptions { Name = Name, Description = "Searches the web and returns the titles, addresses and snippets of the best pages." }),
        ]);
    }

    internal static string? Text(JsonElement? settings, string property) =>
        settings is { ValueKind: JsonValueKind.Object } given && given.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>
/// <c>web_fetch</c>: fetches a page through the guarded client, which refuses private addresses, and returns its main
/// text, read by the HTML parser with the boilerplate left out, cut to <see cref="MaximumCharacters"/>.
/// </summary>
public sealed class WebFetchToolProvider : IAgentToolProvider
{
    /// <summary>The tool's name.</summary>
    public const string Name = "web_fetch";

    /// <summary>The most characters of a page returned.</summary>
    public const int MaximumCharacters = 12_000;

    /// <summary>The most bytes of a page read.</summary>
    public const int MaximumBytes = 2 * 1024 * 1024;

    /// <inheritdoc />
    public IReadOnlyList<ToolDescriptor> Describe() =>
    [
        new ToolDescriptor
        {
            Name = Name,
            Description = "Fetches a web page by its address and returns its main text.",
            ParameterSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"url":{"type":"string","description":"The page's address, http or https."}},"required":["url"]}"""),
        },
    ];

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<AITool>> CreateToolsAsync(ToolActivationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new(
        [
            AIFunctionFactory.Create(
                ([Description("The page's address, http or https.")] string url, CancellationToken token) => FetchAsync(context, url, token),
                new AIFunctionFactoryOptions { Name = Name, Description = "Fetches a web page by its address and returns its main text." }),
        ]);
    }

    /// <summary>The main text of a page, or why it could not be read.</summary>
    public static async Task<string> FetchAsync(ToolActivationContext context, string location, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!Uri.TryCreate(location, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https"))
        {
            return "Give an absolute http or https address.";
        }

        try
        {
            using var response = await context.HttpClient.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return $"The page answered {(int)response.StatusCode}.";
            }

            var bytes = await ReadAsync(response, cancellationToken).ConfigureAwait(false);
            var type = response.Content.Headers.ContentType?.MediaType ?? "text/html";
            var text = type.Contains("html", StringComparison.OrdinalIgnoreCase) ? await MainTextAsync(context, address, bytes, cancellationToken).ConfigureAwait(false) : Encoding.UTF8.GetString(bytes);
            return text.Length > MaximumCharacters ? text[..MaximumCharacters] + "\n[The page was cut.]" : text;
        }
        catch (HttpRequestException failure)
        {
            return $"The page could not be fetched: {failure.Message}";
        }
        catch (Exception failure) when (failure is PrismRag.Abstractions.Errors.PortException)
        {
            return $"The page could not be fetched: {failure.Message}";
        }
    }

    private static async Task<byte[]> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0 && buffer.Length < MaximumBytes)
            {
                await buffer.WriteAsync(chunk.AsMemory(0, (int)Math.Min(read, MaximumBytes - buffer.Length)), cancellationToken).ConfigureAwait(false);
            }

            return buffer.ToArray();
        }
    }

    private static async Task<string> MainTextAsync(ToolActivationContext context, Uri address, byte[] bytes, CancellationToken cancellationToken)
    {
        using var content = new MemoryStream(bytes, writable: false);
        var parsed = await new HtmlParser().ParseAsync(
            new ParseRequest
            {
                Workspace = context.Workspace,
                Document = default,
                File = new SourceFileInfo(address.AbsolutePath.Length > 1 ? Path.GetFileName(address.AbsolutePath) : "page.html", "html", bytes.Length, "text/html"),
                Content = content,
                Options = new ParserOptions { Settings = JsonSerializer.SerializeToElement(new { removeBoilerplate = true, baseUrl = address.ToString() }) },
            },
            new Progress<StageProgress>(),
            cancellationToken).ConfigureAwait(false);
        return string.Join("\n\n", parsed.Blocks.Select(BlockText).Where(text => text.Length > 0));
    }

    private static string BlockText(Block block) => block switch
    {
        HeadingBlock heading => heading.Text,
        ParagraphBlock paragraph => paragraph.Text,
        ListItemBlock item => "- " + item.Text,
        CodeBlock code => code.Text,
        _ => string.Empty,
    };
}
