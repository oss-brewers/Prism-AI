using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Sandbox;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Platform.Contracts;

namespace PrismRag.Infrastructure.Sandbox;

/// <summary>
/// The runtime settings of the code sandbox (FR-ADM-004): which provider runs code, and its settings. An empty provider
/// falls back to the deployment's <c>Prism:Rag:Plugins:Sandbox:Provider</c>.
/// </summary>
public static class SandboxSettings
{
    /// <summary>The key of the selected provider, <c>none</c>, or empty for the deployment's configuration.</summary>
    public static readonly SettingKey<string> Provider = new(
        "sandbox.provider",
        string.Empty,
        SettingScope.Platform,
        "The code sandbox's provider: the key a sandbox plugin registers, none, or empty for the deployment's configuration.",
        value => value.Length <= 100 ? null : "A provider key is at most 100 characters.");

    /// <summary>The provider's settings as a JSON object; a secret is <c>{"$secret": "&lt;reference&gt;"}</c>.</summary>
    public static readonly SettingKey<string> Settings = new(
        "sandbox.settings",
        "{}",
        SettingScope.Platform,
        "The code sandbox provider's settings, as a JSON object; a secret is kept in the secret store and named here by its reference.",
        value => IsObject(value) ? null : "The settings are a JSON object.");

    /// <summary>The property that marks a secret in the stored settings.</summary>
    public const string SecretProperty = "$secret";

    private static bool IsObject(string value)
    {
        try
        {
            return JsonNode.Parse(value) is JsonObject;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

/// <summary>
/// The operator's sandbox (<see cref="ISandboxAccess"/>): the provider the runtime setting or the deployment's
/// configuration selects, with the saved settings, secrets revealed, applied to every request.
/// </summary>
/// <param name="services">The host's services, which hold the sandbox providers by key.</param>
/// <param name="registry">The loaded plugins.</param>
/// <param name="selection">The deployment's port selection.</param>
public sealed class SandboxAccess(IServiceProvider services, PluginRegistry registry, PortSelectionOptions selection) : ISandboxAccess
{
    /// <summary>The registered sandbox providers by key.</summary>
    public IReadOnlyList<PortRegistration> Providers =>
        [.. registry.Registrations.Where(registration => registration.Port == PortId.Sandbox && registration.Key is not null).OrderBy(registration => registration.Key, StringComparer.Ordinal)];

    /// <inheritdoc />
    public async Task<ICodeSandbox?> GetAsync(CancellationToken cancellationToken)
    {
        var (provider, settings) = await SelectionAsync(cancellationToken).ConfigureAwait(false);
        return provider is null || Provider(provider) is not { } sandbox
            ? null
            : Configure(sandbox, await RevealAsync(settings, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>The selected provider's key, or null for none, and its saved settings.</summary>
    public async Task<(string? Provider, JsonObject Settings)> SelectionAsync(CancellationToken cancellationToken)
    {
        var store = services.GetService<ISettings>();
        var saved = store is null ? string.Empty : await store.GetAsync(SandboxSettings.Provider, null, cancellationToken).ConfigureAwait(false);
        var provider = string.IsNullOrWhiteSpace(saved) ? selection.ProviderFor(PortId.Sandbox) : saved.Trim();
        var text = store is null ? "{}" : await store.GetAsync(SandboxSettings.Settings, null, cancellationToken).ConfigureAwait(false);
        var settings = JsonNode.Parse(text) as JsonObject ?? [];
        return (string.Equals(provider, PortSelectionOptions.None, StringComparison.OrdinalIgnoreCase) ? null : provider, settings);
    }

    /// <summary>The provider registered under a key, or null.</summary>
    public ICodeSandbox? Provider(string key) =>
        registry.FindProvider(PortId.Sandbox, key) is null ? null : services.GetKeyedService<ICodeSandbox>(key);

    /// <summary>Stored settings as a request carries them: each value as text, each secret revealed.</summary>
    public async Task<IReadOnlyDictionary<string, string>> RevealAsync(JsonObject settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in settings)
        {
            if (value is JsonObject secret && secret[SandboxSettings.SecretProperty]?.GetValue<string>() is { } reference)
            {
                values[name] = await services.GetRequiredService<ISecretStore>().RevealAsync(new SecretRef(reference), cancellationToken).ConfigureAwait(false);
            }
            else if (value is not null)
            {
                values[name] = value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : value.ToJsonString();
            }
        }

        return values;
    }

    /// <summary>A provider that applies the settings to each request; the request's own settings win.</summary>
    public static ICodeSandbox Configure(ICodeSandbox sandbox, IReadOnlyDictionary<string, string> settings) => new Configured(sandbox, settings);

    private sealed class Configured(ICodeSandbox inner, IReadOnlyDictionary<string, string> settings) : ICodeSandbox
    {
        public SandboxDescriptor Descriptor => inner.Descriptor;

        public Task<SandboxResult> ExecuteAsync(SandboxRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            var merged = new Dictionary<string, string>(settings, StringComparer.Ordinal);
            foreach (var (name, value) in request.Settings)
            {
                merged[name] = value;
            }

            return inner.ExecuteAsync(request with { Settings = merged }, cancellationToken);
        }

        public Task<HealthReport> CheckHealthAsync(CancellationToken cancellationToken) => inner.CheckHealthAsync(cancellationToken);
    }
}

/// <summary>The registration of the operator's sandbox.</summary>
public static class SandboxServiceCollectionExtensions
{
    /// <summary>Adds <see cref="ISandboxAccess"/> and its runtime settings.</summary>
    public static IServiceCollection AddSandboxAccess(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSetting(SandboxSettings.Provider);
        services.AddSetting(SandboxSettings.Settings);
        services.TryAddSingleton<SandboxAccess>();
        services.TryAddSingleton<ISandboxAccess>(provider => provider.GetRequiredService<SandboxAccess>());
        return services;
    }
}
