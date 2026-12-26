using PrismRag.Abstractions.Access;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Models.Contracts;
using PrismRag.Models.Domain;
using PrismRag.Models.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using ProviderInstance = PrismRag.Models.Domain.ProviderInstance;

namespace PrismRag.Models.Application;

internal sealed record ListProvidersQuery : IQuery<IReadOnlyList<ModelProviderResponse>>;

internal sealed record ListInstancesQuery(WorkspaceId Workspace) : IQuery<IReadOnlyList<ProviderInstanceResponse>>;

internal sealed record GetInstanceQuery(WorkspaceId Workspace, Guid Instance) : IQuery<ProviderInstanceResponse>;

internal sealed record CreateInstanceCommand(WorkspaceId Workspace, CreateProviderInstanceRequest Request) : ICommand<ProviderInstanceResponse>;

internal sealed record UpdateInstanceCommand(WorkspaceId Workspace, Guid Instance, UpdateProviderInstanceRequest Request) : ICommand<ProviderInstanceResponse>;

internal sealed record DeleteInstanceCommand(WorkspaceId Workspace, Guid Instance) : ICommand<bool>;

internal sealed record CheckSavedConnectionCommand(WorkspaceId Workspace, Guid Instance) : ICommand<ConnectionCheckResponse>;

internal sealed record CheckUnsavedConnectionCommand(WorkspaceId Workspace, CheckConnectionRequest Request) : ICommand<ConnectionCheckResponse>;

internal sealed record ListInstanceModelsQuery(WorkspaceId Workspace, Guid Instance, bool Refresh) : IQuery<IReadOnlyList<InstanceModelResponse>>;

internal sealed record SetModelEnabledCommand(WorkspaceId Workspace, Guid Instance, string Model, bool Enabled) : ICommand<InstanceModelResponse>;

internal sealed record AddManualModelCommand(WorkspaceId Workspace, Guid Instance, AddManualModelRequest Request) : ICommand<InstanceModelResponse>;

internal sealed record RemoveManualModelCommand(WorkspaceId Workspace, Guid Instance, string Model) : ICommand<bool>;

internal sealed record GetDefaultModelsQuery(WorkspaceId Workspace) : IQuery<IReadOnlyList<DefaultModelResponse>>;

internal sealed record SetDefaultModelCommand(WorkspaceId Workspace, string Capability, string Model) : ICommand<DefaultModelResponse>;

internal sealed record ResetDefaultModelCommand(WorkspaceId Workspace, string Capability) : ICommand<bool>;

internal sealed record ListUsableModelsQuery(WorkspaceId Workspace, string? Capability) : IQuery<IReadOnlyList<UsableModelResponse>>;

/// <summary>What the handlers share: finding an instance of the workspace with its provider, and the errors that recur.</summary>
internal static class Instances
{
    public static Error NotFound { get; } = Error.NotFound(ModelsErrorCodes.InstanceNotFound, "There is no provider instance with this id in the workspace.");

    public static Error UnknownProvider(string? provider) =>
        Error.Validation(ModelsErrorCodes.ProviderUnknown, $"No installed plugin provides models as '{provider}'. See the catalogue at /api/v1/model-providers.");

    public static async Task<ProviderInstance?> FindAsync(ModelsDbContext context, WorkspaceId workspace, Guid id, CancellationToken cancellationToken) =>
        await context.ProviderInstances.Include(instance => instance.Models)
            .FirstOrDefaultAsync(instance => instance.Id == id && instance.WorkspaceId == workspace, cancellationToken).ConfigureAwait(false);

    public static Task<bool> NameTakenAsync(ModelsDbContext context, WorkspaceId workspace, string provider, string name, Guid except, CancellationToken cancellationToken) =>
        context.ProviderInstances.AnyAsync(instance => instance.WorkspaceId == workspace && instance.ProviderId == provider && instance.Name == name.Trim() && instance.Id != except, cancellationToken);

    public static Error NameTaken(string name) =>
        Error.Conflict(ModelsErrorCodes.InstanceNameTaken, $"The workspace already has an instance of this provider named {name.Trim()}.");

    /// <summary>The name under which an instance's credential is kept in the secret store.</summary>
    public static string SecretName(Guid instance) => $"model-provider/{instance}";
}

internal sealed class ListProvidersHandler(ProviderCatalogue catalogue) : IQueryHandler<ListProvidersQuery, IReadOnlyList<ModelProviderResponse>>
{
    public Task<Result<IReadOnlyList<ModelProviderResponse>>> HandleAsync(ListProvidersQuery query, CancellationToken cancellationToken) =>
        Task.FromResult(Result.Success<IReadOnlyList<ModelProviderResponse>>([.. catalogue.All.Select(ProviderCatalogue.ToResponse)]));
}

internal sealed class ListInstancesHandler(ModelsDbContext context) : IQueryHandler<ListInstancesQuery, IReadOnlyList<ProviderInstanceResponse>>
{
    public async Task<Result<IReadOnlyList<ProviderInstanceResponse>>> HandleAsync(ListInstancesQuery query, CancellationToken cancellationToken)
    {
        var instances = await context.ProviderInstances.AsNoTracking().Where(instance => instance.WorkspaceId == query.Workspace).ToListAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success<IReadOnlyList<ProviderInstanceResponse>>([.. instances.OrderBy(instance => instance.ProviderId, StringComparer.Ordinal).ThenBy(instance => instance.Name, StringComparer.Ordinal).Select(PluginInstances.ToResponse)]);
    }
}

internal sealed class GetInstanceHandler(ModelsDbContext context) : IQueryHandler<GetInstanceQuery, ProviderInstanceResponse>
{
    public async Task<Result<ProviderInstanceResponse>> HandleAsync(GetInstanceQuery query, CancellationToken cancellationToken) =>
        await Instances.FindAsync(context, query.Workspace, query.Instance, cancellationToken).ConfigureAwait(false) is { } instance
            ? PluginInstances.ToResponse(instance)
            : Instances.NotFound;
}

internal sealed class CreateInstanceHandler(ModelsDbContext context, ProviderCatalogue catalogue, ISecretStore secrets, TimeProvider timeProvider) : ICommandHandler<CreateInstanceCommand, ProviderInstanceResponse>
{
    public async Task<Result<ProviderInstanceResponse>> HandleAsync(CreateInstanceCommand command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (catalogue.Find(request.ProviderId) is not { } plugin)
        {
            return Instances.UnknownProvider(request.ProviderId);
        }

        var id = new IdFactory(timeProvider).NewGuid();
        var created = ProviderInstance.Create(id, command.Workspace, plugin.Descriptor, request.Name, request.BaseUrl, request.Region, request.Settings, timeProvider.GetUtcNow());
        if (created.IsFailure)
        {
            return created.Error;
        }

        if (await Instances.NameTakenAsync(context, command.Workspace, plugin.Descriptor.Id, request.Name, Guid.Empty, cancellationToken).ConfigureAwait(false))
        {
            return Instances.NameTaken(request.Name);
        }

        var instance = created.Value;
        if (!string.IsNullOrEmpty(request.ApiKey))
        {
            var reference = await secrets.StoreAsync(SecretScope.ForWorkspace(command.Workspace), Instances.SecretName(id), request.ApiKey, cancellationToken).ConfigureAwait(false);
            instance.UseCredential(reference.Value, request.ApiKey);
        }

        context.ProviderInstances.Add(instance);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return PluginInstances.ToResponse(instance);
    }
}

internal sealed class UpdateInstanceHandler(ModelsDbContext context, ProviderCatalogue catalogue, ISecretStore secrets, TimeProvider timeProvider) : ICommandHandler<UpdateInstanceCommand, ProviderInstanceResponse>
{
    public async Task<Result<ProviderInstanceResponse>> HandleAsync(UpdateInstanceCommand command, CancellationToken cancellationToken)
    {
        if (await Instances.FindAsync(context, command.Workspace, command.Instance, cancellationToken).ConfigureAwait(false) is not { } instance)
        {
            return Instances.NotFound;
        }

        if (catalogue.Find(instance.ProviderId) is not { } plugin)
        {
            return Instances.UnknownProvider(instance.ProviderId);
        }

        var request = command.Request;
        var oldName = instance.Name;
        if (request.Name is { } name && await Instances.NameTakenAsync(context, command.Workspace, instance.ProviderId, name, instance.Id, cancellationToken).ConfigureAwait(false))
        {
            return Instances.NameTaken(name);
        }

        var credentialChanged = !string.IsNullOrEmpty(request.ApiKey);
        var updated = instance.Update(plugin.Descriptor, request.Name, request.BaseUrl, request.Region, request.Settings, credentialChanged, timeProvider.GetUtcNow());
        if (updated.IsFailure)
        {
            return updated.Error;
        }

        var previous = instance.SecretRef;
        if (credentialChanged)
        {
            var reference = await secrets.StoreAsync(SecretScope.ForWorkspace(command.Workspace), Instances.SecretName(instance.Id), request.ApiKey!, cancellationToken).ConfigureAwait(false);
            instance.UseCredential(reference.Value, request.ApiKey!);
        }

        // A default names its instance, so a renamed instance keeps its defaults.
        if (instance.Name != oldName)
        {
            foreach (var defaultModel in await context.DefaultModels.Where(row => row.WorkspaceId == command.Workspace && row.Provider == instance.ProviderId && row.Instance == oldName).ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                defaultModel.Point(defaultModel.Reference with { Instance = instance.Name }, timeProvider.GetUtcNow());
            }
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (credentialChanged && previous is not null && previous != instance.SecretRef)
        {
            await secrets.DeleteAsync(new SecretRef(previous), cancellationToken).ConfigureAwait(false);
        }

        return PluginInstances.ToResponse(instance);
    }
}

internal sealed class DeleteInstanceHandler(ModelsDbContext context, ISecretStore secrets, ModelDiscovery discovery, TimeProvider timeProvider) : ICommandHandler<DeleteInstanceCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(DeleteInstanceCommand command, CancellationToken cancellationToken)
    {
        if (await Instances.FindAsync(context, command.Workspace, command.Instance, cancellationToken).ConfigureAwait(false) is not { } instance)
        {
            return Instances.NotFound;
        }

        // A default that names the instance would point at nothing.
        context.DefaultModels.RemoveRange(await context.DefaultModels.Where(row => row.WorkspaceId == command.Workspace && row.Provider == instance.ProviderId && row.Instance == instance.Name).ToListAsync(cancellationToken).ConfigureAwait(false));
        instance.Delete(timeProvider.GetUtcNow());
        context.ProviderInstances.Remove(instance);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (instance.SecretRef is { } reference)
        {
            await secrets.DeleteAsync(new SecretRef(reference), cancellationToken).ConfigureAwait(false);
        }

        discovery.Forget(instance.Id);
        return true;
    }
}

internal sealed class CheckSavedConnectionHandler(ModelsDbContext context, ProviderCatalogue catalogue, ConnectionChecker checker, ISecretStore secrets) : ICommandHandler<CheckSavedConnectionCommand, ConnectionCheckResponse>
{
    public async Task<Result<ConnectionCheckResponse>> HandleAsync(CheckSavedConnectionCommand command, CancellationToken cancellationToken)
    {
        if (await Instances.FindAsync(context, command.Workspace, command.Instance, cancellationToken).ConfigureAwait(false) is not { } instance)
        {
            return Instances.NotFound;
        }

        if (catalogue.Find(instance.ProviderId) is not { } plugin)
        {
            return Instances.UnknownProvider(instance.ProviderId);
        }

        // A provider may quote the key it refused; it is read, as every reveal is audited, only to be masked.
        var credential = instance.SecretRef is { } reference ? await secrets.RevealAsync(new SecretRef(reference), cancellationToken).ConfigureAwait(false) : null;
        return await checker.CheckAsync(plugin, PluginInstances.Of(instance), credential, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Checks a configuration that is not saved: its credential is kept for the length of the check only.</summary>
internal sealed class CheckUnsavedConnectionHandler(ProviderCatalogue catalogue, ConnectionChecker checker, ISecretStore secrets, TimeProvider timeProvider) : ICommandHandler<CheckUnsavedConnectionCommand, ConnectionCheckResponse>
{
    public async Task<Result<ConnectionCheckResponse>> HandleAsync(CheckUnsavedConnectionCommand command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (catalogue.Find(request.ProviderId) is not { } plugin)
        {
            return Instances.UnknownProvider(request.ProviderId);
        }

        var id = new IdFactory(timeProvider).NewGuid();
        var draft = ProviderInstance.Create(id, command.Workspace, plugin.Descriptor, "check", request.BaseUrl, request.Region, request.Settings, timeProvider.GetUtcNow());
        if (draft.IsFailure)
        {
            return draft.Error;
        }

        SecretRef? reference = string.IsNullOrEmpty(request.ApiKey)
            ? null
            : await secrets.StoreAsync(SecretScope.ForWorkspace(command.Workspace), $"model-provider-check/{id}", request.ApiKey, cancellationToken).ConfigureAwait(false);
        try
        {
            var instance = PluginInstances.Of(draft.Value) with { Credential = reference };
            return await checker.CheckAsync(plugin, instance, request.ApiKey, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (reference is { } stored)
            {
                await secrets.DeleteAsync(stored, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }
}

internal sealed class ListInstanceModelsHandler(ModelsDbContext context, ProviderCatalogue catalogue, ModelDiscovery discovery) : IQueryHandler<ListInstanceModelsQuery, IReadOnlyList<InstanceModelResponse>>
{
    public async Task<Result<IReadOnlyList<InstanceModelResponse>>> HandleAsync(ListInstanceModelsQuery query, CancellationToken cancellationToken)
    {
        if (await Instances.FindAsync(context, query.Workspace, query.Instance, cancellationToken).ConfigureAwait(false) is not { } instance)
        {
            return Instances.NotFound;
        }

        if (catalogue.Find(instance.ProviderId) is not { } plugin)
        {
            return Instances.UnknownProvider(instance.ProviderId);
        }

        var models = await discovery.ModelsOfAsync(instance, plugin, query.Refresh, cancellationToken).ConfigureAwait(false);
        return models.IsFailure ? models.Error : Result.Success<IReadOnlyList<InstanceModelResponse>>([.. models.Value.Select(model => PluginInstances.ToResponse(instance, model))]);
    }
}

internal sealed class SetModelEnabledHandler(ModelsDbContext context, ProviderCatalogue catalogue, ModelDiscovery discovery, TimeProvider timeProvider) : ICommandHandler<SetModelEnabledCommand, InstanceModelResponse>
{
    public async Task<Result<InstanceModelResponse>> HandleAsync(SetModelEnabledCommand command, CancellationToken cancellationToken)
    {
        if (await Instances.FindAsync(context, command.Workspace, command.Instance, cancellationToken).ConfigureAwait(false) is not { } instance)
        {
            return Instances.NotFound;
        }

        if (catalogue.Find(instance.ProviderId) is not { } plugin)
        {
            return Instances.UnknownProvider(instance.ProviderId);
        }

        var models = await discovery.ModelsOfAsync(instance, plugin, refresh: false, cancellationToken).ConfigureAwait(false);
        if (models.IsFailure)
        {
            return models.Error;
        }

        if (!models.Value.Any(model => model.Descriptor.Name == command.Model))
        {
            return Error.NotFound(ModelsErrorCodes.ModelNotFound, $"The instance offers no model named {command.Model}.");
        }

        instance.SetModelEnabled(command.Model, command.Enabled, timeProvider.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // The listing is held, so merging again costs no call to the provider.
        var updated = (await discovery.ModelsOfAsync(instance, plugin, refresh: false, cancellationToken).ConfigureAwait(false)).Value.First(model => model.Descriptor.Name == command.Model);
        return PluginInstances.ToResponse(instance, updated);
    }
}

internal sealed class AddManualModelHandler(ModelsDbContext context, TimeProvider timeProvider) : ICommandHandler<AddManualModelCommand, InstanceModelResponse>
{
    public async Task<Result<InstanceModelResponse>> HandleAsync(AddManualModelCommand command, CancellationToken cancellationToken)
    {
        if (await Instances.FindAsync(context, command.Workspace, command.Instance, cancellationToken).ConfigureAwait(false) is not { } instance)
        {
            return Instances.NotFound;
        }

        var request = command.Request;
        if (!ModelCapabilitiesExtensions.TryParse(string.Join(',', request.Capabilities ?? []), out var capabilities))
        {
            var every = Enum.GetValues<ModelCapabilities>().Aggregate(ModelCapabilities.None, (all, flag) => all | flag);
            return new ValidationError([new("capabilities", $"Choose from: {string.Join(", ", every.ToNames())}.")], ModelsErrorCodes.Invalid);
        }

        var added = instance.AddManualModel(request.Name, capabilities, request.ContextWindow, request.MaxOutputTokens, request.EmbeddingDimensions, timeProvider.GetUtcNow());
        if (added.IsFailure)
        {
            return added.Error;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var model = ModelCatalogMerger.Merge([], [], instance.Models).First(candidate => candidate.Descriptor.Name == added.Value.ModelName);
        return PluginInstances.ToResponse(instance, model);
    }
}

internal sealed class RemoveManualModelHandler(ModelsDbContext context, TimeProvider timeProvider) : ICommandHandler<RemoveManualModelCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(RemoveManualModelCommand command, CancellationToken cancellationToken)
    {
        if (await Instances.FindAsync(context, command.Workspace, command.Instance, cancellationToken).ConfigureAwait(false) is not { } instance)
        {
            return Instances.NotFound;
        }

        var removed = instance.RemoveManualModel(command.Model, timeProvider.GetUtcNow());
        if (removed.IsFailure)
        {
            return removed.Error;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }
}

internal sealed class GetDefaultModelsHandler(ModelsDbContext context) : IQueryHandler<GetDefaultModelsQuery, IReadOnlyList<DefaultModelResponse>>
{
    public async Task<Result<IReadOnlyList<DefaultModelResponse>>> HandleAsync(GetDefaultModelsQuery query, CancellationToken cancellationToken)
    {
        var rows = await context.DefaultModels.AsNoTracking().Where(row => row.WorkspaceId == query.Workspace).ToListAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success<IReadOnlyList<DefaultModelResponse>>(
            [.. DefaultCapabilities.All.Select(entry => new DefaultModelResponse(entry.Name, rows.FirstOrDefault(row => row.Capability == entry.Name)?.Reference.ToString()))]);
    }
}

internal sealed class SetDefaultModelHandler(ModelsDbContext context, ProviderCatalogue catalogue, ModelDiscovery discovery, IPlatformModelResolver resolver, TimeProvider timeProvider) : ICommandHandler<SetDefaultModelCommand, DefaultModelResponse>
{
    public async Task<Result<DefaultModelResponse>> HandleAsync(SetDefaultModelCommand command, CancellationToken cancellationToken)
    {
        if (DefaultCapabilities.Required(command.Capability) is null)
        {
            return DefaultCapabilities.CanBeDefault(command.Capability, null).Error;
        }

        if (!ModelRef.TryParse(command.Model, out var reference))
        {
            return new ValidationError([new("model", "Write the model as model@instance@provider, such as gpt-4o@main@openai.")], ModelsErrorCodes.ReferenceInvalid);
        }

        var allowed = reference.IsGroup
            ? await GroupCanBeDefaultAsync(command.Capability, reference, cancellationToken).ConfigureAwait(false)
            : await ModelCanBeDefaultAsync(command, reference, cancellationToken).ConfigureAwait(false);
        if (allowed.IsFailure)
        {
            return allowed.Error;
        }

        var now = timeProvider.GetUtcNow();
        var row = await context.DefaultModels.FirstOrDefaultAsync(existing => existing.WorkspaceId == command.Workspace && existing.Capability == command.Capability, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            context.DefaultModels.Add(new DefaultModel(command.Workspace, command.Capability, reference, now));
        }
        else
        {
            row.Point(reference, now);
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new DefaultModelResponse(command.Capability, reference.ToString());
    }

    private async Task<Result> ModelCanBeDefaultAsync(SetDefaultModelCommand command, ModelRef reference, CancellationToken cancellationToken)
    {
        var instance = await context.ProviderInstances.Include(candidate => candidate.Models)
            .FirstOrDefaultAsync(candidate => candidate.WorkspaceId == command.Workspace && candidate.ProviderId == reference.Provider && candidate.Name == reference.Instance, cancellationToken).ConfigureAwait(false);
        if (instance is null || catalogue.Find(instance.ProviderId) is not { } plugin)
        {
            return Error.NotFound(ModelsErrorCodes.InstanceNotFound, $"The workspace has no instance of {reference.Provider} named {reference.Instance}.");
        }

        var models = await discovery.ModelsOfAsync(instance, plugin, refresh: false, cancellationToken).ConfigureAwait(false);
        return models.IsFailure ? models.Error : DefaultCapabilities.CanBeDefault(command.Capability, models.Value.FirstOrDefault(model => model.Descriptor.Name == reference.Model));
    }

    // A group answers chats, so it may be the default chat or vision model when its members can do what is needed.
    private async Task<Result> GroupCanBeDefaultAsync(string capability, ModelRef reference, CancellationToken cancellationToken)
    {
        if (capability is not ("chat" or "vision"))
        {
            return Error.Unprocessable(ModelsErrorCodes.CapabilityMissing, $"A model group answers chats, so it cannot be the default {capability} model.");
        }

        try
        {
            var group = await resolver.DescribeAsync(reference, cancellationToken).ConfigureAwait(false);
            return DefaultCapabilities.CanBeDefault(capability, new EffectiveModel(group, Enabled: true, ModelSource.Manual, Stale: false));
        }
        catch (ModelResolutionException failure)
        {
            return failure.Error;
        }
    }
}

internal sealed class ResetDefaultModelHandler(ModelsDbContext context) : ICommandHandler<ResetDefaultModelCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(ResetDefaultModelCommand command, CancellationToken cancellationToken)
    {
        if (DefaultCapabilities.Required(command.Capability) is null)
        {
            return DefaultCapabilities.CanBeDefault(command.Capability, null).Error;
        }

        var row = await context.DefaultModels.FirstOrDefaultAsync(existing => existing.WorkspaceId == command.Workspace && existing.Capability == command.Capability, cancellationToken).ConfigureAwait(false);
        if (row is not null)
        {
            context.DefaultModels.Remove(row);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return true;
    }
}

/// <summary>The usable models of the current workspace, for the OpenAI-compatible API (FR-API-010).</summary>
internal sealed class ModelDirectory(IDispatcher dispatcher, IWorkspaceContext workspace) : IModelDirectory
{
    public async Task<IReadOnlyList<UsableModelResponse>> UsableAsync(string? capability, CancellationToken cancellationToken)
    {
        if (workspace.Current is not { } current)
        {
            return [];
        }

        var usable = await dispatcher.QueryAsync(new ListUsableModelsQuery(current, capability), cancellationToken).ConfigureAwait(false);
        return usable.IsSuccess ? usable.Value : [];
    }
}

/// <summary>The enabled models of every instance of the workspace that can do what is asked, for the features' selectors.</summary>
internal sealed class ListUsableModelsHandler(ModelsDbContext context, ProviderCatalogue catalogue, ModelDiscovery discovery, IPlatformModelResolver resolver) : IQueryHandler<ListUsableModelsQuery, IReadOnlyList<UsableModelResponse>>
{
    public async Task<Result<IReadOnlyList<UsableModelResponse>>> HandleAsync(ListUsableModelsQuery query, CancellationToken cancellationToken)
    {
        var required = ModelCapabilities.None;
        if (query.Capability is { Length: > 0 } capability)
        {
            if (DefaultCapabilities.Required(capability) is { } forDefault)
            {
                required = forDefault;
            }
            else if (!ModelCapabilitiesExtensions.TryParse(capability, out required))
            {
                return new ValidationError([new("capability", $"'{capability}' is not a model capability.")], ModelsErrorCodes.Invalid);
            }
        }

        var instances = await context.ProviderInstances.Include(instance => instance.Models).Where(instance => instance.WorkspaceId == query.Workspace).ToListAsync(cancellationToken).ConfigureAwait(false);
        var usable = new List<UsableModelResponse>();
        foreach (var instance in instances.OrderBy(instance => instance.ProviderId, StringComparer.Ordinal).ThenBy(instance => instance.Name, StringComparer.Ordinal))
        {
            if (catalogue.Find(instance.ProviderId) is not { } plugin)
            {
                continue;
            }

            // An instance whose provider cannot be reached offers nothing for now; the others still do.
            var models = await discovery.ModelsOfAsync(instance, plugin, refresh: false, cancellationToken).ConfigureAwait(false);
            foreach (var model in models.IsSuccess ? models.Value : [])
            {
                if (model.Enabled && !model.Stale && model.Descriptor.Capabilities.Supports(required) && model.Descriptor.Capabilities != ModelCapabilities.None)
                {
                    usable.Add(new UsableModelResponse(
                        new ModelRef(model.Descriptor.Name, instance.Name, instance.ProviderId).ToString(),
                        model.Descriptor.Name,
                        instance.Id,
                        instance.Name,
                        instance.ProviderId,
                        model.Descriptor.Capabilities.ToNames(),
                        model.Descriptor.ContextWindow,
                        model.Descriptor.EmbeddingDimensions));
                }
            }
        }

        // The workspace's model groups answer chats: they are offered wherever a chat model is chosen (FR-MOD-013).
        if ((required & ~(ModelCapabilities.Chat | ModelCapabilities.Vision | ModelCapabilities.Streaming | ModelCapabilities.Tools | ModelCapabilities.StructuredOutput | ModelCapabilities.Reasoning)) == ModelCapabilities.None)
        {
            var groups = await context.ModelGroups.AsNoTracking().Where(group => group.WorkspaceId == query.Workspace).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var group in groups.OrderBy(group => group.Name, StringComparer.Ordinal))
            {
                ModelDescriptor described;
                try
                {
                    described = await resolver.DescribeAsync(group.Reference, cancellationToken).ConfigureAwait(false);
                }
                catch (ModelResolutionException)
                {
                    // A group none of whose members can be used offers nothing for now.
                    continue;
                }

                if (described.Capabilities.Supports(required))
                {
                    usable.Add(new UsableModelResponse(group.Reference.ToString(), group.Name, group.Id, ModelRef.GroupInstance, ModelRef.GroupProvider, described.Capabilities.ToNames(), described.ContextWindow, null));
                }
            }
        }

        return usable;
    }
}

/// <summary>
/// The default model for a capability, for a feature that is given no model of its own (FR-MOD-009): the workspace's,
/// then the operator's platform default (<see cref="ModelSelectionRules"/>). The model resolver answers
/// <c>ResolveDefaultAsync</c> with it.
/// </summary>
internal sealed class DefaultModelsService(ModelsDbContext context, IOptions<ModelsOptions> options)
{
    public async Task<Result<ModelRef>> ResolveDefaultAsync(WorkspaceId workspace, ModelCapabilities capability, CancellationToken cancellationToken)
    {
        if (DefaultCapabilities.NameOf(capability) is not { } name)
        {
            return Error.Validation(ModelsErrorCodes.ReferenceInvalid, $"{string.Join(", ", capability.ToNames())} has no default model.");
        }

        var row = await context.DefaultModels.AsNoTracking().FirstOrDefaultAsync(existing => existing.WorkspaceId == workspace && existing.Capability == name, cancellationToken).ConfigureAwait(false);
        ModelRef? platform = options.Value.PlatformDefaults.TryGetValue(name, out var text) && ModelRef.TryParse(text, out var parsed) ? parsed : null;
        return ModelSelectionRules.Select(named: null, row?.Reference, platform, name);
    }
}
