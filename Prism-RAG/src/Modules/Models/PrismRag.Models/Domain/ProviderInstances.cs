using System.Globalization;
using System.Text.Json;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Models;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Models.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Models.Domain;

/// <summary>
/// A configured account of a provider in a workspace (FR-MOD-003): its endpoint, region and settings, a reference to
/// its credential in the secret store, and the workspace's own entries for its models: overrides of discovered
/// models and models added by hand.
/// </summary>
internal sealed class ProviderInstance : IWorkspaceOwned, IHasDomainEvents
{
    /// <summary>The longest name an instance may have.</summary>
    public const int MaximumNameLength = 100;

    private readonly List<InstanceModel> _models = [];
    private readonly List<IDomainEvent> _events = [];

    private ProviderInstance()
    {
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public string ProviderId { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    public Uri? BaseUrl { get; private set; }

    public string? Region { get; private set; }

    /// <summary>The settings that are not secret, as JSON text of an object of strings.</summary>
    public string Settings { get; private set; } = "{}";

    /// <summary>The reference to the credential in the secret store, or null when there is none.</summary>
    public string? SecretRef { get; private set; }

    /// <summary>The masked end of the credential, kept so that a listing never needs to reveal it.</summary>
    public string? CredentialHint { get; private set; }

    /// <summary>Raised whenever the credential, the endpoint, the region or the settings change, so that cached clients are made again.</summary>
    public int CredentialVersion { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<IDomainEvent> DomainEvents => _events;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>The workspace's entries for the instance's models.</summary>
    public IReadOnlyList<InstanceModel> Models => _models;

    public IReadOnlyDictionary<string, string> SettingValues => JsonSerializer.Deserialize<Dictionary<string, string>>(Settings) ?? [];

    /// <summary>A new instance, with settings that have been checked against the provider's schema.</summary>
    public static Result<ProviderInstance> Create(Guid id, WorkspaceId workspace, ModelProviderDescriptor provider, string name, Uri? baseUrl, string? region, IReadOnlyDictionary<string, string>? settings, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var failures = new List<KeyValuePair<string, string>>();
        var trimmed = CheckName(name, failures);
        CheckRegion(provider, region, failures);
        CheckBaseUrl(baseUrl, failures);
        failures.AddRange(SettingsSchema.Check(provider.SettingsSchema, settings ?? new Dictionary<string, string>()));
        if (failures.Count > 0)
        {
            return new ValidationError(failures, ModelsErrorCodes.Invalid);
        }

        return new ProviderInstance
        {
            Id = id,
            WorkspaceId = workspace,
            ProviderId = provider.Id,
            Name = trimmed,
            BaseUrl = baseUrl,
            Region = region,
            Settings = JsonSerializer.Serialize(settings ?? new Dictionary<string, string>()),
            CredentialVersion = 1,
            CreatedAt = StoredTime.Of(now),
            UpdatedAt = StoredTime.Of(now),
        };
    }

    /// <summary>Changes what is given. A new endpoint, region, settings or credential raises the credential version.</summary>
    public Result Update(ModelProviderDescriptor provider, string? name, Uri? baseUrl, string? region, IReadOnlyDictionary<string, string>? settings, bool credentialChanged, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var failures = new List<KeyValuePair<string, string>>();
        var newName = name is null ? Name : CheckName(name, failures);
        if (region is not null)
        {
            CheckRegion(provider, region, failures);
        }

        if (baseUrl is not null)
        {
            CheckBaseUrl(baseUrl, failures);
        }

        if (settings is not null)
        {
            failures.AddRange(SettingsSchema.Check(provider.SettingsSchema, settings));
        }

        if (failures.Count > 0)
        {
            return new ValidationError(failures, ModelsErrorCodes.Invalid);
        }

        var endpointChanged = (baseUrl is not null && baseUrl != BaseUrl) || (region is not null && region != Region);
        var newSettings = settings is null ? Settings : JsonSerializer.Serialize(settings);
        var settingsChanged = newSettings != Settings;
        Name = newName;
        BaseUrl = baseUrl ?? BaseUrl;
        Region = region ?? Region;
        Settings = newSettings;
        UpdatedAt = StoredTime.Of(now);

        // A client is made from the endpoint, the region, the settings and the credential: a change to any of them
        // makes the clients made before it out of date.
        if (endpointChanged || settingsChanged || credentialChanged)
        {
            CredentialVersion++;
            _events.Add(new InstanceClientsChanged(Id, WorkspaceId, ProviderId, Name, CredentialVersion, Deleted: false, UpdatedAt));
        }

        return Result.Success();
    }

    /// <summary>Records that the instance is being deleted, so that what was made from it is freed.</summary>
    public void Delete(DateTimeOffset now) =>
        _events.Add(new InstanceClientsChanged(Id, WorkspaceId, ProviderId, Name, CredentialVersion, Deleted: true, StoredTime.Of(now)));

    /// <inheritdoc />
    public IReadOnlyList<IDomainEvent> TakeDomainEvents()
    {
        IDomainEvent[] events = [.. _events];
        _events.Clear();
        return events;
    }

    /// <summary>Keeps the reference to a newly stored credential and its masked end.</summary>
    public void UseCredential(string secretRef, string credential)
    {
        ArgumentException.ThrowIfNullOrEmpty(secretRef);
        SecretRef = secretRef;
        CredentialHint = Mask(credential);
    }

    /// <summary>Enables or disables a model; the entry is made when the workspace had none for it.</summary>
    public void SetModelEnabled(string model, bool enabled, DateTimeOffset now)
    {
        var entry = _models.FirstOrDefault(existing => existing.ModelName == model);
        if (entry is null)
        {
            entry = InstanceModel.Override(Id, WorkspaceId, model);
            _models.Add(entry);
        }

        entry.Enabled = enabled;
        UpdatedAt = StoredTime.Of(now);
    }

    /// <summary>Adds a model by hand, such as one a local server hosts; it needs a capability and a context window.</summary>
    public Result<InstanceModel> AddManualModel(string name, ModelCapabilities capabilities, int contextWindow, int? maxOutputTokens, int? embeddingDimensions, DateTimeOffset now)
    {
        var failures = new List<KeyValuePair<string, string>>();
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > InstanceModel.MaximumNameLength)
        {
            failures.Add(new("name", $"Enter the model's name, 1 to {InstanceModel.MaximumNameLength} characters."));
        }

        if (capabilities == ModelCapabilities.None)
        {
            failures.Add(new("capabilities", "Choose what the model can do."));
        }

        if (contextWindow <= 0)
        {
            failures.Add(new("contextWindow", "Enter the most tokens the model reads, more than zero."));
        }

        if (maxOutputTokens is <= 0)
        {
            failures.Add(new("maxOutputTokens", "Enter the most tokens the model writes, more than zero, or none."));
        }

        if (capabilities.HasFlag(ModelCapabilities.Embedding) ? embeddingDimensions is null or <= 0 : embeddingDimensions is not null)
        {
            failures.Add(new("embeddingDimensions", "Enter the width of the vectors for an embedding model, and only for one."));
        }

        if (failures.Count > 0)
        {
            return new ValidationError(failures, ModelsErrorCodes.Invalid);
        }

        if (_models.Any(existing => existing.ModelName == trimmed && existing.IsManual))
        {
            return Error.Conflict(ModelsErrorCodes.ModelExists, $"The instance already has a model named {trimmed} that was added by hand.");
        }

        var model = InstanceModel.Manual(Id, WorkspaceId, trimmed, capabilities, contextWindow, maxOutputTokens, embeddingDimensions);
        _models.RemoveAll(existing => existing.ModelName == trimmed);
        _models.Add(model);
        UpdatedAt = StoredTime.Of(now);
        return model;
    }

    /// <summary>Removes a model that was added by hand.</summary>
    public Result RemoveManualModel(string name, DateTimeOffset now)
    {
        var model = _models.FirstOrDefault(existing => existing.ModelName == name && existing.IsManual);
        if (model is null)
        {
            return Error.NotFound(ModelsErrorCodes.ModelNotFound, $"The instance has no model named {name} that was added by hand.");
        }

        _models.Remove(model);
        UpdatedAt = StoredTime.Of(now);
        return Result.Success();
    }

    /// <summary>The masked end of a credential: its last four characters behind dots, or dots alone when it is short.</summary>
    public static string Mask(string credential)
    {
        ArgumentNullException.ThrowIfNull(credential);
        return credential.Length >= 12 ? $"••••{credential[^4..]}" : "••••";
    }

    private static string CheckName(string name, List<KeyValuePair<string, string>> failures)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > MaximumNameLength || trimmed.Contains('@', StringComparison.Ordinal))
        {
            failures.Add(new("name", $"Enter a name of 1 to {MaximumNameLength} characters, without @."));
        }

        return trimmed;
    }

    private static void CheckRegion(ModelProviderDescriptor provider, string? region, List<KeyValuePair<string, string>> failures)
    {
        if (region is not null && (provider.Regions.Count == 0 || !provider.Regions.Contains(region, StringComparer.Ordinal)))
        {
            failures.Add(new("region", provider.Regions.Count == 0 ? $"{provider.DisplayName} has no regions." : $"Choose one of {string.Join(", ", provider.Regions)}."));
        }
    }

    private static void CheckBaseUrl(Uri? baseUrl, List<KeyValuePair<string, string>> failures)
    {
        if (baseUrl is not null && (!baseUrl.IsAbsoluteUri || (baseUrl.Scheme != Uri.UriSchemeHttps && baseUrl.Scheme != Uri.UriSchemeHttp)))
        {
            failures.Add(new("baseUrl", "Enter an absolute http or https address."));
        }
    }
}

/// <summary>
/// The workspace's entry for one model of an instance: an override of a model the provider lists (its enabled flag,
/// and any metadata the provider gets wrong), or a model added by hand.
/// </summary>
internal sealed class InstanceModel : IWorkspaceOwned
{
    /// <summary>The longest model name.</summary>
    public const int MaximumNameLength = 200;

    private InstanceModel()
    {
    }

    public Guid Id { get; private set; }

    public Guid InstanceId { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public string ModelName { get; private set; } = string.Empty;

    /// <summary>The capabilities, for a manual model, or the ones that replace the provider's; null keeps the provider's.</summary>
    public ModelCapabilities? Capabilities { get; set; }

    public int? ContextWindow { get; set; }

    public int? MaxOutputTokens { get; set; }

    public int? Dimensions { get; set; }

    public string? TokenizerId { get; set; }

    public bool Enabled { get; set; } = true;

    public bool IsManual { get; private set; }

    public static InstanceModel Override(Guid instance, WorkspaceId workspace, string model) =>
        new() { Id = IdFactory.System.NewGuid(), InstanceId = instance, WorkspaceId = workspace, ModelName = model };

    public static InstanceModel Manual(Guid instance, WorkspaceId workspace, string model, ModelCapabilities capabilities, int contextWindow, int? maxOutputTokens, int? dimensions) =>
        new()
        {
            Id = IdFactory.System.NewGuid(),
            InstanceId = instance,
            WorkspaceId = workspace,
            ModelName = model,
            Capabilities = capabilities,
            ContextWindow = contextWindow,
            MaxOutputTokens = maxOutputTokens,
            Dimensions = dimensions,
            IsManual = true,
        };
}

/// <summary>An instance changed what its clients are made from, or is being deleted; the module maps it to <see cref="ProviderInstanceChanged"/>.</summary>
internal sealed record InstanceClientsChanged(Guid Instance, WorkspaceId Workspace, string Provider, string Name, int CredentialVersion, bool Deleted, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>The default model of a workspace for one capability (FR-MOD-009).</summary>
internal sealed class DefaultModel : IWorkspaceOwned
{
    private DefaultModel()
    {
    }

    public DefaultModel(WorkspaceId workspace, string capability, ModelRef model, DateTimeOffset now)
    {
        WorkspaceId = workspace;
        Capability = capability;
        Point(model, now);
    }

    public WorkspaceId WorkspaceId { get; private set; }

    /// <summary>The capability's name, such as <c>chat</c>.</summary>
    public string Capability { get; private set; } = string.Empty;

    public string Model { get; private set; } = string.Empty;

    public string Instance { get; private set; } = string.Empty;

    public string Provider { get; private set; } = string.Empty;

    public DateTimeOffset UpdatedAt { get; private set; }

    public ModelRef Reference => new(Model, Instance, Provider);

    public void Point(ModelRef model, DateTimeOffset now)
    {
        Model = model.Model;
        Instance = model.Instance;
        Provider = model.Provider;
        UpdatedAt = StoredTime.Of(now);
    }
}

/// <summary>A time as PostgreSQL keeps it: to the microsecond, so that what a change returns equals what is read back later.</summary>
internal static class StoredTime
{
    public static DateTimeOffset Of(DateTimeOffset time) => new(time.Ticks - (time.Ticks % 10), time.Offset);
}

/// <summary>The capabilities a workspace has a default model for, and what a model needs to be one (FR-MOD-009).</summary>
internal static class DefaultCapabilities
{
    /// <summary>Each capability's name and the capabilities its model must have.</summary>
    public static IReadOnlyList<(string Name, ModelCapabilities Required)> All { get; } =
    [
        ("chat", ModelCapabilities.Chat),
        ("embedding", ModelCapabilities.Embedding),
        ("rerank", ModelCapabilities.Rerank),
        ("vision", ModelCapabilities.Chat | ModelCapabilities.Vision),
        ("speech-to-text", ModelCapabilities.SpeechToText),
        ("text-to-speech", ModelCapabilities.TextToSpeech),
        ("document-ocr", ModelCapabilities.DocumentOcr),
    ];

    /// <summary>What a default for the named capability needs, or none when it has no default.</summary>
    public static ModelCapabilities? Required(string capability) =>
        All.FirstOrDefault(entry => entry.Name == capability) is { Name: not null } found ? found.Required : null;

    /// <summary>The name of the default a capability is the default for, such as <c>chat</c> for <see cref="ModelCapabilities.Chat"/>.</summary>
    public static string? NameOf(ModelCapabilities capability) =>
        All.FirstOrDefault(entry => entry.Required == capability || (capability == ModelCapabilities.Vision && entry.Name == "vision")).Name;

    /// <summary>Whether a model may be the default for a capability: it must be enabled and able.</summary>
    public static Result CanBeDefault(string capability, EffectiveModel? model)
    {
        if (Required(capability) is not { } required)
        {
            return Error.Validation(ModelsErrorCodes.ReferenceInvalid, $"{capability} has no default model. The capabilities with a default are: {string.Join(", ", All.Select(entry => entry.Name))}.");
        }

        if (model is null)
        {
            return Error.NotFound(ModelsErrorCodes.ModelNotFound, "The instance offers no model of that name.");
        }

        return !model.Enabled
            ? Error.Unprocessable(ModelsErrorCodes.ModelDisabled, $"{model.Descriptor.Name} is disabled; enable it before making it a default.")
            : !model.Descriptor.Capabilities.Supports(required)
                ? Error.Unprocessable(ModelsErrorCodes.CapabilityMissing, $"{model.Descriptor.Name} cannot do {capability}.")
                : Result.Success();
    }
}

/// <summary>Where a model of the merged catalogue comes from.</summary>
internal enum ModelSource
{
    /// <summary>The provider listed it.</summary>
    Discovered,

    /// <summary>The provider's plugin ships it in its catalogue of known models.</summary>
    Preset,

    /// <summary>The workspace added it by hand.</summary>
    Manual,
}

/// <summary>A model as the workspace sees it: what it is, whether it may be chosen, and where it comes from.</summary>
/// <param name="Descriptor">What the model is and can do.</param>
/// <param name="Enabled">Whether it may be chosen.</param>
/// <param name="Source">Where it comes from.</param>
/// <param name="Stale">True when the provider no longer lists it, but the workspace keeps an entry for it.</param>
internal sealed record EffectiveModel(ModelDescriptor Descriptor, bool Enabled, ModelSource Source, bool Stale);

/// <summary>
/// Merges what the provider lists, what its plugin knows and the workspace's own entries into the models of an
/// instance (FR-MOD-006): the listing decides which models exist, the presets fill in what it leaves out, the
/// workspace's overrides win, and its manual models are added.
/// </summary>
internal static class ModelCatalogMerger
{
    /// <summary>Merges the sources. With no listing (null), the presets are the provider's models.</summary>
    public static IReadOnlyList<EffectiveModel> Merge(IReadOnlyList<ModelDescriptor>? discovered, IReadOnlyList<ModelDescriptor> presets, IReadOnlyList<InstanceModel> entries)
    {
        ArgumentNullException.ThrowIfNull(presets);
        ArgumentNullException.ThrowIfNull(entries);
        var presetByName = presets.GroupBy(preset => preset.Name, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var merged = new Dictionary<string, (ModelDescriptor Descriptor, ModelSource Source)>(StringComparer.Ordinal);
        if (discovered is null)
        {
            foreach (var preset in presetByName.Values)
            {
                merged[preset.Name] = (preset, ModelSource.Preset);
            }
        }
        else
        {
            foreach (var model in discovered)
            {
                merged[model.Name] = (presetByName.TryGetValue(model.Name, out var preset) ? Fill(model, preset) : model, ModelSource.Discovered);
            }

            // A preset the listing does not show is still offered: a provider's listing can leave models out.
            foreach (var preset in presetByName.Values.Where(preset => !merged.ContainsKey(preset.Name)))
            {
                merged[preset.Name] = (preset, ModelSource.Preset);
            }
        }

        var result = new List<EffectiveModel>();
        foreach (var (name, (descriptor, source)) in merged)
        {
            var entry = entries.FirstOrDefault(candidate => candidate.ModelName == name && !candidate.IsManual);
            result.Add(new EffectiveModel(entry is null ? descriptor : Apply(descriptor, entry), entry?.Enabled ?? true, source, Stale: false));
        }

        foreach (var entry in entries.Where(candidate => candidate.IsManual))
        {
            result.RemoveAll(model => model.Descriptor.Name == entry.ModelName);
            result.Add(new EffectiveModel(Apply(new ModelDescriptor(entry.ModelName, ModelCapabilities.None), entry), entry.Enabled, ModelSource.Manual, Stale: false));
        }

        // An override of a model the provider no longer lists is kept, flagged, so that nothing the workspace set is lost.
        foreach (var entry in entries.Where(candidate => !candidate.IsManual && !merged.ContainsKey(candidate.ModelName)))
        {
            result.Add(new EffectiveModel(Apply(new ModelDescriptor(entry.ModelName, ModelCapabilities.None), entry), entry.Enabled, ModelSource.Discovered, Stale: true));
        }

        return [.. result.OrderBy(model => model.Descriptor.Name, StringComparer.Ordinal)];
    }

    private static ModelDescriptor Fill(ModelDescriptor listed, ModelDescriptor preset) => listed with
    {
        Capabilities = listed.Capabilities == ModelCapabilities.None ? preset.Capabilities : listed.Capabilities,
        ContextWindow = listed.ContextWindow ?? preset.ContextWindow,
        MaxOutputTokens = listed.MaxOutputTokens ?? preset.MaxOutputTokens,
        EmbeddingDimensions = listed.EmbeddingDimensions ?? preset.EmbeddingDimensions,
        SelectableDimensions = listed.SelectableDimensions ?? preset.SelectableDimensions,
        TokenizerId = listed.TokenizerId ?? preset.TokenizerId,
    };

    private static ModelDescriptor Apply(ModelDescriptor model, InstanceModel entry) => model with
    {
        Capabilities = entry.Capabilities ?? model.Capabilities,
        ContextWindow = entry.ContextWindow ?? model.ContextWindow,
        MaxOutputTokens = entry.MaxOutputTokens ?? model.MaxOutputTokens,
        EmbeddingDimensions = entry.Dimensions ?? model.EmbeddingDimensions,
        TokenizerId = entry.TokenizerId ?? model.TokenizerId,
    };
}

/// <summary>
/// Checks an instance's settings against its provider's schema: an object of flat properties, each a string, a
/// number, an integer or a boolean, perhaps one of an enumeration, some of them required. Settings arrive as text, as
/// the form sends them; a property the schema does not name is refused.
/// </summary>
internal static class SettingsSchema
{
    /// <summary>The settings' faults, by field: <c>settings.&lt;name&gt;</c>. None when they meet the schema.</summary>
    public static IEnumerable<KeyValuePair<string, string>> Check(JsonSchemaDocument schema, IReadOnlyDictionary<string, string> settings)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(settings);
        var root = schema.Root;
        var properties = root.TryGetProperty("properties", out var declared) && declared.ValueKind == JsonValueKind.Object ? declared : default;
        if (root.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.Array)
        {
            foreach (var name in required.EnumerateArray().Select(item => item.GetString()).OfType<string>())
            {
                if (!settings.TryGetValue(name, out var value) || string.IsNullOrWhiteSpace(value))
                {
                    yield return new($"settings.{name}", $"{Title(properties, name)} is required.");
                }
            }
        }

        foreach (var (name, value) in settings)
        {
            if (properties.ValueKind != JsonValueKind.Object || !properties.TryGetProperty(name, out var property))
            {
                yield return new($"settings.{name}", $"The provider has no setting named {name}.");
                continue;
            }

            if (Fault(property, value) is { } fault)
            {
                yield return new($"settings.{name}", $"{Title(properties, name)} {fault}");
            }
        }
    }

    private static string? Fault(JsonElement property, string value)
    {
        if (property.TryGetProperty("enum", out var options) && options.ValueKind == JsonValueKind.Array
            && !options.EnumerateArray().Any(option => option.ToString() == value))
        {
            return $"must be one of {string.Join(", ", options.EnumerateArray().Select(option => option.ToString()))}.";
        }

        var type = property.TryGetProperty("type", out var declared) && declared.ValueKind == JsonValueKind.String ? declared.GetString() : "string";
        return type switch
        {
            "integer" when !long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) => "must be a whole number.",
            "number" when !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _) => "must be a number.",
            "boolean" when value is not ("true" or "false") => "must be true or false.",
            _ => null,
        };
    }

    private static string Title(JsonElement properties, string name) =>
        properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty(name, out var property) && property.TryGetProperty("title", out var title) && title.GetString() is { Length: > 0 } text
            ? text
            : name;
}
