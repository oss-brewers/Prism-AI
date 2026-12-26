using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OllamaSharp;
using OllamaSharp.Models;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Security;
using PrismRag.Plugins.Models.Ollama;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(ModelsOllamaPlugin))]

namespace PrismRag.Plugins.Models.Ollama;

/// <summary>The Ollama model provider, under the provider id <c>ollama</c> (FR-MOD-017): models on a local or private model server.</summary>
public sealed class ModelsOllamaPlugin() : PrismRagPluginBase(PluginId, "Ollama models", PortId.ModelProvider)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "models.ollama";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddModelProvider<OllamaProviderPlugin>();
    }
}

/// <summary>
/// An Ollama server: its chat and embedding models through OllamaSharp, a listing of the server's local models with what
/// each can do and its context size from the server's model information, and a connection check. A key is sent when the
/// instance has one, for a server behind a proxy that asks for it.
/// </summary>
public sealed class OllamaProviderPlugin(ISecretStore secrets, IProviderHttpClientFactory? httpClients = null) : IModelProviderPlugin, IChatModelFactory, IEmbeddingModelFactory
{
    /// <summary>The provider's id.</summary>
    public const string ProviderId = "ollama";

    /// <summary>Where a local server listens, unless an instance says otherwise.</summary>
    public static readonly Uri DefaultEndpoint = new("http://localhost:11434");

    /// <summary>How long a request may take when the instance does not say: local models can be slow to load.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(300);

    /// <inheritdoc />
    public ModelProviderDescriptor Descriptor { get; } = new()
    {
        Id = ProviderId,
        DisplayName = "Ollama",
        Capabilities = ModelCapabilities.Chat | ModelCapabilities.Streaming | ModelCapabilities.Tools | ModelCapabilities.StructuredOutput | ModelCapabilities.Vision | ModelCapabilities.Embedding,
        SettingsSchema = JsonSchemaDocument.Parse("""
            {
              "type": "object",
              "properties": {
                "timeoutSeconds": { "type": "integer", "title": "Timeout (seconds)", "description": "How long a request may take; 300 unless set, as a model may first have to load." },
                "requestsPerMinute": { "type": "integer", "title": "Requests a minute" },
                "tokensPerMinute": { "type": "integer", "title": "Tokens a minute" }
              }
            }
            """),
    };

    /// <inheritdoc />
    public async Task<ConnectionCheck> CheckConnectionAsync(ProviderInstance instance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var started = Stopwatch.GetTimestamp();
        using var client = Client(instance, model: null);
        try
        {
            await client.GetVersionAsync(cancellationToken).ConfigureAwait(false);
            return ConnectionCheck.Success(Stopwatch.GetElapsedTime(started));
        }
        catch (Exception exception) when (OllamaErrors.Map(exception, cancellationToken) is { } mapped)
        {
            return ConnectionCheck.Failure($"The Ollama server at {instance.Endpoint ?? DefaultEndpoint} could not be reached: {mapped.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(ProviderInstance instance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instance);
        using var client = Client(instance, model: null);
        try
        {
            var models = new List<ModelDescriptor>();
            foreach (var model in await client.ListLocalModelsAsync(cancellationToken).ConfigureAwait(false))
            {
                ShowModelResponse? shown;
                try
                {
                    shown = await client.ShowModelAsync(new ShowModelRequest { Model = model.Name }, cancellationToken).ConfigureAwait(false);
                }
                catch (PermanentPortException)
                {
                    // A model the server cannot describe is still listed, with what its name says.
                    shown = null;
                }

                models.Add(Describe(model.Name, shown));
            }

            return [.. models.OrderBy(model => model.Name, StringComparer.Ordinal)];
        }
        catch (Exception exception) when (OllamaErrors.Map(exception, cancellationToken) is { } mapped)
        {
            throw mapped;
        }
    }

    /// <inheritdoc />
    public IChatClient CreateChatClient(ProviderInstance instance, ModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new OllamaErrorMappingChatClient(Client(instance, model.Name));
    }

    /// <inheritdoc />
    public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(ProviderInstance instance, ModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new OllamaEmbeddingGenerator(Client(instance, model.Name));
    }

    /// <summary>
    /// What a local model can do and how much it reads, from the server's description: its capabilities (completion,
    /// tools, vision, embedding) and the context length and embedding width of its architecture. A model the server
    /// says nothing of is an embedding model by its name, otherwise a chat model.
    /// </summary>
    public static ModelDescriptor Describe(string name, ShowModelResponse? shown)
    {
        ArgumentNullException.ThrowIfNull(name);
        var capabilities = ModelCapabilities.None;
        foreach (var capability in shown?.Capabilities ?? [])
        {
            capabilities |= capability switch
            {
                "completion" => ModelCapabilities.Chat | ModelCapabilities.Streaming | ModelCapabilities.StructuredOutput,
                "tools" => ModelCapabilities.Tools,
                "vision" => ModelCapabilities.Vision,
                "embedding" => ModelCapabilities.Embedding,
                _ => ModelCapabilities.None,
            };
        }

        if (capabilities == ModelCapabilities.None)
        {
            capabilities = name.Contains("embed", StringComparison.OrdinalIgnoreCase) ? ModelCapabilities.Embedding : ModelCapabilities.Chat | ModelCapabilities.Streaming;
        }

        var info = shown?.Info?.ExtraInfo;
        return new ModelDescriptor(name, capabilities, ContextWindow: Number(info, ".context_length"), EmbeddingDimensions: capabilities.HasFlag(ModelCapabilities.Embedding) ? Number(info, ".embedding_length") : null);
    }

    private static int? Number(IDictionary<string, object>? info, string suffix)
    {
        var value = info?.FirstOrDefault(entry => entry.Key.EndsWith(suffix, StringComparison.Ordinal)).Value;
        var text = value is JsonElement element ? element.ToString() : value?.ToString();
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null;
    }

    private OllamaApiClient Client(ProviderInstance instance, string? model)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var timeout = instance.Settings.TryGetValue("timeoutSeconds", out var text) && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? TimeSpan.FromSeconds(seconds)
            : DefaultTimeout;
        // With the host's factory the client has the instance's resilience pipeline and the guard against private
        // addresses beneath the plugin's own handler; without one, as in the plugin's own tests, it has only the handler.
        var handler = new OllamaHttpHandler(secrets, instance.Credential);
        HttpClient http;
        if (httpClients is not null)
        {
            http = httpClients.CreateClient(instance, handler);
        }
        else
        {
            handler.InnerHandler = new SocketsHttpHandler();
            http = new HttpClient(handler, disposeHandler: true);
        }

        http.BaseAddress = instance.Endpoint ?? DefaultEndpoint;
        http.Timeout = timeout;
        return new OllamaApiClient(http, model ?? string.Empty);
    }
}

/// <summary>
/// The HTTP handler of an Ollama client: it adds the instance's key when it has one, read from the secret store once,
/// and turns an error status into the port failure it is, with the delay a server asks for, before the client reads it.
/// </summary>
internal sealed class OllamaHttpHandler(ISecretStore secrets, SecretRef? credential) : DelegatingHandler
{
    private Task<string>? _key;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (credential is { } reference)
        {
            var reveal = Volatile.Read(ref _key) ?? Interlocked.CompareExchange(ref _key, secrets.RevealAsync(reference, CancellationToken.None), null) ?? _key!;
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await reveal.WaitAsync(cancellationToken).ConfigureAwait(false));
        }

        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            var retryAfter = response.Headers.RetryAfter is { Delta: { } delta } ? delta : (TimeSpan?)null;
            throw OllamaErrors.FromStatus((int)response.StatusCode, retryAfter);
        }
    }
}

/// <summary>Turns what OllamaSharp and HTTP throw into the platform's port failures.</summary>
internal static class OllamaErrors
{
    public static PortException FromStatus(int status, TimeSpan? retryAfter) => status switch
    {
        401 or 403 => new AuthenticationPortException("The Ollama server refused the credentials."),
        429 => new ThrottledPortException("The Ollama server is limiting requests.", retryAfter ?? TimeSpan.FromSeconds(1)),
        408 => new TimeoutPortException("The Ollama server timed out the request (408)."),
        >= 500 => new TransientPortException($"The Ollama server failed ({status.ToString(CultureInfo.InvariantCulture)})."),
        _ => new PermanentPortException($"The Ollama server refused the request ({status.ToString(CultureInfo.InvariantCulture)})."),
    };

    /// <summary>The failure an exception becomes, or null when it stays as it is.</summary>
    public static Exception? Map(Exception exception, CancellationToken cancellationToken) => exception switch
    {
        PortException => null,
        OperationCanceledException when cancellationToken.IsCancellationRequested => null,
        HttpRequestException { InnerException: PortException inner } => inner,
        HttpRequestException or IOException => new TransientPortException("The Ollama server could not be reached.", exception),
        OperationCanceledException or TimeoutException => new TimeoutPortException("The Ollama server did not answer in time.", exception),
        JsonException or FormatException or InvalidOperationException => new PermanentPortException("The Ollama server's answer could not be read.", exception),
        _ => null,
    };
}

/// <summary>Applies <see cref="OllamaErrors"/> to a chat client, to its streams too.</summary>
internal sealed class OllamaErrorMappingChatClient(IChatClient inner) : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        try
        {
            return await base.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (OllamaErrors.Map(exception, cancellationToken) is { } mapped)
        {
            throw mapped;
        }
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var enumerator = base.GetStreamingResponseAsync(messages, options, cancellationToken).GetAsyncEnumerator(cancellationToken);
        try
        {
            while (true)
            {
                try
                {
                    if (!await enumerator.MoveNextAsync().ConfigureAwait(false))
                    {
                        yield break;
                    }
                }
                catch (Exception exception) when (OllamaErrors.Map(exception, cancellationToken) is { } mapped)
                {
                    throw mapped;
                }

                yield return enumerator.Current;
            }
        }
        finally
        {
            await enumerator.DisposeAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>The client's embedding generator, refusing an empty request before it is sent and mapping the failures.</summary>
internal sealed class OllamaEmbeddingGenerator(IEmbeddingGenerator<string, Embedding<float>> inner) : DelegatingEmbeddingGenerator<string, Embedding<float>>(inner)
{
    public override async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        var inputs = values as IReadOnlyList<string> ?? [.. values];
        if (inputs.Count == 0)
        {
            throw new ArgumentException("An embedding request needs at least one input.", nameof(values));
        }

        try
        {
            return await base.GenerateAsync(inputs, options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (OllamaErrors.Map(exception, cancellationToken) is { } mapped)
        {
            throw mapped;
        }
    }
}
