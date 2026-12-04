using PrismRag.Conversations.Contracts;
using PrismRag.Conversations.Domain;
using PrismRag.Infrastructure.Messaging;
using PrismRag.SharedKernel.Domain;

namespace PrismRag.Conversations.Infrastructure;

/// <summary>
/// The integration events of the Conversations module: an answer stored becomes <see cref="MessageCompleted"/>, and
/// feedback given on one <see cref="MessageFeedbackGiven"/>.
/// </summary>
internal sealed class ConversationsEventMapper : IIntegrationEventMapper
{
    public IEnumerable<OutgoingEvent> Map(IDomainEvent domainEvent)
    {
        if (domainEvent is ExchangeCompleted completed)
        {
            yield return OutgoingEvent.Of(new MessageCompleted(completed.Workspace, completed.Assistant, completed.Conversation, completed.Message, completed.User, completed.Usage, completed.FinishReason), completed.Workspace);
        }

        if (domainEvent is AnswerFeedbackGiven feedback)
        {
            yield return OutgoingEvent.Of(new MessageFeedbackGiven(feedback.Workspace, feedback.Assistant, feedback.Conversation, feedback.Message, feedback.User, feedback.Rating, feedback.Comment), feedback.Workspace);
        }
    }
}
