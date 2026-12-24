using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Plugins;
using PrismRag.AI.Canvas;
using PrismRag.Infrastructure.Http;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.Tools.Http;

[assembly: PrismRagPlugin(typeof(HttpToolsPlugin))]

namespace PrismRag.Plugins.Tools.Http;

/// <summary>The HTTP request node of agent canvases (FR-AGT-021).</summary>
public sealed class HttpToolsPlugin() : PrismRagPluginBase(PluginId, "HTTP request node", PortId.WorkflowNode)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "tools.http";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddNodeFactory<HttpRequestNodeFactory>();
    }
}

/// <summary>
/// HTTP request (FR-AGT-021): a method, an address, headers, query parameters and a body, each of which may reference
/// variables; the call is made through the guarded client, which refuses private addresses, within the node's timeout,
/// and its answer read to at most <c>maxBytes</c>. It writes <c>status</c>, <c>headers</c> and <c>body</c> (parsed when
/// it is JSON). An answer that is not a success fails the node with <see cref="StatusCode"/>, which its error policy may
/// retry or turn into its error port.
/// </summary>
public sealed class HttpRequestNodeFactory : IWorkflowNodeFactory
{
    /// <summary>The code of an answer that is not a success.</summary>
    public const string StatusCode = "http.status";

    /// <summary>The code of a call that could not be made, or took too long.</summary>
    public const string CallFailedCode = "http.call_failed";

    /// <summary>The most bytes of an answer read unless the node says otherwise.</summary>
    public const int DefaultMaxBytes = 1024 * 1024;

    /// <inheritdoc />
    public NodeDescriptor Descriptor { get; } = new()
    {
        TypeId = "http-request",
        DisplayName = "HTTP request",
        Category = NodeCategory.Agent,
        Description = "Calls a web address and hands on its answer.",
        ConfigSchema = JsonSchemaDocument.Parse("""
            {"type":"object","properties":{
              "method":{"type":"string","enum":["GET","POST","PUT","PATCH","DELETE","HEAD"]},
              "url":{"type":"string","title":"Address"},
              "headers":{"type":"object","additionalProperties":{"type":"string"}},
              "query":{"type":"object","additionalProperties":{}},
              "body":{"title":"Body"},
              "timeoutMs":{"type":"integer","minimum":100,"maximum":300000},
              "maxBytes":{"type":"integer","minimum":1,"maximum":10485760},
              "responseType":{"type":"string","enum":["auto","json","text"]}
            },"required":["url"]}
            """),
        Outputs = [new NodePort(CanvasEdge.DefaultPort, "message")],
        OutputValues =
        [
            new NodeValue("status", NodeValueTypes.Number, "The answer's status code."),
            new NodeValue("headers", NodeValueTypes.Object, "The answer's headers."),
            new NodeValue("body", NodeValueTypes.Any, "The answer's body: JSON when it is, text otherwise."),
            new NodeValue("truncated", NodeValueTypes.Boolean, "Whether the body was cut at the size limit."),
        ],
        UiHints = new Dictionary<string, string>(StringComparer.Ordinal) { ["icon"] = "http" }.ToFrozenDictionary(StringComparer.Ordinal),
    };

    /// <inheritdoc />
    public ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph) => ValidationOutcome.Valid;

    /// <inheritdoc />
    public ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new Executor(context.ExecutorId, node, context.Services);
    }

    /// <summary>The address of a call: the given one with the query parameters added.</summary>
    public static Uri Address(string target, JsonElement? query)
    {
        if (!Uri.TryCreate(target, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https"))
        {
            throw new NodeFailedException(RunLimits.InputFailedCode, $"'{target}' is not an absolute http or https address.");
        }

        if (query is not { ValueKind: JsonValueKind.Object } parameters || !parameters.EnumerateObject().Any())
        {
            return address;
        }

        var text = new StringBuilder(address.Query.TrimStart('?'));
        foreach (var parameter in parameters.EnumerateObject())
        {
            text.Append(text.Length > 0 ? "&" : string.Empty).Append(Uri.EscapeDataString(parameter.Name)).Append('=')
                .Append(Uri.EscapeDataString(parameter.Value.ValueKind == JsonValueKind.String ? parameter.Value.GetString()! : parameter.Value.GetRawText()));
        }

        return new UriBuilder(address) { Query = text.ToString() }.Uri;
    }

    private sealed class Executor : NodeExecutor
    {
        private readonly IGuardedHttpClientFactory? _clients;

        public Executor(string executorId, NodeDefinition node, IServiceProvider services)
            : base(executorId, node, services) => _clients = services.GetService<IGuardedHttpClientFactory>();

        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var config = execution.Inputs;
            var clients = _clients ?? throw new NodeFailedException(CallFailedCode, "This host has no outbound HTTP client.");
            var method = new HttpMethod(Text(config, "method") ?? "GET");
            var address = Address(Text(config, "url") ?? string.Empty, config.TryGetProperty("query", out var query) ? query : null);
            var maxBytes = config.TryGetProperty("maxBytes", out var most) && most.TryGetInt32(out var limit) ? limit : DefaultMaxBytes;
            using var request = new HttpRequestMessage(method, address);
            if (config.TryGetProperty("body", out var body) && body.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) && method != HttpMethod.Get && method != HttpMethod.Head)
            {
                request.Content = body.ValueKind == JsonValueKind.String
                    ? new StringContent(body.GetString()!, Encoding.UTF8, "text/plain")
                    : new StringContent(body.GetRawText(), Encoding.UTF8, "application/json");
            }

            if (config.TryGetProperty("headers", out var headers) && headers.ValueKind == JsonValueKind.Object)
            {
                foreach (var header in headers.EnumerateObject().Where(header => header.Value.ValueKind == JsonValueKind.String))
                {
                    if (!request.Headers.TryAddWithoutValidation(header.Name, header.Value.GetString()) && request.Content is not null)
                    {
                        request.Content.Headers.Remove(header.Name);
                        request.Content.Headers.TryAddWithoutValidation(header.Name, header.Value.GetString());
                    }
                }
            }

            using var client = clients.CreateClient("http-request");
            if (config.TryGetProperty("timeoutMs", out var timeout) && timeout.TryGetInt32(out var milliseconds))
            {
                client.Timeout = TimeSpan.FromMilliseconds(milliseconds);
            }

            HttpResponseMessage response;
            try
            {
                response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException or PortException && !cancellationToken.IsCancellationRequested)
            {
                throw new NodeFailedException(CallFailedCode, $"The call to {address.Host} failed: {failure.Message}");
            }

            using (response)
            {
                var (text, truncated) = await CappedContent.ReadAsStringAsync(response, maxBytes, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    throw new NodeFailedException(StatusCode, $"{address.Host} answered {((int)response.StatusCode).ToString(CultureInfo.InvariantCulture)}.");
                }

                var outputs = new Dictionary<string, object?>
                {
                    ["status"] = (int)response.StatusCode,
                    ["headers"] = response.Headers.Concat(response.Content.Headers).ToDictionary(header => header.Key, header => string.Join(", ", header.Value), StringComparer.Ordinal),
                    ["body"] = Body(text, truncated, Text(config, "responseType") ?? "auto", response.Content.Headers.ContentType?.MediaType),
                    ["truncated"] = truncated,
                };
                return NodeResult.WithOutputs(outputs);
            }
        }

        // The body as JSON when it is asked for, or when its type says so and it reads as JSON; as text otherwise.
        private static object Body(string text, bool truncated, string responseType, string? mediaType)
        {
            if (responseType == "text" || truncated || (responseType == "auto" && mediaType?.Contains("json", StringComparison.OrdinalIgnoreCase) != true))
            {
                return text;
            }

            try
            {
                using var document = JsonDocument.Parse(text);
                return document.RootElement.Clone();
            }
            catch (JsonException)
            {
                return responseType == "json" ? throw new NodeFailedException(StatusCode, "The answer is not JSON.") : text;
            }
        }

        private static string? Text(JsonElement value, string property) =>
            value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var found) && found.ValueKind == JsonValueKind.String ? found.GetString() : null;
    }
}
