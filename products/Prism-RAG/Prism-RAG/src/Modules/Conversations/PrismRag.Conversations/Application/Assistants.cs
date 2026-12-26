using PrismRag.Abstractions.Access;
using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Security;
using PrismRag.Abstractions.Storage;
using PrismRag.Conversations.Contracts;
using PrismRag.Conversations.Domain;
using PrismRag.Conversations.Infrastructure;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Models.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PageRequest = PrismRag.Infrastructure.Api.PageRequest;
using SortField = PrismRag.Infrastructure.Api.SortField;

namespace PrismRag.Conversations.Application;

/// <summary>An assistant with the entity tag of the version that was read.</summary>
internal sealed record VersionedAssistant(AssistantDto Assistant, uint Version);

internal sealed record CreateAssistantCommand(WorkspaceId Workspace, AssistantRequest Request) : ICommand<VersionedAssistant>;

internal sealed record UpdateAssistantCommand(WorkspaceId Workspace, AssistantId Assistant, AssistantRequest Request, uint IfMatch) : ICommand<VersionedAssistant>;

internal sealed record DuplicateAssistantCommand(WorkspaceId Workspace, AssistantId Assistant, DuplicateAssistantRequest Request) : ICommand<VersionedAssistant>;

internal sealed record DeleteAssistantCommand(WorkspaceId Workspace, AssistantId Assistant) : ICommand<bool>;

internal sealed record GetAssistantQuery(WorkspaceId Workspace, AssistantId Assistant) : IQuery<VersionedAssistant>;

/// <summary>A page of the caller's own assistants.</summary>
/// <param name="Workspace">The workspace.</param>
/// <param name="Search">Part of a name to look for, ignoring case.</param>
/// <param name="Page">The paging: <c>sort</c> by <c>name</c>, <c>createdAt</c> or <c>updatedAt</c>, the newest first by default.</param>
internal sealed record ListAssistantsQuery(WorkspaceId Workspace, string? Search, PageRequest Page) : IQuery<Page<AssistantDto>>;

/// <summary>What the handlers share: the view of an assistant, finding the caller's own, and checking what it uses.</summary>
internal static class Assistants
{
    /// <summary>The feature that model descriptions are asked for.</summary>
    public const string Feature = "conversations.assistants";

    public static Error NotFound { get; } = Error.NotFound(ConversationsErrors.AssistantNotFound, "There is no assistant with this id in the workspace, or you cannot see it.");

    public static AssistantDto ToDto(Assistant assistant) => new(
        assistant.Id,
        assistant.Name,
        assistant.Description,
        assistant.ChatModel,
        assistant.Generation,
        assistant.Greeting,
        assistant.Datasets,
        assistant.SystemPrompt,
        assistant.Variables,
        assistant.Retrieval,
        assistant.EmptyResponse,
        assistant.Features,
        assistant.OwnerUserId,
        assistant.Warnings,
        assistant.CreatedAt,
        assistant.UpdatedAt,
        assistant.AvatarBlob is not null)
    {
        Agentic = assistant.Agentic,
        HasCustomAgenticTemplate = assistant.AgenticTemplate is not null,
        WebSearch = assistant.WebSearch is { } search ? new AssistantWebSearchDto(search.Provider, search.MaxResults, search.Credential is not null) : null,
    };

    /// <summary>
    /// The web search asked for, checked: a provider that is enabled, with a key when it needs one (the one given, or
    /// the one kept for the same provider). Null when it may be kept, or none is asked for.
    /// </summary>
    public static ValidationError? WebSearchProblem(IEnumerable<IWebSearchProvider> providers, WebSearchSettings? settings, AssistantWebSearch? kept)
    {
        ArgumentNullException.ThrowIfNull(providers);
        if (settings is null || string.IsNullOrWhiteSpace(settings.Provider))
        {
            return null;
        }

        var id = settings.Provider.Trim();
        if (providers.FirstOrDefault(provider => provider.Descriptor.Id == id) is not { } found)
        {
            var enabled = string.Join(", ", providers.Select(provider => provider.Descriptor.Id).Order(StringComparer.Ordinal));
            return new ValidationError([new("webSearch.provider", $"No web search provider '{id}' is enabled{(enabled.Length == 0 ? string.Empty : $"; the enabled ones are {enabled}")}.")], ConversationsErrors.AssistantInvalid);
        }

        var hasKey = !string.IsNullOrWhiteSpace(settings.ApiKey) || kept is { Credential: not null } && kept.Provider == id;
        return found.Descriptor.RequiresCredential && !hasKey
            ? new ValidationError([new("webSearch.apiKey", $"The web search provider {found.Descriptor.DisplayName} needs a key.")], ConversationsErrors.AssistantInvalid)
            : null;
    }

    /// <summary>Keeps the web search's key given with the settings in the secret store, under the assistant's name, and its reference on the assistant.</summary>
    public static async Task KeepWebSearchKeyAsync(ISecretStore secrets, Assistant assistant, WebSearchSettings? settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(assistant);
        if (settings?.ApiKey is { Length: > 0 } key && !string.IsNullOrWhiteSpace(key) && assistant.WebSearch is not null)
        {
            var reference = await secrets.StoreAsync(SecretScope.ForWorkspace(assistant.WorkspaceId), $"assistant/{assistant.Id}/web-search", key.Trim(), cancellationToken).ConfigureAwait(false);
            assistant.KeepWebSearchKey(reference.Value);
        }
    }

    public static VersionedAssistant Versioned(ConversationsDbContext context, Assistant assistant) =>
        new(ToDto(assistant), ConcurrencyToken.Of(context, assistant) ?? 0);

    /// <summary>The caller's own assistant: another member's is not found, as a private resource is (FR-ID-023).</summary>
    public static Task<Assistant?> FindOwnAsync(ConversationsDbContext context, IWorkspaceContext workspace, AssistantId id, CancellationToken cancellationToken) =>
        workspace.User is { } user
            ? context.Assistants.Live().FirstOrDefaultAsync(assistant => assistant.Id == id && assistant.OwnerUserId == user, cancellationToken)
            : Task.FromResult<Assistant?>(null);

    /// <summary>
    /// What an assistant uses, checked: a chat model (the one named, or the workspace's default) that can chat; and the
    /// datasets and retrieval settings, which retrieval checks as it would a retrieval of them.
    /// </summary>
    public static async Task<Result<string>> CheckAsync(IPlatformModelResolver models, IRetrievalService retrieval, AssistantRequest request, CancellationToken cancellationToken)
    {
        var checkedRetrieval = await retrieval.CheckAsync(request.Datasets ?? [], request.Retrieval ?? RetrievalSettings.Default, cancellationToken).ConfigureAwait(false);
        if (checkedRetrieval.IsFailure)
        {
            return checkedRetrieval.Error is ValidationError invalid
                ? new ValidationError(invalid.Errors.SelectMany(error => error.Value.Select(message => new KeyValuePair<string, string>($"retrieval.{error.Key}", message))), ConversationsErrors.AssistantInvalid)
                : checkedRetrieval.Error;
        }

        ModelRef reference;
        try
        {
            if (request.ChatModel is null)
            {
                reference = await models.ResolveDefaultAsync(ModelCapabilities.Chat, cancellationToken).ConfigureAwait(false);
            }
            else if (!ModelRef.TryParse(request.ChatModel, out reference))
            {
                return new ValidationError([new("chatModel", "Write the model as model@instance@provider, such as gpt-4o@main@openai.")], ModelsErrorCodes.ReferenceInvalid);
            }

            var descriptor = await models.DescribeAsync(reference, cancellationToken).ConfigureAwait(false);
            if (!descriptor.Capabilities.HasFlag(ModelCapabilities.Chat))
            {
                return Error.Unprocessable(ModelsErrorCodes.CapabilityMissing, $"{reference} is not a chat model.");
            }

            // The agentic mode's own model, when it has one, investigates and answers: a chat model too.
            if (request.Agentic?.Model is { Length: > 0 } agentic)
            {
                if (!ModelRef.TryParse(agentic, out var decision))
                {
                    return new ValidationError([new("agentic.model", "Write the model as model@instance@provider, such as gpt-4o@main@openai.")], ModelsErrorCodes.ReferenceInvalid);
                }

                if (!(await models.DescribeAsync(decision, cancellationToken).ConfigureAwait(false)).Capabilities.HasFlag(ModelCapabilities.Chat))
                {
                    return Error.Unprocessable(ModelsErrorCodes.CapabilityMissing, $"{decision} is not a chat model.");
                }
            }
        }
        catch (ModelResolutionException failure)
        {
            return failure.Error;
        }

        return reference.ToString();
    }
}

internal sealed class CreateAssistantHandler(ConversationsDbContext context, IWorkspaceContext workspace, IPlatformModelResolver models, IRetrievalService retrieval, TimeProvider timeProvider, ISecretStore secrets, IEnumerable<IWebSearchProvider> webSearch) : ICommandHandler<CreateAssistantCommand, VersionedAssistant>
{
    public async Task<Result<VersionedAssistant>> HandleAsync(CreateAssistantCommand command, CancellationToken cancellationToken)
    {
        if (workspace.User is not { } owner)
        {
            return Error.Forbidden(PermissionErrorCodes.Forbidden, "An assistant is created by a user.");
        }

        var model = await Assistants.CheckAsync(models, retrieval, command.Request, cancellationToken).ConfigureAwait(false);
        if (model.IsFailure)
        {
            return model.Error;
        }

        if (Assistants.WebSearchProblem(webSearch, command.Request.WebSearch, kept: null) is { } invalid)
        {
            return invalid;
        }

        var created = Assistant.Create(AssistantId.New(new IdFactory(timeProvider)), command.Workspace, owner, command.Request, model.Value, timeProvider.GetUtcNow());
        if (created.IsFailure)
        {
            return created.Error;
        }

        await Assistants.KeepWebSearchKeyAsync(secrets, created.Value, command.Request.WebSearch, cancellationToken).ConfigureAwait(false);
        context.Assistants.Add(created.Value);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Assistants.Versioned(context, created.Value);
    }
}

internal sealed class UpdateAssistantHandler(ConversationsDbContext context, IWorkspaceContext workspace, IPlatformModelResolver models, IRetrievalService retrieval, TimeProvider timeProvider, ISecretStore secrets, IEnumerable<IWebSearchProvider> webSearch) : ICommandHandler<UpdateAssistantCommand, VersionedAssistant>
{
    public async Task<Result<VersionedAssistant>> HandleAsync(UpdateAssistantCommand command, CancellationToken cancellationToken)
    {
        if (await Assistants.FindOwnAsync(context, workspace, command.Assistant, cancellationToken).ConfigureAwait(false) is not { } assistant)
        {
            return Assistants.NotFound;
        }

        // The change applies only to the version the caller read: one changed since fails it.
        context.Entry(assistant).Property(ConcurrencyToken.PropertyName).OriginalValue = command.IfMatch;
        var request = command.Request with { ChatModel = command.Request.ChatModel ?? assistant.ChatModel };
        var model = await Assistants.CheckAsync(models, retrieval, request, cancellationToken).ConfigureAwait(false);
        if (model.IsFailure)
        {
            return model.Error;
        }

        if (Assistants.WebSearchProblem(webSearch, request.WebSearch, assistant.WebSearch) is { } invalid)
        {
            return invalid;
        }

        var replaced = assistant.Replace(request, model.Value, timeProvider.GetUtcNow());
        if (replaced.IsFailure)
        {
            return replaced.Error;
        }

        await Assistants.KeepWebSearchKeyAsync(secrets, assistant, request.WebSearch, cancellationToken).ConfigureAwait(false);

        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Error.PreconditionFailed(EntityTags.Stale, "The assistant changed since you read it. Read it again and repeat the change.");
        }

        return Assistants.Versioned(context, assistant);
    }
}

internal sealed class DuplicateAssistantHandler(ConversationsDbContext context, IWorkspaceContext workspace, IBlobStore blobs, TimeProvider timeProvider) : ICommandHandler<DuplicateAssistantCommand, VersionedAssistant>
{
    public async Task<Result<VersionedAssistant>> HandleAsync(DuplicateAssistantCommand command, CancellationToken cancellationToken)
    {
        if (await Assistants.FindOwnAsync(context, workspace, command.Assistant, cancellationToken).ConfigureAwait(false) is not { } original)
        {
            return Assistants.NotFound;
        }

        var ids = new IdFactory(timeProvider);
        var copy = original.Duplicate(AssistantId.New(ids), command.Request.Name, timeProvider.GetUtcNow());
        if (copy.IsFailure)
        {
            return copy.Error;
        }

        // The copy's avatar is an image of its own, so that changing either leaves the other's as it was.
        if (original.AvatarBlob is { } avatar && BlobKey.TryParse(avatar, out var source) && await blobs.HeadAsync(source, cancellationToken).ConfigureAwait(false) is not null)
        {
            var key = AssistantAvatars.NewKey(command.Workspace, copy.Value.Id, ids);
            await blobs.CopyAsync(source, key, cancellationToken).ConfigureAwait(false);
            copy.Value.ChangeAvatar(key.Value, timeProvider.GetUtcNow());
        }

        context.Assistants.Add(copy.Value);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Assistants.Versioned(context, copy.Value);
    }
}

internal sealed class DeleteAssistantHandler(ConversationsDbContext context, IWorkspaceContext workspace, TimeProvider timeProvider) : ICommandHandler<DeleteAssistantCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(DeleteAssistantCommand command, CancellationToken cancellationToken)
    {
        if (await Assistants.FindOwnAsync(context, workspace, command.Assistant, cancellationToken).ConfigureAwait(false) is not { } assistant)
        {
            return Assistants.NotFound;
        }

        assistant.Delete(timeProvider.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }
}

internal sealed class GetAssistantHandler(ConversationsDbContext context, IWorkspaceContext workspace) : IQueryHandler<GetAssistantQuery, VersionedAssistant>
{
    public async Task<Result<VersionedAssistant>> HandleAsync(GetAssistantQuery query, CancellationToken cancellationToken) =>
        await Assistants.FindOwnAsync(context, workspace, query.Assistant, cancellationToken).ConfigureAwait(false) is { } assistant
            ? Assistants.Versioned(context, assistant)
            : Assistants.NotFound;
}

internal sealed class ListAssistantsHandler(ConversationsDbContext context, IWorkspaceContext workspace) : IQueryHandler<ListAssistantsQuery, Page<AssistantDto>>
{
    /// <summary>The fields a list may be sorted by.</summary>
    public static IReadOnlyList<string> SortFields { get; } = ["name", "createdAt", "updatedAt"];

    public async Task<Result<Page<AssistantDto>>> HandleAsync(ListAssistantsQuery query, CancellationToken cancellationToken)
    {
        var page = query.Page;
        if (page.Sort.FirstOrDefault(field => !SortFields.Contains(field.Field, StringComparer.Ordinal)) is { } unknown)
        {
            return new ValidationError([new("sort", $"A list of assistants is sorted by {string.Join(", ", SortFields)}, not '{unknown.Field}'.")]);
        }

        // Only the caller's own: another member's assistants are private to them (FR-ID-023).
        var own = workspace.User is { } user
            ? context.Assistants.AsNoTracking().Live().Where(assistant => assistant.OwnerUserId == user)
            : context.Assistants.AsNoTracking().Where(_ => false);
        if (query.Search is { Length: > 0 } search)
        {
            var pattern = $"%{search.Trim().Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal)}%";
            own = own.Where(assistant => EF.Functions.ILike(assistant.Name, pattern));
        }

        var ordered = Order(own, page.Sort.Count > 0 ? page.Sort : [new SortField("createdAt", Descending: true)]);
        var offset = page.Cursor is { } cursor && Cursors.Decode(cursor) is { } decoded && decoded.StartsWith("at:", StringComparison.Ordinal) && int.TryParse(decoded.AsSpan(3), System.Globalization.CultureInfo.InvariantCulture, out var at) ? at : 0;
        var rows = await ordered.Skip(offset).Take(page.Limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new Page<AssistantDto>(
            [.. rows.Take(page.Limit).Select(Assistants.ToDto)],
            rows.Count > page.Limit ? Cursors.Encode("at:" + (offset + page.Limit).ToString(System.Globalization.CultureInfo.InvariantCulture)) : null,
            page.IncludeTotal ? await own.LongCountAsync(cancellationToken).ConfigureAwait(false) : null);
    }

    private static IQueryable<Assistant> Order(IQueryable<Assistant> source, IReadOnlyList<SortField> sort)
    {
        IOrderedQueryable<Assistant>? ordered = null;
        foreach (var field in sort)
        {
            ordered = field.Field switch
            {
                "name" => By(ordered, field.Descending, assistant => assistant.Name),
                "createdAt" => By(ordered, field.Descending, assistant => assistant.CreatedAt),
                _ => By(ordered, field.Descending, assistant => assistant.UpdatedAt),
            };
        }

        // The id last, so that rows equal in every sort key keep one order from page to page.
        return ordered!.ThenBy(assistant => assistant.Id);

        IOrderedQueryable<Assistant> By<TKey>(IOrderedQueryable<Assistant>? before, bool descending, System.Linq.Expressions.Expression<Func<Assistant, TKey>> key) =>
            (before, descending) switch
            {
                (null, false) => source.OrderBy(key),
                (null, true) => source.OrderByDescending(key),
                (_, false) => before.ThenBy(key),
                _ => before.ThenByDescending(key),
            };
    }
}
