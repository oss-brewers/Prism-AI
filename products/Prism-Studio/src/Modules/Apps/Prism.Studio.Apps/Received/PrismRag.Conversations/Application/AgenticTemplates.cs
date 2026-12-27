using PrismRag.Abstractions.Access;
using PrismRag.AI.Agents;
using PrismRag.Conversations.Contracts;
using PrismRag.Conversations.Domain;
using PrismRag.Conversations.Infrastructure;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Application;

internal sealed record GetAgenticTemplateQuery(WorkspaceId Workspace, AssistantId Assistant) : IQuery<AgenticTemplateDto>;

/// <summary>Keeps a template of the assistant's own; none (null) goes back to the shipped one.</summary>
internal sealed record SetAgenticTemplateCommand(WorkspaceId Workspace, AssistantId Assistant, string? Template) : ICommand<AgenticTemplateDto>;

/// <summary>The agentic instruction template of an assistant (FR-RET-052): its own, or the shipped one.</summary>
internal static class AgenticTemplates
{
    public static AgenticTemplateDto ToDto(Assistant assistant) =>
        new(AgenticTemplate.Effective(assistant.AgenticTemplate), assistant.AgenticTemplate is null);
}

internal sealed class GetAgenticTemplateHandler(ConversationsDbContext context, IWorkspaceContext workspace) : IQueryHandler<GetAgenticTemplateQuery, AgenticTemplateDto>
{
    public async Task<Result<AgenticTemplateDto>> HandleAsync(GetAgenticTemplateQuery query, CancellationToken cancellationToken) =>
        await Assistants.FindOwnAsync(context, workspace, query.Assistant, cancellationToken).ConfigureAwait(false) is { } assistant
            ? AgenticTemplates.ToDto(assistant)
            : Assistants.NotFound;
}

internal sealed class SetAgenticTemplateHandler(ConversationsDbContext context, IWorkspaceContext workspace, TimeProvider timeProvider) : ICommandHandler<SetAgenticTemplateCommand, AgenticTemplateDto>
{
    public async Task<Result<AgenticTemplateDto>> HandleAsync(SetAgenticTemplateCommand command, CancellationToken cancellationToken)
    {
        if (await Assistants.FindOwnAsync(context, workspace, command.Assistant, cancellationToken).ConfigureAwait(false) is not { } assistant)
        {
            return Assistants.NotFound;
        }

        if (command.Template is not null && string.IsNullOrWhiteSpace(command.Template))
        {
            return new ValidationError([new("template", "Write a template, or reset it to the shipped one.")], ConversationsErrors.AssistantInvalid);
        }

        var changed = assistant.ChangeAgenticTemplate(command.Template, timeProvider.GetUtcNow());
        if (changed.IsFailure)
        {
            return changed.Error;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return AgenticTemplates.ToDto(assistant);
    }
}
