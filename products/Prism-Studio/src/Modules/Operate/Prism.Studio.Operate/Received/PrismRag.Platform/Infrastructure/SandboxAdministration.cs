using PrismRag.Abstractions.Operations;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Sandbox;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Infrastructure.Sandbox;
using PrismRag.Platform.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Platform.Infrastructure;

/// <summary>
/// The sandbox configuration of the admin console (FR-ADM-004, FR-TOOL-021): the providers and their settings schemas,
/// the selection and its settings (secrets in the secret store), and a test that runs a trivial script.
/// </summary>
internal sealed class SandboxAdministration(SandboxAccess access, ISettings settings, IServiceProvider services, TimeProvider timeProvider)
{
    // The script each language runs to answer a test; it prints "ok".
    private static readonly Dictionary<string, string> _scripts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["python"] = "print(\"ok\")",
        ["javascript"] = "console.log(\"ok\")",
    };

    public async Task<IReadOnlyList<SandboxProviderResponse>> ProvidersAsync(CancellationToken cancellationToken)
    {
        var (selected, _) = await access.SelectionAsync(cancellationToken).ConfigureAwait(false);
        var list = new List<SandboxProviderResponse>();
        foreach (var registration in access.Providers)
        {
            if (access.Provider(registration.Key!) is { } sandbox)
            {
                var descriptor = sandbox.Descriptor;
                list.Add(new SandboxProviderResponse(registration.Key!, registration.PluginId, descriptor.DisplayName, descriptor.Languages, Capabilities(descriptor.Capabilities), descriptor.SettingsSchema.Root, registration.Key == selected));
            }
        }

        return list;
    }

    public async Task<SandboxConfigurationResponse> GetAsync(CancellationToken cancellationToken)
    {
        var saved = await settings.GetAsync(SandboxSettings.Provider, null, cancellationToken).ConfigureAwait(false);
        var (provider, stored) = await access.SelectionAsync(cancellationToken).ConfigureAwait(false);
        var source = provider is null ? "none" : string.IsNullOrWhiteSpace(saved) ? "configuration" : "settings";
        return new SandboxConfigurationResponse(provider, source, JsonSerializer.SerializeToElement(Masked(stored)));
    }

    public async Task<Result<SandboxConfigurationResponse>> SaveAsync(SaveSandboxConfigurationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var key = request.Provider?.Trim() ?? string.Empty;
        var (_, stored) = await access.SelectionAsync(cancellationToken).ConfigureAwait(false);
        JsonObject next = [];
        if (key.Length > 0 && !string.Equals(key, PortSelectionOptions.None, StringComparison.OrdinalIgnoreCase))
        {
            if (access.Provider(key) is not { } sandbox)
            {
                return UnknownProvider(key);
            }

            var given = Given(request.Settings);
            if (given is null)
            {
                return new ValidationError([new("settings", "The settings are a JSON object.")], SandboxErrorCodes.Invalid);
            }

            var failures = SettingsSchemaCheck.Check(sandbox.Descriptor.SettingsSchema.Root, given);
            if (failures.Count > 0)
            {
                return new ValidationError(failures, SandboxErrorCodes.Invalid);
            }

            next = await StoreAsync(sandbox.Descriptor.SettingsSchema.Root, given, stored, cancellationToken).ConfigureAwait(false);
        }

        var provider = await settings.SetAsync(SandboxSettings.Provider, key, null, cancellationToken).ConfigureAwait(false);
        if (provider.IsFailure)
        {
            return provider.Error;
        }

        var saved = await settings.SetAsync(SandboxSettings.Settings, next.ToJsonString(), null, cancellationToken).ConfigureAwait(false);
        if (saved.IsFailure)
        {
            return saved.Error;
        }

        // The secrets the new settings no longer name are deleted.
        var kept = References(next);
        foreach (var reference in References(stored).Where(reference => !kept.Contains(reference)))
        {
            await services.GetRequiredService<ISecretStore>().DeleteAsync(new SecretRef(reference), cancellationToken).ConfigureAwait(false);
        }

        return await GetAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<SandboxTestResponse>> TestAsync(TestSandboxRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (selected, stored) = await access.SelectionAsync(cancellationToken).ConfigureAwait(false);
        var key = string.IsNullOrWhiteSpace(request.Provider) ? selected : request.Provider.Trim();
        if (key is null)
        {
            return Error.Validation(SandboxErrorCodes.NotConfigured, "No sandbox is selected: choose a provider to test.");
        }

        if (access.Provider(key) is not { } sandbox)
        {
            return UnknownProvider(key);
        }

        IReadOnlyDictionary<string, string> values;
        if (request.Settings is { } unsaved)
        {
            if (Given(unsaved) is not { } given)
            {
                return new ValidationError([new("settings", "The settings are a JSON object.")], SandboxErrorCodes.Invalid);
            }

            // A masked secret is the saved one; the settings are not stored.
            foreach (var (name, value) in given.ToList())
            {
                if (value?.GetValueKind() == JsonValueKind.String && value.GetValue<string>() == SandboxConfiguration.SecretMask)
                {
                    given[name] = key == selected ? stored[name]?.DeepClone() : null;
                }
            }

            values = await access.RevealAsync(given, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            values = key == selected ? await access.RevealAsync(stored, cancellationToken).ConfigureAwait(false) : new Dictionary<string, string>();
        }

        var language = request.Language ?? (sandbox.Descriptor.Languages.Count > 0 ? sandbox.Descriptor.Languages[0] : "python");
        var script = _scripts.GetValueOrDefault(language, "print ok");
        var clock = Stopwatch.StartNew();
        try
        {
            var result = await SandboxAccess.Configure(sandbox, values)
                .ExecuteAsync(new SandboxRequest(language, script) { Timeout = TimeSpan.FromSeconds(30) }, cancellationToken).ConfigureAwait(false);
            var succeeded = result.Succeeded && result.StandardOutput.Contains("ok", StringComparison.Ordinal);
            var error = succeeded ? null : result.TimedOut ? "The script did not finish in 30 seconds." : $"The script exited with {result.ExitCode.ToString(CultureInfo.InvariantCulture)}: {Tail(result.StandardError)}";
            return new SandboxTestResponse(succeeded, key, language, result.StandardOutput, error, clock.Elapsed.TotalMilliseconds);
        }
        catch (Exception failure) when (failure is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Whatever the provider fails with, the test says why.
            return new SandboxTestResponse(false, key, language, string.Empty, failure.Message, clock.Elapsed.TotalMilliseconds);
        }
    }

    private static Error UnknownProvider(string key) =>
        Error.Validation(SandboxErrorCodes.UnknownProvider, $"No sandbox provider is registered as '{key}': enable the plugin that provides it.");

    private static IReadOnlyList<string> Capabilities(SandboxCapabilities capabilities) =>
        [.. Enum.GetValues<SandboxCapabilities>().Where(flag => flag != SandboxCapabilities.None && capabilities.HasFlag(flag)).Select(flag => JsonNamingPolicy.CamelCase.ConvertName(flag.ToString()))];

    private static JsonObject? Given(JsonElement? settings) => settings switch
    {
        null => [],
        { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => [],
        { ValueKind: JsonValueKind.Object } value => JsonNode.Parse(value.GetRawText()) as JsonObject,
        _ => null,
    };

    // The stored settings as an administrator sees them: each secret as the mask.
    private static JsonObject Masked(JsonObject stored)
    {
        var shown = new JsonObject();
        foreach (var (name, value) in stored)
        {
            shown[name] = value is JsonObject secret && secret.ContainsKey(SandboxSettings.SecretProperty) ? SandboxConfiguration.SecretMask : value?.DeepClone();
        }

        return shown;
    }

    // The settings to store: a secret property's new value goes to the secret store, a masked one keeps its reference.
    private async Task<JsonObject> StoreAsync(JsonElement schema, JsonObject given, JsonObject stored, CancellationToken cancellationToken)
    {
        var secrets = SettingsSchemaCheck.Secrets(schema);
        var next = new JsonObject();
        foreach (var (name, value) in given)
        {
            if (value is null)
            {
                continue;
            }

            if (!secrets.Contains(name))
            {
                next[name] = value.DeepClone();
            }
            else if (value.GetValueKind() == JsonValueKind.String && value.GetValue<string>() == SandboxConfiguration.SecretMask)
            {
                if (stored[name] is JsonObject kept)
                {
                    next[name] = kept.DeepClone();
                }
            }
            else
            {
                var text = value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : value.ToJsonString();
                var reference = await services.GetRequiredService<ISecretStore>()
                    .StoreAsync(SecretScope.Platform, $"sandbox/{name}/{new IdFactory(timeProvider).NewGuid():N}", text, cancellationToken).ConfigureAwait(false);
                next[name] = new JsonObject { [SandboxSettings.SecretProperty] = reference.Value };
            }
        }

        return next;
    }

    private static HashSet<string> References(JsonObject settings) =>
        [.. settings.Select(pair => pair.Value).OfType<JsonObject>().Select(secret => secret[SandboxSettings.SecretProperty]?.GetValue<string>()).OfType<string>()];

    private static string Tail(string text) => text.Length <= 500 ? text : text[^500..];
}

/// <summary>A check of settings against the parts of a JSON Schema the admin console's forms use.</summary>
internal static class SettingsSchemaCheck
{
    /// <summary>The fields that break the schema, with why.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Check(JsonElement schema, JsonObject given)
    {
        var failures = new List<KeyValuePair<string, string>>();
        var properties = schema.TryGetProperty("properties", out var declared) && declared.ValueKind == JsonValueKind.Object ? declared : default;
        if (schema.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.Array)
        {
            foreach (var name in required.EnumerateArray().Select(item => item.GetString()).OfType<string>().Where(name => given[name] is null))
            {
                failures.Add(new(name, "It is required."));
            }
        }

        foreach (var (name, value) in given)
        {
            if (properties.ValueKind != JsonValueKind.Object || !properties.TryGetProperty(name, out var property))
            {
                failures.Add(new(name, "The provider has no such setting."));
                continue;
            }

            if (value is null || (property.TryGetProperty("writeOnly", out var secret) && secret.ValueKind == JsonValueKind.True))
            {
                continue;
            }

            if (Problem(property, value) is { } problem)
            {
                failures.Add(new(name, problem));
            }
        }

        return failures;
    }

    /// <summary>The names of the properties a schema marks <c>writeOnly</c>.</summary>
    public static HashSet<string> Secrets(JsonElement schema) =>
        schema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object
            ? [.. properties.EnumerateObject().Where(property => property.Value.TryGetProperty("writeOnly", out var secret) && secret.ValueKind == JsonValueKind.True).Select(property => property.Name)]
            : [];

    private static string? Problem(JsonElement property, JsonNode value)
    {
        var kind = value.GetValueKind();
        var type = property.TryGetProperty("type", out var declared) && declared.ValueKind == JsonValueKind.String ? declared.GetString() : null;
        var fits = type switch
        {
            "string" => kind == JsonValueKind.String,
            "boolean" => kind is JsonValueKind.True or JsonValueKind.False,
            "integer" => kind == JsonValueKind.Number && value.GetValue<JsonElement>().TryGetInt64(out _),
            "number" => kind == JsonValueKind.Number,
            "array" => kind == JsonValueKind.Array,
            "object" => kind == JsonValueKind.Object,
            _ => true,
        };
        if (!fits)
        {
            return $"It is a {type}.";
        }

        if (property.TryGetProperty("enum", out var options) && options.ValueKind == JsonValueKind.Array
            && !options.EnumerateArray().Any(option => JsonNode.DeepEquals(JsonNode.Parse(option.GetRawText()), value)))
        {
            return $"It is one of {string.Join(", ", options.EnumerateArray().Select(option => option.GetRawText()))}.";
        }

        if (kind == JsonValueKind.Number)
        {
            var number = value.GetValue<JsonElement>().GetDouble();
            if (property.TryGetProperty("minimum", out var minimum) && number < minimum.GetDouble())
            {
                return $"It is at least {minimum.GetRawText()}.";
            }

            if (property.TryGetProperty("maximum", out var maximum) && number > maximum.GetDouble())
            {
                return $"It is at most {maximum.GetRawText()}.";
            }
        }

        return null;
    }
}
