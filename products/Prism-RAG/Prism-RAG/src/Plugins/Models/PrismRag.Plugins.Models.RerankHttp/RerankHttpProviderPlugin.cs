using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Security;
using PrismRag.Plugins.Models.RerankHttp;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(ModelsRerankHttpPlugin))]

namespace PrismRag.Plugins.Models.RerankHttp;

/// <summary>The provider of rerank models over HTTP, under the provider id <c>rerank-http</c> (FR-MOD-017).</summary>
public sealed class ModelsRerankHttpPlugin() : PrismRagPluginBase(PluginId, "Rerank models over HTTP", PortId.ModelProvider)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "models.rerank-http";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddModelProvider<HttpRerankProviderPlugin>();

        // On the gateway path (C2.1) the same client serves Prism Gateway's reranking models (C2.2).
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<Prism.Gateway.Providers.IModelProvider, GatewayRerankProvider>());
    }
}

/// <summary>
/// The wire format of a rerank API (<c>dialect</c> setting). <c>cohere</c>, <c>jina</c> and <c>voyage</c> send the query
/// and the documents to <c>{endpoint}/rerank</c> with the model and answer a relevance score by index; <c>tei</c>
/// (text-embeddings-inference) sends the texts without a model, which the server is started with.
/// </summary>
public enum RerankDialect
{
    /// <summary>Cohere's <c>/v2/rerank</c>: <c>documents</c>, <c>top_n</c>; <c>results[].relevance_score</c>.</summary>
    Cohere = 0,

    /// <summary>Jina's <c>/v1/rerank</c>: as Cohere's.</summary>
    Jina = 1,

    /// <summary>Voyage's <c>/v1/rerank</c>: <c>documents</c>, <c>top_k</c>; <c>data[].relevance_score</c>.</summary>
    Voyage = 2,

    /// <summary>text-embeddings-inference's <c>/rerank</c>: <c>texts</c>; an array of <c>{ index, score }</c>.</summary>
    Tei = 3,
}

/// <summary>
/// A rerank API over HTTP: a base URL, a key when the API wants one, and the dialect it speaks. It lists no models; the
/// workspace adds the rerank model by hand. Scores are normalised to 0–1: a provider's raw scores (logits) through the
/// logistic function, scores already within 0–1 as they are.
/// </summary>
public sealed class HttpRerankProviderPlugin(ISecretStore secrets, IProviderHttpClientFactory httpClients) : IModelProviderPlugin, IRerankModelFactory
{
    /// <summary>The provider's id.</summary>
    public const string ProviderId = "rerank-http";

    /// <summary>The setting of an instance's dialect.</summary>
    public const string DialectSetting = "dialect";

    /// <summary>The setting of an instance's timeout, in seconds.</summary>
    public const string TimeoutSetting = "timeoutSeconds";

    /// <inheritdoc />
    public ModelProviderDescriptor Descriptor { get; } = new()
    {
        Id = ProviderId,
        DisplayName = "Rerank API",
        Capabilities = ModelCapabilities.Rerank,
        SettingsSchema = JsonSchemaDocument.Parse("""
            {
              "type": "object",
              "properties": {
                "dialect": { "type": "string", "title": "API", "enum": ["cohere", "jina", "voyage", "tei"], "default": "cohere" },
                "timeoutSeconds": { "type": "integer", "title": "Timeout (seconds)" }
              }
            }
            """),
    };

    /// <summary>The dialect an instance's settings give; Cohere's when they give none.</summary>
    /// <exception cref="PermanentPortException">The setting names no dialect.</exception>
    public static RerankDialect DialectOf(ProviderInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return (instance.Settings.TryGetValue(DialectSetting, out var value) ? value : "cohere") switch
        {
            "cohere" => RerankDialect.Cohere,
            "jina" => RerankDialect.Jina,
            "voyage" => RerankDialect.Voyage,
            "tei" => RerankDialect.Tei,
            var other => throw new PermanentPortException($"The rerank API '{other}' is not one this provider speaks: cohere, jina, voyage or tei."),
        };
    }

    /// <inheritdoc />
    public Task<ConnectionCheck> CheckConnectionAsync(ProviderInstance instance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (instance.Endpoint is null)
        {
            return Task.FromResult(ConnectionCheck.Failure("Enter the rerank API's base URL, such as https://api.cohere.com/v2/."));
        }

        try
        {
            DialectOf(instance);
            return Task.FromResult(ConnectionCheck.Success());
        }
        catch (PermanentPortException exception)
        {
            return Task.FromResult(ConnectionCheck.Failure(exception.Message));
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(ProviderInstance instance, CancellationToken cancellationToken) =>
        throw new NotSupportedException("A rerank API does not list its models; add the rerank model by hand.");

    /// <inheritdoc />
    public IReranker CreateReranker(ProviderInstance instance, ModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(model);
        var endpoint = instance.Endpoint ?? throw new PermanentPortException("The instance has no base URL; a rerank API needs one.");
        var http = httpClients.CreateClient(instance);
        http.Timeout = instance.Settings.TryGetValue(TimeoutSetting, out var seconds) && int.TryParse(seconds, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0 ? TimeSpan.FromSeconds(value) : TimeSpan.FromSeconds(30);
        return new HttpReranker(http, new Uri(endpoint.ToString().TrimEnd('/') + "/rerank"), DialectOf(instance), model.Name, secrets, instance.Credential);
    }
}

/// <summary>A rerank model behind an HTTP API in one of its dialects.</summary>
public sealed class HttpReranker(HttpClient http, Uri address, RerankDialect dialect, string model, ISecretStore secrets, SecretRef? credential) : IReranker
{
    /// <summary>Characters a document keeps for each token of its limit, when the caller limits it.</summary>
    public const int CharactersPerToken = 4;

    /// <inheritdoc />
    public async Task<IReadOnlyList<RerankScore>> RerankAsync(string query, IReadOnlyList<string> documents, RerankOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(documents);
        if (documents.Count == 0)
        {
            return [];
        }

        var limit = options?.MaximumDocumentTokens is > 0 and var tokens ? tokens * CharactersPerToken : int.MaxValue;
        var texts = new JsonArray([.. documents.Select(document => (JsonNode?)JsonValue.Create(document.Length > limit ? document[..limit] : document))]);
        var top = options?.TopN is > 0 and var n ? Math.Min(n, documents.Count) : documents.Count;
        var body = dialect switch
        {
            RerankDialect.Tei => new JsonObject { ["query"] = query, ["texts"] = texts, ["truncate"] = true },
            RerankDialect.Voyage => new JsonObject { ["model"] = model, ["query"] = query, ["documents"] = texts, ["top_k"] = top },
            _ => new JsonObject { ["model"] = model, ["query"] = query, ["documents"] = texts, ["top_n"] = top },
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, address) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        if (credential is { } secret)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await RevealAsync(secret, cancellationToken).ConfigureAwait(false));
        }

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            throw new TransientPortException($"The rerank API could not be reached: {exception.Message}", exception);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TransientPortException("The rerank API did not answer in time.", exception);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw Failure(response, text);
            }

            return Normalise(Parse(text, documents.Count));
        }
    }

    /// <summary>The scores of an answer in the dialect, by index, each document once; an index outside the documents is left out.</summary>
    /// <exception cref="PermanentPortException">The answer is not one the dialect gives.</exception>
    public IReadOnlyList<RerankScore> Parse(string text, int count)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            var items = dialect switch
            {
                RerankDialect.Tei => root,
                RerankDialect.Voyage => root.GetProperty("data"),
                _ => root.GetProperty("results"),
            };
            var scores = new Dictionary<int, double>();
            foreach (var item in items.EnumerateArray())
            {
                var index = item.GetProperty("index").GetInt32();
                var score = item.GetProperty(dialect == RerankDialect.Tei ? "score" : "relevance_score").GetDouble();
                if (index >= 0 && index < count)
                {
                    scores[index] = score;
                }
            }

            return [.. scores.OrderBy(entry => entry.Key).Select(entry => new RerankScore(entry.Key, entry.Value))];
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new PermanentPortException($"The rerank API's answer is not one the {dialect} API gives: {exception.Message}", exception);
        }
    }

    /// <summary>The scores within 0–1: as they are when every one is, through the logistic function when any is not.</summary>
    public static IReadOnlyList<RerankScore> Normalise(IReadOnlyList<RerankScore> scores)
    {
        ArgumentNullException.ThrowIfNull(scores);
        return scores.All(score => score.Score is >= 0 and <= 1)
            ? scores
            : [.. scores.Select(score => score with { Score = 1 / (1 + Math.Exp(-score.Score)) })];
    }

    private static PortException Failure(HttpResponseMessage response, string text)
    {
        var status = (int)response.StatusCode;
        var message = $"The rerank API refused the request ({status}): {(text.Length > 300 ? text[..300] : text)}";
        return response.StatusCode switch
        {
            HttpStatusCode.TooManyRequests => response.Headers.RetryAfter?.Delta is { } delay ? new ThrottledPortException(message, delay) : new ThrottledPortException(message),
            _ when status >= 500 || response.StatusCode == HttpStatusCode.RequestTimeout => new TransientPortException(message),
            _ => new PermanentPortException(message),
        };
    }

    private async Task<string> RevealAsync(SecretRef secret, CancellationToken cancellationToken)
    {
        try
        {
            return await secrets.RevealAsync(secret, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new PermanentPortException("The credential of the provider instance could not be read from the secret store.", exception);
        }
    }
}
