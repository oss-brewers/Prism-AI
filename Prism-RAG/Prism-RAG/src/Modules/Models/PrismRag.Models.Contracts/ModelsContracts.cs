using System.Text.Json;

namespace PrismRag.Models.Contracts;

/// <summary>The stable codes of the Models module's errors (design document 07, section 2).</summary>
public static class ModelsErrorCodes
{
    /// <summary>No installed plugin provides models under this id.</summary>
    public const string ProviderUnknown = "model.provider_unknown";

    /// <summary>There is no provider instance with this id, or of this name, in the workspace.</summary>
    public const string InstanceNotFound = "model.instance_not_found";

    /// <summary>The workspace already has an instance of this provider with this name.</summary>
    public const string InstanceNameTaken = "model.instance_name_taken";

    /// <summary>The settings do not meet the provider's schema, or another field is wrong.</summary>
    public const string Invalid = "model.invalid";

    /// <summary>The instance offers no model of this name.</summary>
    public const string ModelNotFound = "model.not_found";

    /// <summary>A manual model of this name already exists on the instance.</summary>
    public const string ModelExists = "model.exists";

    /// <summary>The model is disabled in the workspace (FR-MOD-008).</summary>
    public const string ModelDisabled = "model.disabled";

    /// <summary>The model cannot do what it is chosen for.</summary>
    public const string CapabilityMissing = "model.capability_missing";

    /// <summary>No model is named, and the workspace has no default for the capability.</summary>
    public const string NotConfigured = "model.not_configured";

    /// <summary>The text is not a model reference, or the capability is not one that has a default.</summary>
    public const string ReferenceInvalid = "model.reference_invalid";

    /// <summary>The provider could not be reached or asked for its models, or is failing for now.</summary>
    public const string ProviderUnavailable = "model.unavailable";

    /// <summary>The provider, or its instance's budget, is limiting calls; try again after the delay given.</summary>
    public const string RateLimited = "model.rate_limited";

    /// <summary>The provider did not answer in time.</summary>
    public const string Timeout = "model.timeout";

    /// <summary>The provider refused the instance's credentials.</summary>
    public const string AuthFailed = "model.auth_failed";

    /// <summary>The provider refused the request as it was made.</summary>
    public const string BadRequest = "model.bad_request";

    /// <summary>There is no model group with this id, or of this name, in the workspace (FR-MOD-013).</summary>
    public const string GroupNotFound = "model.group_not_found";

    /// <summary>The workspace already has a model group with this name.</summary>
    public const string GroupNameTaken = "model.group_name_taken";
}

/// <summary>A provider of the catalogue, from an installed model-provider plugin (FR-MOD-001).</summary>
/// <param name="Id">The provider's id, such as <c>openai</c>.</param>
/// <param name="DisplayName">The name shown to administrators.</param>
/// <param name="Capabilities">What its models can do, such as <c>chat</c> and <c>embedding</c>.</param>
/// <param name="SettingsSchema">The JSON Schema of an instance's settings, from which the web client renders the form.</param>
/// <param name="Regions">The regions an instance can be placed in, when the provider has regions.</param>
public sealed record ModelProviderResponse(string Id, string DisplayName, IReadOnlyList<string> Capabilities, JsonElement SettingsSchema, IReadOnlyList<string> Regions);

/// <summary>A configured account of a provider in the workspace (FR-MOD-003). Its credential is never returned, only a masked suffix.</summary>
/// <param name="Id">The instance's id.</param>
/// <param name="ProviderId">The provider it is an instance of.</param>
/// <param name="Name">Its name, unique in the workspace for the provider.</param>
/// <param name="BaseUrl">Its endpoint, when it differs from the provider's default.</param>
/// <param name="Region">Its region, when the provider has regions.</param>
/// <param name="Settings">Its settings that are not secret.</param>
/// <param name="CredentialHint">The masked end of its credential, such as <c>••••3f9a</c>, or null when it has none.</param>
/// <param name="CredentialVersion">Raised whenever the credential or the endpoint changes, so that cached clients are made again.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="UpdatedAt">When it was last changed.</param>
public sealed record ProviderInstanceResponse(
    Guid Id,
    string ProviderId,
    string Name,
    Uri? BaseUrl,
    string? Region,
    IReadOnlyDictionary<string, string> Settings,
    string? CredentialHint,
    int CredentialVersion,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>A new provider instance.</summary>
/// <param name="ProviderId">The provider, such as <c>openai</c>.</param>
/// <param name="Name">Its name, unique in the workspace for the provider.</param>
/// <param name="BaseUrl">Its endpoint, when it differs from the provider's default.</param>
/// <param name="Region">Its region, when the provider has regions.</param>
/// <param name="Settings">Its settings, as the provider's schema describes them.</param>
/// <param name="ApiKey">Its credential, kept encrypted and never returned.</param>
public sealed record CreateProviderInstanceRequest(string ProviderId, string Name, Uri? BaseUrl = null, string? Region = null, IReadOnlyDictionary<string, string>? Settings = null, string? ApiKey = null);

/// <summary>A change to a provider instance; a field left out is kept, and a credential left out keeps the stored one.</summary>
/// <param name="Name">A new name.</param>
/// <param name="BaseUrl">A new endpoint.</param>
/// <param name="Region">A new region.</param>
/// <param name="Settings">New settings, which replace the old ones.</param>
/// <param name="ApiKey">A new credential.</param>
public sealed record UpdateProviderInstanceRequest(string? Name = null, Uri? BaseUrl = null, string? Region = null, IReadOnlyDictionary<string, string>? Settings = null, string? ApiKey = null);

/// <summary>A configuration to check before it is saved (FR-MOD-005).</summary>
/// <param name="ProviderId">The provider.</param>
/// <param name="BaseUrl">The endpoint, when it differs from the provider's default.</param>
/// <param name="Region">The region.</param>
/// <param name="Settings">The settings.</param>
/// <param name="ApiKey">The credential, used for the check only and not kept.</param>
public sealed record CheckConnectionRequest(string ProviderId, Uri? BaseUrl = null, string? Region = null, IReadOnlyDictionary<string, string>? Settings = null, string? ApiKey = null);

/// <summary>Whether the provider could be reached with a configuration.</summary>
/// <param name="Succeeded">True when the provider answered and accepted the credential.</param>
/// <param name="Message">What went wrong, for an administrator; it never holds the credential.</param>
/// <param name="LatencyMilliseconds">How long the provider took to answer.</param>
public sealed record ConnectionCheckResponse(bool Succeeded, string? Message, double? LatencyMilliseconds);

/// <summary>A model of a provider instance, as the merged catalogue has it (FR-MOD-006, 007).</summary>
/// <param name="Reference">The model's reference, <c>model@instance@provider</c>.</param>
/// <param name="Name">The name the provider knows the model by.</param>
/// <param name="Capabilities">What it can do.</param>
/// <param name="ContextWindow">The most tokens it reads.</param>
/// <param name="MaxOutputTokens">The most tokens it writes.</param>
/// <param name="EmbeddingDimensions">The width of its vectors, for an embedding model.</param>
/// <param name="SelectableDimensions">The widths that can be asked for instead.</param>
/// <param name="TokenizerId">The tokenizer that counts its tokens.</param>
/// <param name="Enabled">Whether it may be chosen (FR-MOD-008).</param>
/// <param name="Source">Where it comes from: <c>discovered</c>, <c>preset</c> or <c>manual</c>.</param>
/// <param name="Stale">True when the provider no longer lists it, but the workspace keeps settings for it.</param>
public sealed record InstanceModelResponse(
    string Reference,
    string Name,
    IReadOnlyList<string> Capabilities,
    int? ContextWindow,
    int? MaxOutputTokens,
    int? EmbeddingDimensions,
    IReadOnlyList<int>? SelectableDimensions,
    string? TokenizerId,
    bool Enabled,
    string Source,
    bool Stale);

/// <summary>A model added by hand, such as one a local server hosts (FR-MOD-006).</summary>
/// <param name="Name">The name the server knows it by.</param>
/// <param name="Capabilities">What it can do; at least one.</param>
/// <param name="ContextWindow">The most tokens it reads.</param>
/// <param name="MaxOutputTokens">The most tokens it writes.</param>
/// <param name="EmbeddingDimensions">The width of its vectors, for an embedding model.</param>
public sealed record AddManualModelRequest(string Name, IReadOnlyList<string> Capabilities, int ContextWindow, int? MaxOutputTokens = null, int? EmbeddingDimensions = null);

/// <summary>Enables or disables a model of an instance (FR-MOD-008).</summary>
/// <param name="Enabled">Whether it may be chosen.</param>
public sealed record SetModelEnabledRequest(bool Enabled);

/// <summary>The default model of the workspace for one capability (FR-MOD-009).</summary>
/// <param name="Capability">The capability, such as <c>chat</c> or <c>embedding</c>.</param>
/// <param name="Model">The model's reference, or null when the workspace has no default for it.</param>
public sealed record DefaultModelResponse(string Capability, string? Model);

/// <summary>Sets the default model for a capability.</summary>
/// <param name="Model">The model's reference, <c>model@instance@provider</c>.</param>
public sealed record SetDefaultModelRequest(string Model);

/// <summary>A model that may be chosen in the workspace, for the selectors of the features.</summary>
/// <param name="Reference">The model's reference, <c>model@instance@provider</c>.</param>
/// <param name="Name">The name the provider knows the model by.</param>
/// <param name="InstanceId">The instance it belongs to.</param>
/// <param name="InstanceName">The instance's name.</param>
/// <param name="ProviderId">The provider.</param>
/// <param name="Capabilities">What it can do.</param>
/// <param name="ContextWindow">The most tokens it reads.</param>
/// <param name="EmbeddingDimensions">The width of its vectors, for an embedding model.</param>
public sealed record UsableModelResponse(
    string Reference,
    string Name,
    Guid InstanceId,
    string InstanceName,
    string ProviderId,
    IReadOnlyList<string> Capabilities,
    int? ContextWindow,
    int? EmbeddingDimensions);

/// <summary>
/// The models of the current workspace a caller may name (FR-API-010): enabled, on an instance whose provider is
/// installed. The OpenAI-compatible API lists them; the Models module implements it.
/// </summary>
public interface IModelDirectory
{
    /// <summary>The usable models of the current workspace that can do what is asked (<c>chat</c>, <c>embedding</c>…), or every one when nothing is.</summary>
    Task<IReadOnlyList<UsableModelResponse>> UsableAsync(string? capability, CancellationToken cancellationToken);
}
