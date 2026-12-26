using System.Globalization;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Security;
using PrismRag.Models.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Models.Gateway;

/// <summary>How many inputs, and how many tokens, an embedding model takes in one request.</summary>
internal readonly record struct EmbeddingBatchLimits(int MaxInputs, int MaxTokens)
{
    public const string MaxInputsName = "maxInputsPerRequest";

    public const string MaxTokensName = "maxTokensPerRequest";

    /// <summary>What applies when the model's metadata says nothing.</summary>
    public static EmbeddingBatchLimits Default { get; } = new(128, 100_000);

    /// <summary>The model's limits, from its metadata (<see cref="ModelDescriptor.Extra"/>), else the defaults.</summary>
    public static EmbeddingBatchLimits Of(ModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new(Read(MaxInputsName) ?? Default.MaxInputs, Read(MaxTokensName) ?? Default.MaxTokens);

        int? Read(string name) =>
            model.Extra is { } extra && extra.TryGetValue(name, out var text) && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : null;
    }
}

/// <summary>
/// Splits the inputs of an embedding request into batches the model accepts: no more inputs, and no more estimated
/// tokens, than its limits. The batches run a few at a time, and the embeddings come back in the order of the inputs.
/// An input that alone exceeds the token limit is sent alone, and its embedding is flagged with
/// <see cref="OversizeProperty"/>, as the provider may have cut it short.
/// </summary>
internal sealed class BatchingEmbeddingGenerator(IEmbeddingGenerator<string, Embedding<float>> inner, EmbeddingBatchLimits limits, int concurrency, ITokenCounter? counter = null)
    : DelegatingEmbeddingGenerator<string, Embedding<float>>(inner)
{
    /// <summary>The property of an embedding whose input was longer than the model takes in one request.</summary>
    public const string OversizeProperty = "prism.rag.oversize_input";

    public override async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        var inputs = values as IReadOnlyList<string> ?? [.. values];
        if (inputs.Count == 0)
        {
            return [];
        }

        var batches = Split(inputs);
        var results = new Embedding<float>[inputs.Count];
        var usage = new UsageDetails();
        var reported = false;
        using var gate = new SemaphoreSlim(concurrency);
        var lockObject = new Lock();
        await Task.WhenAll(batches.Select(async batch =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var embeddings = await base.GenerateAsync([.. inputs.Skip(batch.Start).Take(batch.Count)], options, cancellationToken).ConfigureAwait(false);
                if (embeddings.Count != batch.Count)
                {
                    throw new InvalidOperationException($"The provider returned {embeddings.Count} embeddings for {batch.Count} inputs.");
                }

                for (var index = 0; index < batch.Count; index++)
                {
                    var embedding = embeddings[index];
                    if (batch.Oversize)
                    {
                        (embedding.AdditionalProperties ??= [])[OversizeProperty] = true;
                    }

                    results[batch.Start + index] = embedding;
                }

                lock (lockObject)
                {
                    if (embeddings.Usage is { } details)
                    {
                        usage.Add(details);
                        reported = true;
                    }
                }
            }
            finally
            {
                gate.Release();
            }
        })).ConfigureAwait(false);

        return new GeneratedEmbeddings<Embedding<float>>(results) { Usage = reported ? usage : null };
    }

    /// <summary>The batches, in the order of the inputs.</summary>
    public IReadOnlyList<(int Start, int Count, bool Oversize)> Split(IReadOnlyList<string> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        var batches = new List<(int Start, int Count, bool Oversize)>();
        int start = 0, count = 0, tokens = 0;
        for (var index = 0; index < inputs.Count; index++)
        {
            var size = TokenEstimate.Of(inputs[index], counter);
            if (size > limits.MaxTokens)
            {
                Close();
                batches.Add((index, 1, true));
                start = index + 1;
                continue;
            }

            if (count == limits.MaxInputs || tokens + size > limits.MaxTokens)
            {
                Close();
                start = index;
            }

            count++;
            tokens += size;
        }

        Close();
        return batches;

        void Close()
        {
            if (count > 0)
            {
                batches.Add((start, count, false));
            }

            count = 0;
            tokens = 0;
        }
    }
}

/// <summary>A provider client that disposing does not close: the pipelines over it share it, and the cache entry closes it.</summary>
internal sealed class SharedChatClient(IChatClient inner) : IChatClient
{
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        inner.GetResponseAsync(messages, options, cancellationToken);

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        inner.GetStreamingResponseAsync(messages, options, cancellationToken);

    public object? GetService(Type serviceType, object? serviceKey = null) => inner.GetService(serviceType, serviceKey);

    public void Dispose()
    {
        // The pipelines' owner disposes the provider client.
    }
}

/// <summary>A provider generator that disposing does not close, as <see cref="SharedChatClient"/>.</summary>
internal sealed class SharedEmbeddingGenerator(IEmbeddingGenerator<string, Embedding<float>> inner) : IEmbeddingGenerator<string, Embedding<float>>
{
    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default) =>
        inner.GenerateAsync(values, options, cancellationToken);

    public object? GetService(Type serviceType, object? serviceKey = null) => inner.GetService(serviceType, serviceKey);

    public void Dispose()
    {
        // The pipelines' owner disposes the provider generator.
    }
}

/// <summary>What a pipeline is built for: the workspace, the instance and its settings, the model, the lane, and whether content is recorded.</summary>
internal sealed record PipelineSpec(WorkspaceId Workspace, Guid Instance, IReadOnlyDictionary<string, string> Settings, ModelDescriptor Model, ModelLane Lane, bool CaptureContent, ITokenCounter? Counter = null, string? Provider = null);

/// <summary>
/// Builds the decorators beneath the per-call metering, outermost first (design document 04, section 2.1):
/// redaction → OpenTelemetry → rate limiting → function invocation, when the call has tools → the provider client.
/// Redaction comes before telemetry so that a span that records content records what was sent.
/// </summary>
internal sealed class ChatClientPipelineBuilder(IEnumerable<IRedactor> redactors, RateLimiterRegistry budgets, IOptions<GatewayOptions> options, ILoggerFactory loggers, TimeProvider timeProvider)
{
    /// <summary>The source of the gateway's spans; the hosts listen to <c>PrismRag.*</c>.</summary>
    public const string ActivitySourceName = "Prism.Rag.Models";

    private readonly IRedactor? _redactor = redactors.LastOrDefault();

    /// <summary>
    /// Builds the pipeline. A probe, given in tests, wraps each stage as it is added, under the stage's name, so that
    /// the order the stages are entered in can be observed.
    /// </summary>
    public IChatClient Build(IChatClient provider, PipelineSpec spec, bool tools, Func<string, IChatClient, IChatClient>? probe = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(spec);
        probe ??= static (_, client) => client;
        var settings = options.Value;
        var client = probe("provider", provider);
        if (tools)
        {
            client = probe("function-invocation", new FunctionInvokingChatClient(client, loggers) { MaximumIterationsPerRequest = settings.MaxToolIterations });
        }

        if (budgets.For(spec.Instance, InstanceRateLimits.From(spec.Settings, spec.Model)) is { } budget)
        {
            client = probe("rate-limiting", new RateLimitingChatClient(client, budget, spec.Model, spec.Lane, settings.InteractiveMaxWait, timeProvider, spec.Counter));
        }

        // The spans and metrics name the provider and the model even when the provider's client does not (NFR-OBS-003).
        client = new ModelMetadataChatClient(client, spec.Provider, spec.Model.Name);
        client = probe("telemetry", new OpenTelemetryChatClient(client, loggers.CreateLogger<ChatClientPipelineBuilder>(), ActivitySourceName) { EnableSensitiveData = spec.CaptureContent });
        if (_redactor is not null)
        {
            client = probe("redaction", new RedactionChatClient(client, _redactor, spec.Workspace));
        }

        return client;
    }
}

/// <summary>Builds the decorators of an embedding generator: OpenTelemetry → rate limiting → batching → the provider generator.</summary>
internal sealed class EmbeddingPipelineBuilder(RateLimiterRegistry budgets, IOptions<GatewayOptions> options, ILoggerFactory loggers, TimeProvider timeProvider)
{
    public IEmbeddingGenerator<string, Embedding<float>> Build(IEmbeddingGenerator<string, Embedding<float>> provider, PipelineSpec spec)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(spec);
        var settings = options.Value;
        IEmbeddingGenerator<string, Embedding<float>> generator = new BatchingEmbeddingGenerator(provider, EmbeddingBatchLimits.Of(spec.Model), settings.EmbeddingConcurrency, spec.Counter);
        if (budgets.For(spec.Instance, InstanceRateLimits.From(spec.Settings, spec.Model)) is { } budget)
        {
            generator = new RateLimitingEmbeddingGenerator(generator, budget, spec.Lane, settings.InteractiveMaxWait, timeProvider, spec.Counter);
        }

        generator = new ModelMetadataEmbeddingGenerator(generator, spec.Provider, spec.Model.Name);
        return new OpenTelemetryEmbeddingGenerator<string, Embedding<float>>(generator, loggers.CreateLogger<EmbeddingPipelineBuilder>(), ChatClientPipelineBuilder.ActivitySourceName) { EnableSensitiveData = spec.CaptureContent };
    }
}

/// <summary>
/// The pipelines over one provider client, a cache entry: one per lane, whether the call has tools and whether content
/// is recorded, built when first asked for. Disposing the entry disposes them and the provider client.
/// </summary>
internal sealed class ChatPipelines(IChatClient provider, ChatClientPipelineBuilder builder, PipelineSpec spec) : IDisposable
{
    private readonly SharedChatClient _shared = new(provider);
    private readonly Lock _lock = new();
    private readonly Dictionary<(ModelLane Lane, bool Tools, bool Capture), IChatClient> _pipelines = [];

    public IChatClient For(ModelLane lane, bool tools, bool capture)
    {
        lock (_lock)
        {
            if (!_pipelines.TryGetValue((lane, tools, capture), out var pipeline))
            {
                pipeline = builder.Build(_shared, spec with { Lane = lane, CaptureContent = capture }, tools);
                _pipelines[(lane, tools, capture)] = pipeline;
            }

            return pipeline;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var pipeline in _pipelines.Values)
            {
                pipeline.Dispose();
            }

            _pipelines.Clear();
        }

        _shared.Dispose();
        provider.Dispose();
    }
}

/// <summary>The embedding pipelines over one provider generator, one per lane and content choice, as <see cref="ChatPipelines"/>.</summary>
internal sealed class EmbeddingPipelines(IEmbeddingGenerator<string, Embedding<float>> provider, EmbeddingPipelineBuilder builder, PipelineSpec spec) : IDisposable
{
    private readonly SharedEmbeddingGenerator _shared = new(provider);
    private readonly Lock _lock = new();
    private readonly Dictionary<(ModelLane Lane, bool Capture), IEmbeddingGenerator<string, Embedding<float>>> _pipelines = [];

    public IEmbeddingGenerator<string, Embedding<float>> For(ModelLane lane, bool capture)
    {
        lock (_lock)
        {
            if (!_pipelines.TryGetValue((lane, capture), out var pipeline))
            {
                pipeline = builder.Build(_shared, spec with { Lane = lane, CaptureContent = capture });
                _pipelines[(lane, capture)] = pipeline;
            }

            return pipeline;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var pipeline in _pipelines.Values)
            {
                pipeline.Dispose();
            }

            _pipelines.Clear();
        }

        _shared.Dispose();
        provider.Dispose();
    }
}

/// <summary>
/// The pipeline a call goes through, chosen when the call is made: with the tool loop when the call brings tools.
/// Disposing it does nothing, as the cache owns the pipelines.
/// </summary>
internal sealed class ChatPipelineSelector(ChatPipelines pipelines, ModelLane lane, bool capture) : IChatClient
{
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        Pipeline(options).GetResponseAsync(messages, options, cancellationToken);

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        Pipeline(options).GetStreamingResponseAsync(messages, options, cancellationToken);

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return serviceKey is null && serviceType.IsInstanceOfType(this) ? this : Pipeline(null).GetService(serviceType, serviceKey);
    }

    public void Dispose()
    {
        // The client cache disposes the pipelines when it drops them.
    }

    private IChatClient Pipeline(ChatOptions? options) => pipelines.For(lane, options?.Tools is { Count: > 0 }, capture);
}

/// <summary>The embedding pipeline of a call's lane; disposing it does nothing, as the cache owns the pipelines.</summary>
internal sealed class EmbeddingPipelineSelector(EmbeddingPipelines pipelines, ModelLane lane, bool capture) : IEmbeddingGenerator<string, Embedding<float>>
{
    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default) =>
        pipelines.For(lane, capture).GenerateAsync(values, options, cancellationToken);

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return serviceKey is null && serviceType.IsInstanceOfType(this) ? this : pipelines.For(lane, capture).GetService(serviceType, serviceKey);
    }

    public void Dispose()
    {
        // The client cache disposes the pipelines when it drops them.
    }
}

/// <summary>
/// Gives the telemetry above it the provider's id and the model's name where the provider's client leaves them out, so
/// that every model span and metric carries <c>gen_ai.provider.name</c> and <c>gen_ai.request.model</c> (NFR-OBS-003).
/// </summary>
internal sealed class ModelMetadataChatClient(IChatClient inner, string? provider, string model) : DelegatingChatClient(inner)
{
    public override object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        if (serviceKey is null && serviceType == typeof(ChatClientMetadata))
        {
            var own = base.GetService(serviceType, serviceKey) as ChatClientMetadata;
            return new ChatClientMetadata(
                string.IsNullOrEmpty(own?.ProviderName) ? provider : own.ProviderName,
                own?.ProviderUri,
                string.IsNullOrEmpty(own?.DefaultModelId) ? model : own.DefaultModelId);
        }

        return base.GetService(serviceType, serviceKey);
    }
}

/// <summary>The provider's id and the model's name for the telemetry of an embedding generator, as <see cref="ModelMetadataChatClient"/>.</summary>
internal sealed class ModelMetadataEmbeddingGenerator(IEmbeddingGenerator<string, Embedding<float>> inner, string? provider, string model)
    : DelegatingEmbeddingGenerator<string, Embedding<float>>(inner)
{
    public override object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        if (serviceKey is null && serviceType == typeof(EmbeddingGeneratorMetadata))
        {
            var own = base.GetService(serviceType, serviceKey) as EmbeddingGeneratorMetadata;
            return new EmbeddingGeneratorMetadata(
                string.IsNullOrEmpty(own?.ProviderName) ? provider : own.ProviderName,
                own?.ProviderUri,
                string.IsNullOrEmpty(own?.DefaultModelId) ? model : own.DefaultModelId,
                own?.DefaultModelDimensions);
        }

        return base.GetService(serviceType, serviceKey);
    }
}
