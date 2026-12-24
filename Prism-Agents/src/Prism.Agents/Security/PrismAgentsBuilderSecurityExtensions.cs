using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Agents.Security;

namespace Prism.Agents;

/// <summary>Registers the host's redactor and key provider (design 09, section 9; SEC-8, NFR-SEC-4), and the authorizer for development
/// (design 09, section 6).</summary>
public static class PrismAgentsBuilderSecurityExtensions
{
    /// <summary>Uses a redactor: every store redacts content with it before writing (SEC-8), and Prism Gateway's optional redaction of outbound
    /// text uses it too, unless the host gave the gateway a redactor of its own.</summary>
    /// <param name="builder">The builder of <c>AddPrismAgents</c>.</param>
    /// <param name="redactor">The redactor.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder UseRedactor(this PrismAgentsBuilder builder, IRedactor redactor)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(redactor);
        builder.Services.Replace(ServiceDescriptor.Singleton(redactor));
        builder.Services.TryAddSingleton<Gateway.Hosting.IRedactor>(sp => new GatewayRedactor(sp.GetRequiredService<IRedactor>()));
        return builder;
    }

    /// <summary>Uses a redactor that the container creates.</summary>
    /// <typeparam name="T">The redactor's type.</typeparam>
    /// <param name="builder">The builder of <c>AddPrismAgents</c>.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder UseRedactor<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] T>(this PrismAgentsBuilder builder)
        where T : class, IRedactor
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.Replace(ServiceDescriptor.Singleton<IRedactor, T>());
        builder.Services.TryAddSingleton<Gateway.Hosting.IRedactor>(sp => new GatewayRedactor(sp.GetRequiredService<IRedactor>()));
        return builder;
    }

    /// <summary>Uses a key provider: the durable stores encrypt content with AES-256-GCM under its keys (NFR-SEC-4).</summary>
    /// <param name="builder">The builder of <c>AddPrismAgents</c>.</param>
    /// <param name="provider">The key provider.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder UseKeyProvider(this PrismAgentsBuilder builder, IKeyProvider provider)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(provider);
        builder.Services.Replace(ServiceDescriptor.Singleton(provider));
        return builder;
    }

    /// <summary>Uses a key provider that the container creates.</summary>
    /// <typeparam name="T">The provider's type.</typeparam>
    /// <param name="builder">The builder of <c>AddPrismAgents</c>.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder UseKeyProvider<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] T>(this PrismAgentsBuilder builder)
        where T : class, IKeyProvider
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.Replace(ServiceDescriptor.Singleton<IKeyProvider, T>());
        return builder;
    }

    /// <summary>Grants every caller every permission (design 09, section 6), for development: the host refuses to start with it outside the
    /// development environment. Without it, and without an authorizer of the host's own, every operation behind a permission is refused.</summary>
    /// <param name="builder">The builder of <c>AddPrismAgents</c>.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder AuthorizeAllForDevelopment(this PrismAgentsBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.Replace(ServiceDescriptor.Singleton<IPermissionAuthorizer, AllowAllForDevelopmentAuthorizer>());
        return builder;
    }

    /// <summary>Uses <see cref="DevelopmentKeyProvider"/>, which the host refuses to start with in production.</summary>
    /// <param name="builder">The builder of <c>AddPrismAgents</c>.</param>
    /// <param name="masterKey">The master key, at least 32 bytes; a key of this process alone when null, so that content does not outlive it.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder UseDevelopmentKeyProvider(this PrismAgentsBuilder builder, byte[]? masterKey = null) =>
        builder.UseKeyProvider(masterKey is null ? DevelopmentKeyProvider.WithRandomKey() : new DevelopmentKeyProvider(masterKey));
}
