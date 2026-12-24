using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Sessions;

/// <summary>The framework's <see cref="ChatHistoryProvider"/> over <see cref="ISessionStore"/> (design 07, section 2; MEM-1, STO-1): the one way
/// a step's agent reaches a session's history. <see cref="ProvideChatHistoryAsync"/> reads the session's messages, and a later call of the
/// same segment reads only what was appended since; each message carries its sequence in the session, under <see cref="SeqKey"/>, so that what
/// a context strategy kept can be named in the step's request manifest. <see cref="StoreChatHistoryAsync"/> writes nothing: it hands the step's
/// new messages to the step's commit buffer, and they are stored with the rest of the step, so that a step that does not commit leaves no
/// message behind and a replayed step appends nothing twice. History is never kept in a provider's own conversation storage:
/// <c>ChatOptions.ConversationId</c> is never set.</summary>
internal sealed class StoredChatHistoryProvider : ChatHistoryProvider
{
    /// <summary>The key of a message's sequence in the session, in its <see cref="ChatMessage.AdditionalProperties"/>.</summary>
    public const string SeqKey = "prism.seq";

    private readonly ISessionStore _sessions;
    private readonly IStepCommitBuffer _buffer;
    private readonly TenantId _tenant;
    private readonly SessionId _session;
    private readonly List<StoredMessage> _read = [];
    private bool _loaded;
    private bool _provided;

    /// <summary>A provider for one session in one segment.</summary>
    /// <param name="sessions">The session store.</param>
    /// <param name="buffer">The step's commit buffer.</param>
    /// <param name="tenant">The session's tenant.</param>
    /// <param name="session">The session.</param>
    /// <param name="preloaded">The session's messages as the segment has already read them, which the first call returns without a read.</param>
    public StoredChatHistoryProvider(ISessionStore sessions, IStepCommitBuffer buffer, TenantId tenant, SessionId session, IReadOnlyList<StoredMessage>? preloaded = null)
        : base(null, null, null)
    {
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _buffer = buffer ?? throw new ArgumentNullException(nameof(buffer));
        _tenant = tenant;
        _session = session;
        if (preloaded is not null)
        {
            _read.AddRange(preloaded);
            _loaded = true;
        }
    }

    /// <summary>What the step's agent is given of the messages read, where it is not every one of them: the handoff filter of design 04,
    /// section 10.3 (WP-7.3), given the stored messages and the same messages decoded. Nothing stored changes.</summary>
    public Func<IReadOnlyList<StoredMessage>, IReadOnlyList<ChatMessage>, IReadOnlyList<ChatMessage>>? Filter { get; init; }

    /// <summary>The session's messages read so far, in order.</summary>
    public IReadOnlyList<StoredMessage> Read => _read;

    /// <summary>The sequence of a message the provider returned, or null for a message it did not.</summary>
    /// <param name="message">The message.</param>
    /// <returns>The sequence.</returns>
    public static long? SeqOf(ChatMessage message) =>
        message?.AdditionalProperties?.TryGetValue(SeqKey, out var value) == true && value is long seq ? seq : null;

    protected override async ValueTask<IEnumerable<ChatMessage>> ProvideChatHistoryAsync(InvokingContext context, CancellationToken cancellationToken = default)
    {
        // The first call reads every message, unless the segment read them already; a later call reads only what was appended since.
        if (!_loaded || _provided)
        {
            var from = _read.Count == 0 ? 0 : _read[^1].Seq + 1;
            await foreach (var message in _sessions.ReadMessagesAsync(_tenant, _session, new MessageRange { FromSeq = from }, cancellationToken))
            {
                _read.Add(message);
            }
        }

        _loaded = true;
        _provided = true;
        var messages = _read.Select(Decode).ToList();
        return Filter is { } filter ? filter(_read, messages) : messages;
    }

    protected override ValueTask StoreChatHistoryAsync(InvokedContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Only what came from outside the agent's pipeline and what the step answered: history is already stored, and context is recorded as
        // context items, never as history.
        var external = context.RequestMessages.Where(m => m.GetAgentRequestMessageSourceType() == AgentRequestMessageSourceType.External);
        _buffer.Add([.. external, .. context.ResponseMessages ?? []]);
        return ValueTask.CompletedTask;
    }

    private static ChatMessage Decode(StoredMessage stored)
    {
        var message = stored.ToChatMessage();
        (message.AdditionalProperties ??= [])[SeqKey] = stored.Seq;
        return message;
    }
}
