using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Models.Contracts;
using PrismRag.Models.Domain;
using PrismRag.Models.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Models.Application;

internal sealed record ListModelGroupsQuery(WorkspaceId Workspace) : IQuery<IReadOnlyList<ModelGroupResponse>>;

internal sealed record GetModelGroupQuery(WorkspaceId Workspace, Guid Group) : IQuery<ModelGroupResponse>;

internal sealed record CreateModelGroupCommand(WorkspaceId Workspace, CreateModelGroupRequest Request) : ICommand<ModelGroupResponse>;

internal sealed record UpdateModelGroupCommand(WorkspaceId Workspace, Guid Group, UpdateModelGroupRequest Request) : ICommand<ModelGroupResponse>;

internal sealed record DeleteModelGroupCommand(WorkspaceId Workspace, Guid Group) : ICommand<bool>;

internal sealed record AddModelGroupMemberCommand(WorkspaceId Workspace, Guid Group, AddModelGroupMemberRequest Request) : ICommand<ModelGroupResponse>;

internal sealed record RemoveModelGroupMemberCommand(WorkspaceId Workspace, Guid Group, string Model) : ICommand<ModelGroupResponse>;

internal sealed record AccountBalanceQuery(WorkspaceId Workspace, Guid Instance) : IQuery<AccountBalanceResponse>;

/// <summary>What the handlers of model groups share: finding a group, checking its members, and its response.</summary>
internal static class ModelGroups
{
    public static Error NotFound { get; } = Error.NotFound(ModelsErrorCodes.GroupNotFound, "There is no model group with this id in the workspace.");

    public static Task<ModelGroup?> FindAsync(ModelsDbContext context, WorkspaceId workspace, Guid id, CancellationToken cancellationToken) =>
        context.ModelGroups.FirstOrDefaultAsync(group => group.Id == id && group.WorkspaceId == workspace, cancellationToken);

    public static Task<bool> NameTakenAsync(ModelsDbContext context, WorkspaceId workspace, string name, Guid except, CancellationToken cancellationToken) =>
        context.ModelGroups.AnyAsync(group => group.WorkspaceId == workspace && group.Name == name.Trim() && group.Id != except, cancellationToken);

    public static Error NameTaken(string name) =>
        Error.Conflict(ModelsErrorCodes.GroupNameTaken, $"The workspace already has a model group named {name.Trim()}.");

    public static ModelGroupResponse ToResponse(ModelGroup group) =>
        new(group.Id, group.Name, group.Reference.ToString(), group.Description, [.. group.Members.Select(member => member.ToString())], group.CreatedAt, group.UpdatedAt);

    /// <summary>
    /// Checks that each member is an enabled chat model of an instance of the workspace, as a group's members are
    /// rejected when they are configured and again when they are used (design document 04, section 2.2).
    /// </summary>
    public static async Task<Result> CheckMembersAsync(ModelsDbContext context, ProviderCatalogue catalogue, ModelDiscovery discovery, WorkspaceId workspace, IEnumerable<ModelRef> members, CancellationToken cancellationToken)
    {
        var failures = new List<KeyValuePair<string, string>>();
        var index = 0;
        foreach (var member in members)
        {
            var field = $"members[{index++}]";
            var instance = await context.ProviderInstances.AsNoTracking().Include(candidate => candidate.Models)
                .FirstOrDefaultAsync(candidate => candidate.WorkspaceId == workspace && candidate.ProviderId == member.Provider && candidate.Name == member.Instance, cancellationToken).ConfigureAwait(false);
            if (instance is null || catalogue.Find(instance.ProviderId) is not { } plugin)
            {
                failures.Add(new(field, $"The workspace has no instance of {member.Provider} named {member.Instance}."));
                continue;
            }

            var models = await discovery.ModelsOfAsync(instance, plugin, refresh: false, cancellationToken).ConfigureAwait(false);
            if (models.IsFailure)
            {
                return models.Error;
            }

            var model = models.Value.FirstOrDefault(candidate => candidate.Descriptor.Name == member.Model && !candidate.Stale);
            if (model is null)
            {
                failures.Add(new(field, $"{member.Instance} offers no model named {member.Model}."));
            }
            else if (!model.Enabled)
            {
                failures.Add(new(field, $"{member} is disabled."));
            }
            else if (!model.Descriptor.Capabilities.Supports(ModelCapabilities.Chat))
            {
                failures.Add(new(field, $"{member} cannot chat, and a group answers chats."));
            }
        }

        return failures.Count == 0 ? Result.Success() : new ValidationError(failures, ModelsErrorCodes.Invalid);
    }

    /// <summary>Points the workspace's defaults that name a group by its old name at its new one.</summary>
    public static async Task RenameDefaultsAsync(ModelsDbContext context, WorkspaceId workspace, string oldName, string newName, DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (var row in await DefaultsOfAsync(context, workspace, oldName, cancellationToken).ConfigureAwait(false))
        {
            row.Point(ModelRef.ForGroup(newName), now);
        }
    }

    /// <summary>The workspace's defaults that name the group.</summary>
    public static Task<List<DefaultModel>> DefaultsOfAsync(ModelsDbContext context, WorkspaceId workspace, string name, CancellationToken cancellationToken) =>
        context.DefaultModels.Where(row => row.WorkspaceId == workspace && row.Provider == ModelRef.GroupProvider && row.Instance == ModelRef.GroupInstance && row.Model == name).ToListAsync(cancellationToken);
}

internal sealed class ListModelGroupsHandler(ModelsDbContext context) : IQueryHandler<ListModelGroupsQuery, IReadOnlyList<ModelGroupResponse>>
{
    public async Task<Result<IReadOnlyList<ModelGroupResponse>>> HandleAsync(ListModelGroupsQuery query, CancellationToken cancellationToken)
    {
        var groups = await context.ModelGroups.AsNoTracking().Where(group => group.WorkspaceId == query.Workspace).ToListAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success<IReadOnlyList<ModelGroupResponse>>([.. groups.OrderBy(group => group.Name, StringComparer.Ordinal).Select(ModelGroups.ToResponse)]);
    }
}

internal sealed class GetModelGroupHandler(ModelsDbContext context) : IQueryHandler<GetModelGroupQuery, ModelGroupResponse>
{
    public async Task<Result<ModelGroupResponse>> HandleAsync(GetModelGroupQuery query, CancellationToken cancellationToken) =>
        await ModelGroups.FindAsync(context, query.Workspace, query.Group, cancellationToken).ConfigureAwait(false) is { } group
            ? ModelGroups.ToResponse(group)
            : ModelGroups.NotFound;
}

internal sealed class CreateModelGroupHandler(ModelsDbContext context, ProviderCatalogue catalogue, ModelDiscovery discovery, TimeProvider timeProvider) : ICommandHandler<CreateModelGroupCommand, ModelGroupResponse>
{
    public async Task<Result<ModelGroupResponse>> HandleAsync(CreateModelGroupCommand command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var created = ModelGroup.Create(new IdFactory(timeProvider).NewGuid(), command.Workspace, request.Name, request.Description, request.Members, timeProvider.GetUtcNow());
        if (created.IsFailure)
        {
            return created.Error;
        }

        var group = created.Value;
        if (await ModelGroups.NameTakenAsync(context, command.Workspace, group.Name, Guid.Empty, cancellationToken).ConfigureAwait(false))
        {
            return ModelGroups.NameTaken(group.Name);
        }

        var checkedMembers = await ModelGroups.CheckMembersAsync(context, catalogue, discovery, command.Workspace, group.Members, cancellationToken).ConfigureAwait(false);
        if (checkedMembers.IsFailure)
        {
            return checkedMembers.Error;
        }

        context.ModelGroups.Add(group);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return ModelGroups.ToResponse(group);
    }
}

internal sealed class UpdateModelGroupHandler(ModelsDbContext context, ProviderCatalogue catalogue, ModelDiscovery discovery, TimeProvider timeProvider) : ICommandHandler<UpdateModelGroupCommand, ModelGroupResponse>
{
    public async Task<Result<ModelGroupResponse>> HandleAsync(UpdateModelGroupCommand command, CancellationToken cancellationToken)
    {
        if (await ModelGroups.FindAsync(context, command.Workspace, command.Group, cancellationToken).ConfigureAwait(false) is not { } group)
        {
            return ModelGroups.NotFound;
        }

        var request = command.Request;
        var oldName = group.Name;
        var now = timeProvider.GetUtcNow();
        var updated = group.Update(request.Name, request.Description, request.Members, now);
        if (updated.IsFailure)
        {
            return updated.Error;
        }

        if (group.Name != oldName && await ModelGroups.NameTakenAsync(context, command.Workspace, group.Name, group.Id, cancellationToken).ConfigureAwait(false))
        {
            return ModelGroups.NameTaken(group.Name);
        }

        if (request.Members is not null)
        {
            var checkedMembers = await ModelGroups.CheckMembersAsync(context, catalogue, discovery, command.Workspace, group.Members, cancellationToken).ConfigureAwait(false);
            if (checkedMembers.IsFailure)
            {
                return checkedMembers.Error;
            }
        }

        // A default names its group, so a renamed group keeps its defaults.
        if (group.Name != oldName)
        {
            await ModelGroups.RenameDefaultsAsync(context, command.Workspace, oldName, group.Name, now, cancellationToken).ConfigureAwait(false);
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return ModelGroups.ToResponse(group);
    }
}

internal sealed class DeleteModelGroupHandler(ModelsDbContext context) : ICommandHandler<DeleteModelGroupCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(DeleteModelGroupCommand command, CancellationToken cancellationToken)
    {
        if (await ModelGroups.FindAsync(context, command.Workspace, command.Group, cancellationToken).ConfigureAwait(false) is not { } group)
        {
            return ModelGroups.NotFound;
        }

        // A default that names the group would point at nothing.
        context.DefaultModels.RemoveRange(await ModelGroups.DefaultsOfAsync(context, command.Workspace, group.Name, cancellationToken).ConfigureAwait(false));
        context.ModelGroups.Remove(group);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }
}

internal sealed class AddModelGroupMemberHandler(ModelsDbContext context, ProviderCatalogue catalogue, ModelDiscovery discovery, TimeProvider timeProvider) : ICommandHandler<AddModelGroupMemberCommand, ModelGroupResponse>
{
    public async Task<Result<ModelGroupResponse>> HandleAsync(AddModelGroupMemberCommand command, CancellationToken cancellationToken)
    {
        if (await ModelGroups.FindAsync(context, command.Workspace, command.Group, cancellationToken).ConfigureAwait(false) is not { } group)
        {
            return ModelGroups.NotFound;
        }

        var added = group.AddMember(command.Request.Model, command.Request.Position, timeProvider.GetUtcNow());
        if (added.IsFailure)
        {
            return added.Error;
        }

        var checkedMember = await ModelGroups.CheckMembersAsync(context, catalogue, discovery, command.Workspace, [ModelRef.Parse(command.Request.Model)], cancellationToken).ConfigureAwait(false);
        if (checkedMember.IsFailure)
        {
            return checkedMember.Error;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return ModelGroups.ToResponse(group);
    }
}

internal sealed class RemoveModelGroupMemberHandler(ModelsDbContext context, TimeProvider timeProvider) : ICommandHandler<RemoveModelGroupMemberCommand, ModelGroupResponse>
{
    public async Task<Result<ModelGroupResponse>> HandleAsync(RemoveModelGroupMemberCommand command, CancellationToken cancellationToken)
    {
        if (await ModelGroups.FindAsync(context, command.Workspace, command.Group, cancellationToken).ConfigureAwait(false) is not { } group)
        {
            return ModelGroups.NotFound;
        }

        var removed = group.RemoveMember(command.Model, timeProvider.GetUtcNow());
        if (removed.IsFailure)
        {
            return removed.Error;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return ModelGroups.ToResponse(group);
    }
}

/// <summary>
/// What is left on an instance's account (FR-MOD-015), from a provider that implements
/// <see cref="IAccountBalanceProvider"/>; from any other, or one that does not say, the balance is not supported, so
/// that it is not shown. A provider that fails to answer within seven seconds is reported as its failure.
/// </summary>
internal sealed class AccountBalanceHandler(ModelsDbContext context, ProviderCatalogue catalogue, TimeProvider timeProvider) : IQueryHandler<AccountBalanceQuery, AccountBalanceResponse>
{
    public async Task<Result<AccountBalanceResponse>> HandleAsync(AccountBalanceQuery query, CancellationToken cancellationToken)
    {
        if (await Instances.FindAsync(context, query.Workspace, query.Instance, cancellationToken).ConfigureAwait(false) is not { } instance)
        {
            return Instances.NotFound;
        }

        if (catalogue.Find(instance.ProviderId) is not IAccountBalanceProvider provider)
        {
            return new AccountBalanceResponse(Supported: false);
        }

        using var timeout = new CancellationTokenSource(ConnectionChecker.Timeout, timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            var balance = await provider.GetBalanceAsync(PluginInstances.Of(instance), linked.Token).ConfigureAwait(false);
            return balance is null ? new AccountBalanceResponse(Supported: false) : new AccountBalanceResponse(true, balance.Amount, balance.Currency);
        }
        catch (PortException failure)
        {
            return ModelErrors.From(failure);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return ModelErrors.From(new TimeoutPortException("The provider did not say the balance in time."));
        }
    }
}
