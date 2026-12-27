using System.Globalization;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Errors;
using Gateway = Prism.Gateway;
using Providers = Prism.Gateway.Providers;

namespace PrismRag.Testing.Models;

/// <summary>
/// Scripted models as a provider of Prism Gateway (C2.3), for every test host: the gateway serves every model from C2.3,
/// and a host's connections name this provider (<c>Prism:Gateway:Connections:main:Provider = scripted</c>). A model whose
/// name has <c>embed</c>, <c>hash</c> or <c>wide</c> in it embeds by hashing, as wide as the number its name ends in
/// (<c>scripted-embed-128</c>), the connection's setting <c>dimensions:&lt;model&gt;</c>, or <see cref="DefaultEmbeddingDimensions"/>; one with <c>rerank</c> in it reranks; any other chats with a
/// <see cref="ScriptedChatClient"/>. The connection's setting <c>mode</c> is <c>echo</c> (the answer is the prompt) or
/// <c>down</c> (every call fails for a reason that may pass).
/// </summary>
public sealed class ScriptedModelProvider : Providers.IChatModelProvider, Providers.IEmbeddingModelProvider
{
    /// <summary>The provider's id.</summary>
    public const string ProviderId = "scripted";

    /// <summary>A key the provider takes, for tests that give one.</summary>
    public const string ValidKey = "scripted-valid-key-7f3a";

    /// <summary>The name of the scripted chat model of the fixtures.</summary>
    public const string ChatModel = "scripted-chat";

    /// <summary>The name of the scripted embedding model of the fixtures.</summary>
    public const string EmbeddingModel = "scripted-embed";

    /// <summary>The width of a scripted embedding model's vectors when the connection does not say otherwise.</summary>
    public const int DefaultEmbeddingDimensions = 64;

    /// <inheritdoc />
    public string Id => ProviderId;

    /// <inheritdoc />
    public IReadOnlySet<Gateway.ModelKind> Kinds { get; } = new HashSet<Gateway.ModelKind> { Gateway.ModelKind.Chat, Gateway.ModelKind.Embedding };

    /// <inheritdoc />
    public Providers.ConnectionSchema Schema { get; } = new([new Providers.ConnectionSetting("mode", "echo or down", Required: false, Default: null)], CredentialRequired: false, new Uri("https://scripted.invalid/"));

    /// <inheritdoc />
    public IReadOnlyList<Gateway.ModelDescriptor> DescribeKnownModels(string connection) =>
        [Describe(connection, ChatModel, null), Describe(connection, EmbeddingModel, null)];

    /// <inheritdoc />
    public ValueTask<Gateway.ModelDescriptor?> DescribeAsync(Providers.ConnectionContext connection, string model, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(model);

        // A model the tests name as missing is one the provider does not know.
        return model is "nothing" || model.StartsWith("no-such", StringComparison.Ordinal)
            ? ValueTask.FromResult<Gateway.ModelDescriptor?>(null)
            : ValueTask.FromResult<Gateway.ModelDescriptor?>(Describe(connection.Name, model, connection.Settings));
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<string>> ListModelsAsync(Providers.ConnectionContext connection, CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<string>>([ChatModel, EmbeddingModel]);

    /// <inheritdoc />
    public ValueTask<Gateway.ConnectionCheck> CheckAsync(Providers.ConnectionContext connection, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return ValueTask.FromResult(new Gateway.ConnectionCheck { Connection = connection.Name, Reachable = true, Authenticated = true, Duration = TimeSpan.FromMilliseconds(12) });
    }

    /// <inheritdoc />
    public IChatClient CreateChatClient(Providers.ConnectionContext connection, Gateway.ModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.GetSetting("mode") switch
        {
            "echo" => new ScriptedChatClient { EchoWhenUnscripted = true },
            "down" => new ScriptedChatClient { FailWhenUnscripted = () => new TransientPortException("The scripted provider is down.") },
            _ => new ScriptedChatClient(),
        };
    }

    /// <inheritdoc />
    public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(Providers.ConnectionContext connection, Gateway.ModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new HashEmbeddingGenerator(model.EmbeddingDimensions ?? HashEmbeddingGenerator.DefaultDimensions);
    }

    /// <summary>What a scripted model is, by its name and the connection's settings.</summary>
    public static Gateway.ModelDescriptor Describe(string connection, string model, IReadOnlyDictionary<string, string>? settings)
    {
        ArgumentNullException.ThrowIfNull(model);
        var reference = new Gateway.ModelRef(connection, model);
        if (IsEmbedding(model))
        {
            var suffix = model[(model.LastIndexOf('-', StringComparison.Ordinal) + 1)..];
            var dimensions = settings is not null && settings.TryGetValue("dimensions:" + model, out var text) && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var given)
                ? given
                : suffix.Length > 0 && suffix.All(char.IsAsciiDigit) && int.TryParse(suffix, NumberStyles.Integer, CultureInfo.InvariantCulture, out var named) ? named
                : model.Contains("wide", StringComparison.OrdinalIgnoreCase) ? 128 : DefaultEmbeddingDimensions;
            return new Gateway.ModelDescriptor(reference, Gateway.ModelKind.Embedding, Gateway.ModelCapabilities.None, ContextWindow: 512, EmbeddingDimensions: dimensions);
        }

        return new Gateway.ModelDescriptor(reference, Gateway.ModelKind.Chat, Gateway.ModelCapabilities.Streaming | Gateway.ModelCapabilities.Tools, ContextWindow: 8192, MaxOutputTokens: 1024);
    }

    private static bool IsEmbedding(string model) =>
        model.Contains("embed", StringComparison.OrdinalIgnoreCase) || model.Contains("hash", StringComparison.OrdinalIgnoreCase) || model.Contains("wide", StringComparison.OrdinalIgnoreCase);
}
