using Microsoft.Extensions.AI;

namespace Prism.Agents.Sessions;

/// <summary>Where a step's new messages wait for the step's commit (design 07, section 2; design 02, section 6, T5): the history provider hands
/// them over, and the step commit stores them with the rest of the step in one transaction. A step that does not commit leaves no message
/// behind.</summary>
internal interface IStepCommitBuffer
{
    /// <summary>The messages handed over, in order.</summary>
    IReadOnlyList<ChatMessage> Messages { get; }

    /// <summary>Hands messages over for the step's commit.</summary>
    /// <param name="messages">The messages, in order.</param>
    void Add(IEnumerable<ChatMessage> messages);
}

/// <summary>The buffer of one step's segment.</summary>
internal sealed class StepCommitBuffer : IStepCommitBuffer
{
    private readonly List<ChatMessage> _messages = [];
    private readonly Lock _gate = new();

    public IReadOnlyList<ChatMessage> Messages
    {
        get
        {
            lock (_gate)
            {
                return [.. _messages];
            }
        }
    }

    public void Add(IEnumerable<ChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        lock (_gate)
        {
            _messages.AddRange(messages);
        }
    }
}
