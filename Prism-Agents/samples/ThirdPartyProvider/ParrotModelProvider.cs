using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Prism.Gateway;
using Prism.Gateway.Providers;

namespace ThirdPartyProvider;

/// <summary>A third party's provider: its one model repeats the last message, and reports its tokens as words. A real provider calls its
/// vendor's API from <see cref="CreateChatClient"/>, through the connection's transport, and describes its models from the vendor's list.</summary>
public sealed class ParrotModelProvider : IChatModelProvider
{
    /// <summary>The provider's id, which a connection names.</summary>
    public const string ProviderId = "parrot";

    /// <inheritdoc />
    public string Id => ProviderId;

    /// <inheritdoc />
    public IReadOnlySet<ModelKind> Kinds { get; } = new HashSet<ModelKind> { ModelKind.Chat };

    /// <inheritdoc />
    public ConnectionSchema Schema { get; } = new([], CredentialRequired: false, new Uri("https://parrot.invalid/"));

    /// <inheritdoc />
    public IReadOnlyList<ModelDescriptor> DescribeKnownModels(string connection) =>
        [new(new ModelRef(connection, "parrot-1"), ModelKind.Chat, ModelCapabilities.Streaming, 8_192, 1_024, null, null)];

    /// <inheritdoc />
    public ValueTask<ModelDescriptor?> DescribeAsync(ConnectionContext connection, string model, CancellationToken ct) => ValueTask.FromResult<ModelDescriptor?>(null);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<string>> ListModelsAsync(ConnectionContext connection, CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<string>>(["parrot-1"]);

    /// <inheritdoc />
    public ValueTask<ConnectionCheck> CheckAsync(ConnectionContext connection, CancellationToken ct) =>
        ValueTask.FromResult(new ConnectionCheck { Connection = connection.Name, Reachable = true, Authenticated = true, Duration = TimeSpan.Zero });

    /// <inheritdoc />
    public IChatClient CreateChatClient(ConnectionContext connection, ModelDescriptor model) => new Parrot(model);

    private sealed class Parrot(ModelDescriptor model) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var text = messages.Last(m => m.Role == ChatRole.User).Text;
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text))
            {
                ModelId = model.Reference.Model,
                FinishReason = ChatFinishReason.Stop,
                Usage = new UsageDetails { InputTokenCount = words + 1, OutputTokenCount = words + 1 },
            });
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var update in (await GetResponseAsync(messages, options, cancellationToken)).ToChatResponseUpdates())
            {
                yield return update;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
