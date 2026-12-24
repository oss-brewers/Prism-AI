using Microsoft.Extensions.Options;

namespace Prism.Agents.Sandbox.Remote;

/// <summary>Validates <c>Prism:Agents:Sandbox:Remote</c> when the host starts, and reports every failure at once (design 01, section 7): an
/// absolute <c>http</c> or <c>https</c> address, a level that is one, a margin and a lifetime that are positive, and a language.</summary>
internal sealed class RemoteSandboxOptionsValidator : IValidateOptions<RemoteSandboxOptions>
{
    public ValidateOptionsResult Validate(string? name, RemoteSandboxOptions options)
    {
        var errors = Collect(options).Select(e => e.ToString()).ToList();
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    public static IReadOnlyList<ConfigurationError> Collect(RemoteSandboxOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        const string Section = RemoteSandboxOptions.SectionName;
        var errors = new List<ConfigurationError>();
        if (options.Url is not { IsAbsoluteUri: true } url || url.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(url.UserInfo))
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, $"{Section}:Url", "The executor's address is not an absolute http or https address without credentials.",
                "Set the executor's base address, such as https://executor.internal:8443/, and put its token in the secret named by TokenSecret."));
        }

        if (!Enum.IsDefined(options.TrustedIsolation) || options.TrustedIsolation == SandboxIsolation.None)
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, $"{Section}:TrustedIsolation", $"'{options.TrustedIsolation}' is not a level an executor can be trusted for.",
                "Name SharedKernel, UserSpaceKernel or VirtualMachine."));
        }

        if (options.ExecutionMargin <= TimeSpan.Zero || options.ExecutionMargin > TimeSpan.FromMinutes(10))
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, $"{Section}:ExecutionMargin", "The margin is not positive and at most 10 minutes.", "Set a margin such as 00:00:30."));
        }

        if (options.CapabilitiesLifetime <= TimeSpan.Zero)
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, $"{Section}:CapabilitiesLifetime", "The lifetime is not positive.", "Set a lifetime such as 00:05:00."));
        }

        if (options.Languages is null || !options.Languages.Any(l => !string.IsNullOrWhiteSpace(l)))
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, $"{Section}:Languages", "No language is listed.", "List the executor's languages, such as python and javascript."));
        }

        if (options.TokenSecret is { } secret && string.IsNullOrWhiteSpace(secret))
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, $"{Section}:TokenSecret", "The secret's name is blank.", "Name the secret that holds the executor's token, or leave it unset."));
        }

        return errors;
    }
}
