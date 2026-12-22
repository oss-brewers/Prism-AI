using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Errors;
using PrismRag.Models.Contracts;

namespace PrismRag.Models.Gateway;

/// <summary>
/// The chat client of a model group (FR-MOD-013): it asks the members in order, and moves to the next when one is
/// unavailable, limiting calls or too slow (a transient port failure, of which rate limits and timeouts are kinds)
/// before its answer begins. A refusal of the request or of the credentials is not failed over, as the next member
/// would be asked the same; nor is a failure after the first update of a stream, which the caller has already seen.
/// When every member fails, the last failure is thrown. Each member is its own metered pipeline, so the usage records
/// say which member answered, and a member that failed over is recorded as such.
/// </summary>
internal sealed class ModelGroupFailoverChatClient : IChatClient
{
    private readonly IReadOnlyList<(ModelRef Reference, IChatClient Client)> _members;
    private readonly ChatClientMetadata _metadata;

    public ModelGroupFailoverChatClient(ModelRef group, IReadOnlyList<(ModelRef Reference, IChatClient Client)> members)
    {
        ArgumentNullException.ThrowIfNull(members);
        if (members.Count == 0)
        {
            throw new ArgumentException("A model group has at least one member.", nameof(members));
        }

        _members = members;
        _metadata = new ChatClientMetadata("prismrag.model-group", defaultModelId: group.ToString());
    }

    /// <summary>The members, in the order they are tried.</summary>
    public IReadOnlyList<ModelRef> Members => [.. _members.Select(member => member.Reference)];

    /// <summary>Whether a group moves to its next member after this failure: an unavailable, rate-limited or slow provider, not a cancelled call.</summary>
    public static bool FailsOver(Exception exception, CancellationToken cancellationToken) =>
        exception is TransientPortException && !cancellationToken.IsCancellationRequested;

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var history = messages as IReadOnlyList<ChatMessage> ?? [.. messages];
        for (var index = 0; ; index++)
        {
            try
            {
                return await _members[index].Client.GetResponseAsync(history, options, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (index < _members.Count - 1 && FailsOver(exception, cancellationToken))
            {
                // The next member is asked the same.
            }
        }
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var history = messages as IReadOnlyList<ChatMessage> ?? [.. messages];
        for (var index = 0; ; index++)
        {
            var updates = _members[index].Client.GetStreamingResponseAsync(history, options, cancellationToken).GetAsyncEnumerator(cancellationToken);
            bool first;
            try
            {
                first = await updates.MoveNextAsync().ConfigureAwait(false);
            }
            catch (Exception exception) when (index < _members.Count - 1 && FailsOver(exception, cancellationToken))
            {
                await updates.DisposeAsync().ConfigureAwait(false);
                continue;
            }
            catch
            {
                await updates.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            // The answer has begun: it is this member's, whatever follows.
            await using (updates.ConfigureAwait(false))
            {
                for (var more = first; more; more = await updates.MoveNextAsync().ConfigureAwait(false))
                {
                    yield return updates.Current;
                }
            }

            yield break;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return serviceKey is not null ? null
            : serviceType == typeof(ChatClientMetadata) ? _metadata
            : serviceType.IsInstanceOfType(this) ? this
            : null;
    }

    public void Dispose()
    {
        foreach (var (_, client) in _members)
        {
            client.Dispose();
        }
    }
}
