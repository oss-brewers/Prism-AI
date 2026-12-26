using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Models;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Models.Contracts;
using PrismRag.Models.Domain;
using PrismRag.Models.Gateway;
using PrismRag.Models.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;
using PluginInstance = PrismRag.Abstractions.Models.ProviderInstance;
using ProviderInstance = PrismRag.Models.Domain.ProviderInstance;

namespace PrismRag.Models.Application;

/// <summary>
/// Which model a feature uses (design document 04, section 2.2): the one it names; when it names none, the workspace's
/// default for the capability; when that is not set, the platform's; otherwise the feature is told that no model is
/// configured.
/// </summary>
internal static class ModelSelectionRules
{
    public static Result<ModelRef> Select(ModelRef? named, ModelRef? workspaceDefault, ModelRef? platformDefault, string capability) =>
        named ?? workspaceDefault ?? platformDefault
        ?? (Result<ModelRef>)Error.Unprocessable(ModelsErrorCodes.NotConfigured, $"The workspace has no default {capability} model. An administrator chooses one under default models.");
}

/// <summary>What a cached client is made for: one model of one instance, at one credential version, as one kind of client.</summary>
/// <param name="Workspace">The workspace of the instance.</param>
/// <param name="Instance">The instance, by id: a reference names it by name, which a rename changes.</param>
/// <param name="Model">The model's name.</param>
/// <param name="CredentialVersion">The instance's credential version when the client was made.</param>
/// <param name="Kind">The kind of client: chat, embedding, rerank, speech to text, text to speech or document recognition.</param>
internal readonly record struct ModelClientKey(WorkspaceId Workspace, Guid Instance, string Model, int CredentialVersion, ModelCapabilities Kind);

/// <summary>
/// The provider clients the resolver has made, kept while they are used. An entry that is not used for
/// <see cref="SlidingExpiry"/> is dropped, an entry of an instance whose credential version has risen is dropped as
/// soon as a newer one is asked for, and every entry of an instance is dropped when the instance changes or is deleted
/// (<see cref="ProviderInstanceChanged"/>). A dropped client is disposed.
/// </summary>
internal sealed class ModelClientCache(TimeProvider timeProvider) : IDisposable
{
    /// <summary>How long a client is kept after its last use.</summary>
    public static readonly TimeSpan SlidingExpiry = TimeSpan.FromMinutes(30);

    private readonly Lock _lock = new();
    private readonly Dictionary<ModelClientKey, Entry> _entries = [];
    private bool _disposed;

    /// <summary>How many clients are kept for an instance.</summary>
    public int CountOf(Guid instance)
    {
        lock (_lock)
        {
            return _entries.Keys.Count(key => key.Instance == instance);
        }
    }

    /// <summary>The client kept for the key, or a new one, which is kept from now on.</summary>
    public T GetOrCreate<T>(ModelClientKey key, Func<T> create)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(create);
        var dropped = new List<object>();
        T client;
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var now = timeProvider.GetUtcNow();
            foreach (var (other, entry) in _entries.ToList())
            {
                var outdated = other.Instance == key.Instance && other.CredentialVersion < key.CredentialVersion;
                if (outdated || now - entry.LastUsed >= SlidingExpiry)
                {
                    _entries.Remove(other);
                    dropped.Add(entry.Client);
                }
            }

            if (_entries.TryGetValue(key, out var found))
            {
                found.LastUsed = now;
                client = (T)found.Client;
            }
            else
            {
                client = create();
                _entries[key] = new Entry(client, now);
            }
        }

        DisposeAll(dropped);
        return client;
    }

    /// <summary>Drops, and disposes, every client of an instance.</summary>
    public void Invalidate(Guid instance)
    {
        var dropped = new List<object>();
        lock (_lock)
        {
            foreach (var (key, entry) in _entries.Where(pair => pair.Key.Instance == instance).ToList())
            {
                _entries.Remove(key);
                dropped.Add(entry.Client);
            }
        }

        DisposeAll(dropped);
    }

    public void Dispose()
    {
        List<object> dropped;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            dropped = [.. _entries.Values.Select(entry => entry.Client)];
            _entries.Clear();
        }

        DisposeAll(dropped);
    }

    private static void DisposeAll(List<object> clients)
    {
        foreach (var client in clients.OfType<IDisposable>())
        {
            client.Dispose();
        }
    }

    private sealed class Entry(object client, DateTimeOffset lastUsed)
    {
        public object Client { get; } = client;

        public DateTimeOffset LastUsed { get; set; } = lastUsed;
    }
}

/// <summary>
/// Resolves a model reference in the workspace the work acts in, or in the owning workspace it is bound to: finds the
/// instance and the model as the workspace sees it, checks that the model is enabled and can do what is asked, and
/// hands out the client its provider plugin makes, kept in <see cref="ModelClientCache"/> with the gateway pipelines
/// over it (WP-2.3). A chat client or an embedding generator is handed out as its per-call metering decorator.
/// </summary>
internal sealed class ModelResolver : IPlatformModelResolver
{
    private readonly Parts _parts;
    private readonly WorkspaceId? _owner;

    public ModelResolver(ModelsDbContext context, ProviderCatalogue catalogue, ModelDiscovery discovery, ModelClientCache cache, DefaultModelsService defaults, ModelGateway gateway)
        : this(new Parts(context, catalogue, discovery, cache, defaults, gateway), owner: null)
    {
    }

    private ModelResolver(Parts parts, WorkspaceId? owner)
    {
        _parts = parts;
        _owner = owner;
    }

    public async ValueTask<IChatClient> GetChatClientAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(use);
        using var scope = OpenScope(out var workspace);
        var reference = model ?? await DefaultAsync(workspace, DefaultKind(ModelCapabilities.Chat, use), cancellationToken).ConfigureAwait(false);
        if (!reference.IsGroup)
        {
            return Metered(await ChatPartsAsync(workspace, reference, use, cancellationToken).ConfigureAwait(false), use, failsOver: false);
        }

        // A model group (FR-MOD-013): each member that resolves gets its own metered pipeline, and the group's client
        // tries them in order. A member that does not resolve, such as one disabled since, is passed over.
        var group = await FindGroupAsync(workspace, reference, cancellationToken).ConfigureAwait(false);
        var resolved = new List<(ModelRef Reference, (ChatPipelines Pipelines, ModelCallContext Call, bool Capture) Parts)>();
        ModelResolutionException? first = null;
        foreach (var member in group.Members)
        {
            try
            {
                resolved.Add((member, await ChatPartsAsync(workspace, member, use, cancellationToken).ConfigureAwait(false)));
            }
            catch (ModelResolutionException failure)
            {
                first ??= failure;
            }
        }

        if (resolved.Count == 0)
        {
            throw first ?? Failure(Error.Unprocessable(ModelsErrorCodes.ModelNotFound, $"{reference} has no member that can be used."));
        }

        return new ModelGroupFailoverChatClient(reference, [.. resolved.Select((member, index) => (member.Reference, Metered(member.Parts, use, failsOver: index < resolved.Count - 1)))]);
    }

    public async ValueTask<IEmbeddingGenerator<string, Embedding<float>>> GetEmbeddingGeneratorAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default)
    {
        var gateway = _parts.Gateway;
        var (pipelines, call, capture) = await ResolveAsync(
            model,
            use,
            ModelCapabilities.Embedding,
            "embedding generators",
            resolved => resolved.Plugin is IEmbeddingModelFactory factory ? new EmbeddingPipelines(factory.CreateEmbeddingGenerator(resolved.PluginInstance, resolved.Spec.Model), gateway.EmbeddingBuilder, resolved.Spec) : null,
            cancellationToken).ConfigureAwait(false);
        return new UsageMeteringEmbeddingGenerator(new EmbeddingPipelineSelector(pipelines, use.Lane, capture), call, gateway.Usage, gateway.Time);
    }

    public async ValueTask<IReranker> GetRerankerAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) =>
        (await ResolveAsync(model, use, ModelCapabilities.Rerank, "rerankers", static resolved => (resolved.Plugin as IRerankModelFactory)?.CreateReranker(resolved.PluginInstance, resolved.Spec.Model), cancellationToken).ConfigureAwait(false)).Client;

    public async ValueTask<ISpeechToText> GetSpeechToTextAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) =>
        (await ResolveAsync(model, use, ModelCapabilities.SpeechToText, "transcribers", static resolved => (resolved.Plugin as ISpeechToTextModelFactory)?.CreateSpeechToText(resolved.PluginInstance, resolved.Spec.Model), cancellationToken).ConfigureAwait(false)).Client;

    public async ValueTask<ITextToSpeech> GetTextToSpeechAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) =>
        (await ResolveAsync(model, use, ModelCapabilities.TextToSpeech, "synthesisers", static resolved => (resolved.Plugin as ITextToSpeechModelFactory)?.CreateTextToSpeech(resolved.PluginInstance, resolved.Spec.Model), cancellationToken).ConfigureAwait(false)).Client;

    public async ValueTask<IDocumentOcr> GetDocumentOcrAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) =>
        (await ResolveAsync(model, use, ModelCapabilities.DocumentOcr, "document recognisers", static resolved => (resolved.Plugin as IDocumentOcrModelFactory)?.CreateDocumentOcr(resolved.PluginInstance, resolved.Spec.Model), cancellationToken).ConfigureAwait(false)).Client;

    public async ValueTask<ModelDescriptor> DescribeAsync(ModelRef model, CancellationToken cancellationToken = default)
    {
        using var scope = OpenScope(out var workspace);
        if (!model.IsGroup)
        {
            var (_, _, effective) = await FindAsync(workspace, model, cancellationToken).ConfigureAwait(false);
            return effective.Descriptor;
        }

        // A group can do what all its usable members can, and reads and writes no more than the least of them.
        var group = await FindGroupAsync(workspace, model, cancellationToken).ConfigureAwait(false);
        var members = new List<ModelDescriptor>();
        ModelResolutionException? first = null;
        foreach (var member in group.Members)
        {
            try
            {
                var (_, _, effective) = await FindAsync(workspace, member, cancellationToken).ConfigureAwait(false);
                if (effective.Enabled)
                {
                    members.Add(effective.Descriptor);
                }
            }
            catch (ModelResolutionException failure)
            {
                first ??= failure;
            }
        }

        if (members.Count == 0)
        {
            throw first ?? Failure(Error.Unprocessable(ModelsErrorCodes.ModelDisabled, $"Every member of {model} is disabled."));
        }

        return new ModelDescriptor(
            group.Name,
            members.Aggregate(members[0].Capabilities, (all, member) => all & member.Capabilities),
            ContextWindow: members.Any(member => member.ContextWindow is null) ? null : members.Min(member => member.ContextWindow),
            MaxOutputTokens: members.Any(member => member.MaxOutputTokens is null) ? null : members.Min(member => member.MaxOutputTokens),
            TokenizerId: members.Select(member => member.TokenizerId).Distinct(StringComparer.Ordinal).Count() == 1 ? members[0].TokenizerId : null);
    }

    public async ValueTask<ModelRef> ResolveDefaultAsync(ModelCapabilities capability, CancellationToken cancellationToken = default)
    {
        using var scope = OpenScope(out var workspace);
        return await DefaultAsync(workspace, capability, cancellationToken).ConfigureAwait(false);
    }

    public IPlatformModelResolver InWorkspace(WorkspaceId owningWorkspace)
    {
        if (owningWorkspace.IsEmpty)
        {
            throw new ArgumentException("The owning workspace must be given.", nameof(owningWorkspace));
        }

        return new ModelResolver(_parts, owningWorkspace);
    }

    private static ModelResolutionException Failure(Error error) => new(error);

    private async ValueTask<(T Client, ModelCallContext Call, bool Capture)> ResolveAsync<T>(ModelRef? model, ModelUse use, ModelCapabilities kind, string clients, Func<ResolvedModel, T?> create, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(use);
        using var scope = OpenScope(out var workspace);

        // A use that needs more than the kind of client, such as vision, takes that capability's default when it has one.
        var reference = model ?? await DefaultAsync(workspace, DefaultKind(kind, use), cancellationToken).ConfigureAwait(false);
        if (reference.IsGroup)
        {
            throw Failure(Error.Unprocessable(ModelsErrorCodes.CapabilityMissing, $"{reference} is a model group, which answers chats only. Name one of its models."));
        }

        return await ResolveInScopeAsync(workspace, reference, use, kind, clients, create, cancellationToken).ConfigureAwait(false);
    }

    private static ModelCapabilities DefaultKind(ModelCapabilities kind, ModelUse use) =>
        DefaultCapabilities.NameOf(kind | use.Requires) is null ? kind : kind | use.Requires;

    private ValueTask<(ChatPipelines Client, ModelCallContext Call, bool Capture)> ChatPartsAsync(WorkspaceId workspace, ModelRef reference, ModelUse use, CancellationToken cancellationToken)
    {
        var gateway = _parts.Gateway;
        return ResolveInScopeAsync(
            workspace,
            reference,
            use,
            ModelCapabilities.Chat,
            "chat clients",
            resolved => resolved.Plugin is IChatModelFactory factory ? new ChatPipelines(factory.CreateChatClient(resolved.PluginInstance, resolved.Spec.Model), gateway.ChatBuilder, resolved.Spec) : null,
            cancellationToken);
    }

    private UsageMeteringChatClient Metered((ChatPipelines Pipelines, ModelCallContext Call, bool Capture) parts, ModelUse use, bool failsOver) =>
        new(new ChatPipelineSelector(parts.Pipelines, use.Lane, parts.Capture), parts.Call, _parts.Gateway.Usage, _parts.Gateway.Time, failsOver);

    private async Task<ModelGroup> FindGroupAsync(WorkspaceId workspace, ModelRef reference, CancellationToken cancellationToken) =>
        await _parts.Context.ModelGroups.AsNoTracking().FirstOrDefaultAsync(group => group.WorkspaceId == workspace && group.Name == reference.Model, cancellationToken).ConfigureAwait(false)
        ?? throw Failure(Error.NotFound(ModelsErrorCodes.GroupNotFound, $"The workspace has no model group named {reference.Model}."));

    private async ValueTask<(T Client, ModelCallContext Call, bool Capture)> ResolveInScopeAsync<T>(WorkspaceId workspace, ModelRef reference, ModelUse use, ModelCapabilities kind, string clients, Func<ResolvedModel, T?> create, CancellationToken cancellationToken)
        where T : class
    {
        var required = kind | use.Requires;
        var (instance, plugin, effective) = await FindAsync(workspace, reference, cancellationToken).ConfigureAwait(false);
        var descriptor = effective.Descriptor;
        if (!effective.Enabled)
        {
            throw Failure(Error.Unprocessable(ModelsErrorCodes.ModelDisabled, $"{reference} is disabled. An administrator enables it under the instance's models."));
        }

        if (!descriptor.Capabilities.Supports(required))
        {
            throw Failure(Error.Unprocessable(ModelsErrorCodes.CapabilityMissing, $"{reference} cannot do {string.Join(", ", (required & ~descriptor.Capabilities).ToNames())}."));
        }

        var capture = await _parts.Gateway.Content.CaptureAsync(workspace, cancellationToken).ConfigureAwait(false);
        var key = new ModelClientKey(workspace, instance.Id, descriptor.Name, instance.CredentialVersion, kind);
        var resolved = new ResolvedModel(plugin, PluginInstances.Of(instance), new PipelineSpec(workspace, instance.Id, instance.SettingValues, descriptor, use.Lane, capture, _parts.Gateway.Tokens.For(descriptor), plugin.Descriptor.Id));
        var client = _parts.Cache.GetOrCreate(key, () => create(resolved)
            ?? throw Failure(Error.Unprocessable(ModelsErrorCodes.CapabilityMissing, $"{plugin.Descriptor.DisplayName} makes no {clients}.")));
        return (client, new ModelCallContext(workspace, WorkspaceScope.CurrentUser, reference, instance.Id, descriptor, use), capture);
    }

    private async Task<ModelRef> DefaultAsync(WorkspaceId workspace, ModelCapabilities capability, CancellationToken cancellationToken)
    {
        var selected = await _parts.Defaults.ResolveDefaultAsync(workspace, capability, cancellationToken).ConfigureAwait(false);
        return selected.IsSuccess ? selected.Value : throw Failure(selected.Error);
    }

    private async Task<(ProviderInstance Instance, IModelProviderPlugin Plugin, EffectiveModel Model)> FindAsync(WorkspaceId workspace, ModelRef reference, CancellationToken cancellationToken)
    {
        var instance = await _parts.Context.ProviderInstances.AsNoTracking().Include(candidate => candidate.Models)
            .FirstOrDefaultAsync(candidate => candidate.WorkspaceId == workspace && candidate.ProviderId == reference.Provider && candidate.Name == reference.Instance, cancellationToken).ConfigureAwait(false)
            ?? throw Failure(Error.NotFound(ModelsErrorCodes.InstanceNotFound, $"The workspace has no instance of {reference.Provider} named {reference.Instance}."));
        var plugin = _parts.Catalogue.Find(instance.ProviderId) ?? throw Failure(Instances.UnknownProvider(instance.ProviderId));
        var models = await _parts.Discovery.ModelsOfAsync(instance, plugin, refresh: false, cancellationToken).ConfigureAwait(false);
        if (models.IsFailure)
        {
            throw Failure(models.Error);
        }

        // A model the provider no longer lists is kept only so that the workspace's entry for it is not lost.
        var model = models.Value.FirstOrDefault(candidate => candidate.Descriptor.Name == reference.Model && !candidate.Stale)
            ?? throw Failure(Error.NotFound(ModelsErrorCodes.ModelNotFound, $"{reference.Instance} offers no model named {reference.Model}."));
        return (instance, plugin, model);
    }

    /// <summary>
    /// The workspace to resolve in. Bound to an owner, the resolver opens the owner's scope, which throws when another
    /// workspace's scope is open; unbound, it resolves in the current workspace.
    /// </summary>
    private IDisposable? OpenScope(out WorkspaceId workspace)
    {
        if (_owner is { } owner)
        {
            workspace = owner;
            return WorkspaceScope.Begin(owner);
        }

        workspace = WorkspaceScope.CurrentWorkspace
            ?? throw new InvalidOperationException("A model is resolved in a workspace. Resolve it inside the scope of a workspace, or bind the resolver to the owning workspace with InWorkspace.");
        return null;
    }

    private sealed record Parts(ModelsDbContext Context, ProviderCatalogue Catalogue, ModelDiscovery Discovery, ModelClientCache Cache, DefaultModelsService Defaults, ModelGateway Gateway);
}

/// <summary>A model ready for its provider's factory: the plugin, the instance as the plugin sees it, and what its pipelines are built for.</summary>
internal sealed record ResolvedModel(IModelProviderPlugin Plugin, PluginInstance PluginInstance, PipelineSpec Spec);

/// <summary>What the resolver wraps a provider client with: the pipeline builders, the usage queue, the content policy, the clock and the token counters.</summary>
internal sealed record ModelGateway(ChatClientPipelineBuilder ChatBuilder, EmbeddingPipelineBuilder EmbeddingBuilder, UsageChannel Usage, TelemetryContentPolicy Content, TimeProvider Time, ITokenCounterProvider Tokens);

/// <summary>Turns the module's domain events into the integration events others may know of.</summary>
internal sealed class ModelsEventMapper : IIntegrationEventMapper
{
    public IEnumerable<OutgoingEvent> Map(IDomainEvent domainEvent)
    {
        if (domainEvent is InstanceClientsChanged changed)
        {
            yield return OutgoingEvent.Of(new ProviderInstanceChanged(changed.Instance, changed.Workspace, changed.Provider, changed.Name, changed.CredentialVersion, changed.Deleted), changed.Workspace);
        }
    }
}

/// <summary>Frees the clients of an instance that changed or was deleted.</summary>
internal sealed class ModelClientCacheInvalidator(ModelClientCache cache) : IIntegrationEventHandler<ProviderInstanceChanged>
{
    /// <summary>The consumer's name, which its inbox records and its bus subscription carry.</summary>
    public const string Consumer = "models.client_cache";

    public Task<Result> HandleAsync(ProviderInstanceChanged integrationEvent, IntegrationEventContext eventContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        cache.Invalidate(integrationEvent.InstanceId);
        return Task.FromResult(Result.Success());
    }
}
