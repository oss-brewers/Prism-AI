using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Tests.Protection;

/// <summary>WP-3.9: the host registers its redactor and key provider on the builder, and the last registration wins (design 09, section 9).</summary>
[Trait("Category", "Unit")]
public sealed class SecurityRegistrationTests
{
    [Fact]
    public void A_key_provider_and_a_redactor_are_registered_by_type_or_instance_and_the_last_wins()
    {
        var services = new ServiceCollection();
        services.AddPrismAgents().UseKeyProvider(new DevelopmentKeyProvider(new byte[32])).UseKeyProvider<Keys>().UseRedactor<Plain>();
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IKeyProvider>().Should().BeOfType<Keys>();
        provider.GetRequiredService<IRedactor>().Should().BeOfType<Plain>();
        provider.GetRequiredService<Prism.Gateway.Hosting.IRedactor>().Redact("x", new Prism.Gateway.Hosting.RedactionContext(Prism.Gateway.Hosting.RedactionPurpose.ModelCall, null)).Should().Be("x");

        var development = new ServiceCollection();
        development.AddPrismAgents().UseDevelopmentKeyProvider(new byte[32]);
        using var built = development.BuildServiceProvider();
        built.GetRequiredService<IKeyProvider>().Should().BeOfType<DevelopmentKeyProvider>();
        DevelopmentKeyProvider.WithRandomKey().CurrentVersion.Should().Be(1);
    }

    private sealed class Keys : IKeyProvider
    {
        public ValueTask<DataKey> GetCurrentKeyAsync(TenantId tenant, string purpose, CancellationToken ct) => ValueTask.FromResult(new DataKey("k", new byte[32]));

        public ValueTask<DataKey?> GetKeyAsync(TenantId tenant, string purpose, string keyId, CancellationToken ct) => ValueTask.FromResult<DataKey?>(null);
    }

    private sealed class Plain : IRedactor
    {
        public string Redact(string text, RedactionContext context) => text;
    }
}
