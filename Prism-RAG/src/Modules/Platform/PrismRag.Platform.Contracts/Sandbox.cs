using System.Text.Json;

namespace PrismRag.Platform.Contracts;

/// <summary>A sandbox provider an administrator can select (FR-ADM-004).</summary>
/// <param name="Key">The key that selects it.</param>
/// <param name="PluginId">The plugin that provides it.</param>
/// <param name="DisplayName">Its name.</param>
/// <param name="Languages">The languages it runs.</param>
/// <param name="Capabilities">What it lets code do: <c>fileInput</c>, <c>fileOutput</c>, <c>networkAccess</c>, <c>packageInstall</c>.</param>
/// <param name="Schema">Its settings, as a JSON Schema; a <c>writeOnly</c> property is a secret.</param>
/// <param name="Selected">Whether it is the one that runs code now.</param>
public sealed record SandboxProviderResponse(string Key, string PluginId, string DisplayName, IReadOnlyList<string> Languages, IReadOnlyList<string> Capabilities, JsonElement Schema, bool Selected);

/// <summary>The sandbox that runs code, and its settings.</summary>
/// <param name="Provider">The selected provider's key, or null when code cannot run.</param>
/// <param name="Source">Where the selection comes from: <c>settings</c> (an administrator's), <c>configuration</c> (the deployment's) or <c>none</c>.</param>
/// <param name="Settings">The saved settings; a secret's value is <see cref="SandboxConfiguration.SecretMask"/>.</param>
public sealed record SandboxConfigurationResponse(string? Provider, string Source, JsonElement Settings);

/// <summary>A new selection: a provider's key, or <c>none</c>, or empty for the deployment's configuration, and its settings.</summary>
/// <param name="Provider">The provider's key.</param>
public sealed record SaveSandboxConfigurationRequest(string Provider)
{
    /// <summary>The settings as a JSON object; a secret given as <see cref="SandboxConfiguration.SecretMask"/> keeps its saved value.</summary>
    public JsonElement? Settings { get; init; }
}

/// <summary>What to test: the saved selection when nothing is given, or a provider and settings not saved yet.</summary>
public sealed record TestSandboxRequest
{
    /// <summary>A provider to test instead of the saved one.</summary>
    public string? Provider { get; init; }

    /// <summary>Its settings; a secret given as <see cref="SandboxConfiguration.SecretMask"/> takes its saved value.</summary>
    public JsonElement? Settings { get; init; }

    /// <summary>The language of the trivial script, or null for the provider's first.</summary>
    public string? Language { get; init; }
}

/// <summary>The result of running a trivial script in a sandbox.</summary>
/// <param name="Succeeded">Whether it ran and printed what it should.</param>
/// <param name="Provider">The provider tested.</param>
/// <param name="Language">The script's language.</param>
/// <param name="Output">What it printed.</param>
/// <param name="Error">Why it did not succeed, or null.</param>
/// <param name="DurationMs">How long it took, in milliseconds.</param>
public sealed record SandboxTestResponse(bool Succeeded, string Provider, string Language, string Output, string? Error, double DurationMs);

/// <summary>The sandbox configuration's constants.</summary>
public static class SandboxConfiguration
{
    /// <summary>The value a secret setting is shown as.</summary>
    public const string SecretMask = "********";
}

/// <summary>The stable codes of the sandbox configuration's errors.</summary>
public static class SandboxErrorCodes
{
    /// <summary>No sandbox provider has this key.</summary>
    public const string UnknownProvider = "sandbox.unknown_provider";

    /// <summary>The settings do not obey the provider's schema.</summary>
    public const string Invalid = "sandbox.invalid";

    /// <summary>No sandbox is selected.</summary>
    public const string NotConfigured = "sandbox.not_configured";
}
