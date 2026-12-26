using PrismRag.Abstractions.Operations;
using Microsoft.Extensions.DependencyInjection;

namespace PrismRag.Infrastructure.Api;

/// <summary>
/// The registration mode as a runtime setting, <c>identity.registration</c> (FR-ADM-001, 003). The Identity module
/// reads it through here: Platform depends on Identity, so Identity names none of Platform's contracts itself.
/// </summary>
public static class RegistrationSetting
{
    /// <summary>The values the setting takes; the empty value keeps the mode the hosts were configured with.</summary>
    public static readonly IReadOnlyList<string> Choices = [string.Empty, "closed", "open", "invitation-only"];

    /// <summary>The setting.</summary>
    public static readonly SettingKey<string> Key = new(
        "identity.registration",
        string.Empty,
        SettingScope.Platform,
        "Who may register an account themselves: closed, open or invitation-only; empty keeps the mode the hosts were configured with (Prism:Rag:Identity:Registration).",
        value => Choices.Contains(value, StringComparer.Ordinal) ? null : "Choose closed, open or invitation-only, or nothing for the configured mode.")
    {
        Choices = Choices,
    };

    /// <summary>Registers the setting, so that the settings service and the administration console know it.</summary>
    public static IServiceCollection AddRegistrationSetting(this IServiceCollection services) => services.AddSetting(Key);

    /// <summary>The mode an administrator set, or the empty text when none is set or the host has no runtime settings.</summary>
    public static async Task<string> ReadAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.GetService<ISettings>() is { } settings ? await settings.GetAsync(Key, null, cancellationToken).ConfigureAwait(false) : string.Empty;
    }
}
