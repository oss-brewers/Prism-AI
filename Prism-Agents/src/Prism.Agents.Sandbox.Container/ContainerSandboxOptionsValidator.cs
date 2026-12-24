using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace Prism.Agents.Sandbox.Container;

/// <summary>Validates <c>Prism:Agents:Sandbox:Container</c> when the host starts, and reports every failure at once (design 01, section 7): images
/// pinned by digest (<c>sandbox.image_not_pinned</c>), a runtime the platform supports, the pool, the ages, the timeout and the filter.</summary>
internal sealed partial class ContainerSandboxOptionsValidator : IValidateOptions<ContainerSandboxOptions>
{
    public ValidateOptionsResult Validate(string? name, ContainerSandboxOptions options)
    {
        var errors = Collect(options).Select(e => e.ToString()).ToList();
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    public static IReadOnlyList<ConfigurationError> Collect(ContainerSandboxOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var errors = new List<ConfigurationError>();
        const string Section = ContainerSandboxOptions.SectionName;
        foreach (var (key, image) in new[] { (nameof(options.PythonImage), options.PythonImage), (nameof(options.JavaScriptImage), options.JavaScriptImage) })
        {
            if (!IsPinned(image))
            {
                errors.Add(new(AgentErrorCodes.SandboxImageNotPinned, $"{Section}:{key}", $"The image '{image}' is not pinned by digest.",
                    "Name the image with its digest, such as 'python:3.13-slim@sha256:…', so that what runs is what was reviewed."));
            }
        }

        if (options.Runtime is { Length: > 0 } runtime && !RuntimeName().IsMatch(runtime))
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, $"{Section}:Runtime", $"The runtime '{runtime}' is not a runtime's name.", "Name a runtime of the engine, such as 'runsc', or leave it empty."));
        }
        else if (!SandboxPlatformDescriptor.Current(options.Endpoint).Supports(options.Runtime, out var reason))
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, $"{Section}:Runtime", reason, "Leave the runtime empty on this platform, or run the provider on Linux."));
        }

        if (options.Endpoint is { } endpoint && endpoint.Scheme is not ("npipe" or "unix" or "tcp" or "http" or "https" or "ssh"))
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, $"{Section}:Endpoint", $"The scheme '{endpoint.Scheme}' is not one of an engine's API.",
                "Use npipe://, unix://, tcp:// or https://, or leave it empty for the platform's default."));
        }

        if (options.WarmPool is < 0 or > 16)
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, $"{Section}:WarmPool", $"The pool is {options.WarmPool}, which is not from 0 to 16.", "Set it from 0 to 16, such as 1."));
        }

        if (options.MaxSandboxes is < 1 or > 1024)
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, $"{Section}:MaxSandboxes", $"The most sandboxes is {options.MaxSandboxes}, which is not from 1 to 1024.",
                "Set it from 1 to 1024, such as 32."));
        }

        if (options.MaxSandboxesPerTenant < 1 || options.MaxSandboxesPerTenant > Math.Max(1, options.MaxSandboxes))
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, $"{Section}:MaxSandboxesPerTenant",
                $"The most sandboxes of a tenant is {options.MaxSandboxesPerTenant}, which is not from 1 to MaxSandboxes ({options.MaxSandboxes}).", "Set it from 1 to MaxSandboxes, such as 8."));
        }

        if (options.MaxAge <= TimeSpan.Zero || options.MaxAge > TimeSpan.FromDays(1))
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, $"{Section}:MaxAge", "The maximum age is not above zero and at most a day.", "Set it above zero and at most 1.00:00:00, such as 01:00:00."));
        }

        if (options.SweepInterval <= TimeSpan.Zero)
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, $"{Section}:SweepInterval", "The sweep interval is not above zero.", "Set it above zero, such as 00:05:00."));
        }

        if (options.EngineTimeout <= TimeSpan.Zero)
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, $"{Section}:EngineTimeout", "The engine's timeout is not above zero.", "Set it above the longest execution, such as 00:15:00 (NFR-REL-3)."));
        }

        if (options.SeccompProfile is { } profile && !IsProfile(profile))
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, $"{Section}:SeccompProfile", "The filter is not the JSON object of a seccomp profile; it cannot be 'unconfined'.",
                "Give the JSON of a profile stricter than the engine's default, or leave it unset for the default."));
        }

        var endpoints = options.DeploymentEndpoints ?? [];
        for (var i = 0; i < endpoints.Count; i++)
        {
            if (ContainerEgress.HostOf(endpoints[i]) is null)
            {
                errors.Add(new(AgentErrorCodes.ConfigurationInvalid, $"{Section}:DeploymentEndpoints:{i}", "The endpoint names no host.",
                    "Give a host, an address, host:port or a URI, such as 'db.example.com:5432'."));
            }
        }

        return errors;
    }

    /// <summary>Whether an image reference is pinned by a SHA-256 digest.</summary>
    /// <param name="image">The reference.</param>
    /// <returns>Whether it is pinned.</returns>
    public static bool IsPinned(string? image) => image is not null && PinnedImage().IsMatch(image);

    private static bool IsProfile(string profile)
    {
        try
        {
            using var document = JsonDocument.Parse(profile);
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    [GeneratedRegex("^[^@\\s]+@sha256:[0-9a-f]{64}$")]
    private static partial Regex PinnedImage();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]*$")]
    private static partial Regex RuntimeName();
}
