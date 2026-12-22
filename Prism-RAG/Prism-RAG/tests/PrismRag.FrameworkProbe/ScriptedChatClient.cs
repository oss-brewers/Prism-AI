using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace PrismRag.FrameworkProbe;

/// <summary>
/// A chat client that answers from a script and records what it was asked. It is the smallest double that
/// lets the probe run an agent without a model. The full version for product tests arrives with WP-0.7.
/// </summary>
internal sealed class ScriptedChatClient : IChatClient
{
    private readonly Queue<ChatResponse> _responses = new();

    /// <summary>The message lists the client received, one per call, in order.</summary>
    public List<IReadOnlyList<ChatMessage>> Requests { get; } = [];

    public ScriptedChatClient Reply(string text) => Reply(new ChatMessage(ChatRole.Assistant, text));

    public ScriptedChatClient Reply(ChatMessage message)
    {
        _responses.Enqueue(new ChatResponse(message));
        return this;
    }

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Requests.Add([.. messages]);
        return _responses.TryDequeue(out var response)
            ? Task.FromResult(response)
            : throw new InvalidOperationException("The script has no reply left for this request.");
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken);
        foreach (var update in response.ToChatResponseUpdates())
        {
            yield return update;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }
}
