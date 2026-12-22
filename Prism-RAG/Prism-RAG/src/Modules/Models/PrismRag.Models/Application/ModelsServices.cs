using System.Collections.Concurrent;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Security;
using PrismRag.Models.Contracts;
using PrismRag.Models.Domain;
using PrismRag.SharedKernel;
using PluginInstance = PrismRag.Abstractions.Models.ProviderInstance;
using ProviderInstance = PrismRag.Models.Domain.ProviderInstance;

namespace PrismRag.Models.Application;

/// <summary>The providers of the installed model-provider plugins (FR-MOD-001): installing a plugin adds its provider.</summary>
internal sealed class ProviderCatalogue(IEnumerable<IModelProviderPlugin> plugins)
{
    private readonly IReadOnlyList<IModelProviderPlugin> _plugins = [.. plugins.DistinctBy(plugin => plugin.Descriptor.Id, StringComparer.Ordinal).OrderBy(plugin => plugin.Descriptor.DisplayName, StringComparer.Ordinal)];

    public IReadOnlyList<IModelProviderPlugin> All => _plugins;

    public IModelProviderPlugin? Find(string? providerId) => _plugins.FirstOrDefault(plugin => plugin.Descriptor.Id == providerId);

    /// <summary>The models a plugin ships in its catalogue, none when it ships none.</summary>
    public static IReadOnlyList<ModelDescriptor> PresetsOf(IModelProviderPlugin plugin) => plugin is IModelPresets presets ? presets.Presets : [];

    public static ModelProviderResponse ToResponse(IModelProviderPlugin plugin)
    {
        var descriptor = plugin.Descriptor;
        return new ModelProviderResponse(descriptor.Id, descriptor.DisplayName, descriptor.Capabilities.ToNames(), descriptor.SettingsSchema.Root.Clone(), descriptor.Regions);
    }
}

/// <summary>
/// The models of an instance: the provider's listing, kept for ten minutes per instance and credential version, merged
/// with its plugin's presets and the workspace's entries (FR-MOD-006).
/// </summary>
internal sealed class ModelDiscovery(TimeProvider timeProvider)
{
    /// <summary>How long a listing is kept.</summary>
    public static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<(Guid Instance, int CredentialVersion), (DateTimeOffset Until, IReadOnlyList<ModelDescriptor>? Models)> _listings = new();

    /// <summary>The merged models of an instance; a refresh asks the provider again.</summary>
    public async Task<Result<IReadOnlyList<EffectiveModel>>> ModelsOfAsync(ProviderInstance instance, IModelProviderPlugin plugin, bool refresh, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(plugin);
        var presets = ProviderCatalogue.PresetsOf(plugin);
        var key = (instance.Id, instance.CredentialVersion);
        var now = timeProvider.GetUtcNow();
        IReadOnlyList<ModelDescriptor>? listed;
        if (!refresh && _listings.TryGetValue(key, out var cached) && cached.Until > now)
        {
            listed = cached.Models;
        }
        else
        {
            try
            {
                listed = await plugin.ListModelsAsync(PluginInstances.Of(instance), cancellationToken).ConfigureAwait(false);
            }
            catch (NotSupportedException)
            {
                // The provider has no listing: its presets are its models.
                listed = null;
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                if (presets.Count == 0)
                {
                    return Error.DependencyFailed(ModelsErrorCodes.ProviderUnavailable, $"{plugin.Descriptor.DisplayName} could not be asked for its models. Check the connection of the instance.");
                }

                listed = null;
            }

            _listings[key] = (now + CacheDuration, listed);
        }

        return Result.Success(ModelCatalogMerger.Merge(listed, presets, instance.Models));
    }

    /// <summary>Forgets what was listed for an instance, as when it is deleted.</summary>
    public void Forget(Guid instance)
    {
        foreach (var key in _listings.Keys.Where(key => key.Instance == instance))
        {
            _listings.TryRemove(key, out _);
        }
    }
}

/// <summary>Checks a connection with the provider's own minimal call, within seven seconds (FR-MOD-005).</summary>
internal sealed class ConnectionChecker(TimeProvider timeProvider)
{
    /// <summary>How long a check may take.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(7);

    /// <summary>Checks, and never lets the credential into the message.</summary>
    public async Task<ConnectionCheckResponse> CheckAsync(IModelProviderPlugin plugin, PluginInstance instance, string? credential, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        using var timeout = new CancellationTokenSource(Timeout, timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        var started = timeProvider.GetTimestamp();
        try
        {
            var check = await plugin.CheckConnectionAsync(instance, linked.Token).WaitAsync(Timeout, timeProvider, cancellationToken).ConfigureAwait(false);
            var latency = check.Latency ?? timeProvider.GetElapsedTime(started);
            return new ConnectionCheckResponse(check.Succeeded, check.Message is null ? null : Redact(check.Message, credential), latency.TotalMilliseconds);
        }
        catch (Exception exception) when (exception is TimeoutException || (exception is OperationCanceledException && timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested))
        {
            return new ConnectionCheckResponse(false, $"{plugin.Descriptor.DisplayName} did not answer within {Timeout.TotalSeconds:0} seconds.", null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new ConnectionCheckResponse(false, $"{plugin.Descriptor.DisplayName} could not be reached: {Redact(exception.Message, credential)}", null);
        }
    }

    /// <summary>A message with every occurrence of the credential masked.</summary>
    public static string Redact(string message, string? credential) =>
        string.IsNullOrEmpty(credential) ? message : message.Replace(credential, "••••", StringComparison.Ordinal);
}

/// <summary>What a plugin is given of an instance: its endpoint, settings and the reference to its credential.</summary>
internal static class PluginInstances
{
    public static PluginInstance Of(ProviderInstance instance) => new()
    {
        Id = instance.Id.ToString(),
        ProviderId = instance.ProviderId,
        Endpoint = instance.BaseUrl,
        Region = instance.Region,
        Settings = instance.SettingValues,
        Credential = instance.SecretRef is { } reference ? new SecretRef(reference) : null,
    };

    public static ProviderInstanceResponse ToResponse(ProviderInstance instance) =>
        new(instance.Id, instance.ProviderId, instance.Name, instance.BaseUrl, instance.Region, instance.SettingValues, instance.CredentialHint, instance.CredentialVersion, instance.CreatedAt, instance.UpdatedAt);

    public static InstanceModelResponse ToResponse(ProviderInstance instance, EffectiveModel model) =>
        new(
            new ModelRef(model.Descriptor.Name, instance.Name, instance.ProviderId).ToString(),
            model.Descriptor.Name,
            model.Descriptor.Capabilities.ToNames(),
            model.Descriptor.ContextWindow,
            model.Descriptor.MaxOutputTokens,
            model.Descriptor.EmbeddingDimensions,
            model.Descriptor.SelectableDimensions,
            model.Descriptor.TokenizerId,
            model.Enabled,
            model.Source switch
            {
                ModelSource.Preset => "preset",
                ModelSource.Manual => "manual",
                _ => "discovered",
            },
            model.Stale);
}
