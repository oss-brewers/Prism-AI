using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Gateway.Hosting;

namespace Prism.Agents.Tests.Secrets;

/// <summary>WP-3.7: a secret is fetched from the host's provider when it is needed and kept no longer than <c>Prism:Agents:Secrets:MaxAge</c>,
/// so that a rotated credential takes effect without a restart; one tenant's secret is never returned for another (design 09, section 7;
/// SEC-4, SEC-12).</summary>
[Trait("Category", "Component")]
public sealed class SecretRotationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_new_value_is_seen_after_the_maximum_age_and_not_before()
    {
        var time = new FakeTimeProvider();
        var provider = new RotatingProvider();
        var cache = Cache(provider, time, TimeSpan.FromMinutes(5));
        var acme = new TenantId("acme");
        (await cache.GetAsync(new SecretReference("rag-key"), acme, Ct)).Reveal().Should().Be("acme/rag-key/1");
        provider.Rotate();
        time.Advance(TimeSpan.FromMinutes(4));
        (await cache.GetAsync(new SecretReference("rag-key"), acme, Ct)).Reveal().Should().Be("acme/rag-key/1", "the value is kept within the maximum age");
        time.Advance(TimeSpan.FromMinutes(1));
        (await cache.GetAsync(new SecretReference("rag-key"), acme, Ct)).Reveal().Should().Be("acme/rag-key/2", "a rotated credential takes effect after the maximum age");
        provider.Calls.Should().Be(2);
        cache.Forget(acme);
        provider.Rotate();
        (await cache.GetAsync(new SecretReference("rag-key"), acme, Ct)).Reveal().Should().Be("acme/rag-key/3", "a forgotten tenant's values are fetched again");
    }

    [Fact]
    public async Task One_tenants_secret_is_not_returned_for_another_nor_for_the_deployment()
    {
        var provider = new RotatingProvider();
        var cache = Cache(provider, new FakeTimeProvider(), TimeSpan.FromMinutes(5));
        var reference = new SecretReference("rag-key");
        (await cache.GetAsync(reference, new TenantId("acme"), Ct)).Reveal().Should().Be("acme/rag-key/1");
        (await cache.GetAsync(reference, new TenantId("globex"), Ct)).Reveal().Should().Be("globex/rag-key/1");
        (await cache.GetAsync(reference, new TenantId("ACME"), Ct)).Reveal().Should().Be("ACME/rag-key/1", "tenant ids are compared exactly");
        (await cache.GetAsync(reference, null, Ct)).Reveal().Should().Be("$deployment/rag-key/1");
        provider.Calls.Should().Be(4);
    }

    [Fact]
    public async Task The_provider_of_Prism_Gateway_is_the_default_and_one_provider_serves_both()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Prism:Gateway:Secrets:Tenants:acme:rag-key"] = "acme-rag-key-value" }).Build();
        var services = new ServiceCollection();
        services.AddPrismAgents();
        services.AddPrismGateway(configuration);
        await using (var plain = services.BuildServiceProvider())
        {
            plain.GetRequiredService<ISecretProvider>().GetType().FullName.Should().Be("Prism.Gateway.Security.ConfigurationSecretProvider",
                "AddPrismGateway registers its provider over .NET configuration, and Prism-Agents reads through it");
            (await PolicyServices.Of(plain).Secrets.GetAsync(new SecretReference("rag-key"), new TenantId("acme"), Ct)).Reveal().Should().Be("acme-rag-key-value");
        }

        var reference = "rag-" + Guid.NewGuid().ToString("N")[..8];
        await using var host = await AgentTestHost.Create()
            .WithServices(s => s.AddSingleton<ISecretProvider>(new RotatingProvider()))
            .BuildAsync(Ct);
        var cache = PolicyServices.Of(host.Services).Secrets;
        (await cache.GetAsync(new SecretReference(reference), host.Tenant, Ct)).Reveal().Should().StartWith($"{host.Tenant}/{reference}");
        host.Services.GetRequiredService<ISecretProvider>().Should().BeOfType<RotatingProvider>("Prism-Agents and Prism Gateway read secrets through one provider");
    }

    [Fact]
    public async Task Without_a_provider_a_secret_cannot_be_fetched_and_the_error_says_what_to_register()
    {
        var services = new ServiceCollection();
        services.AddPrismAgents();
        await using var provider = services.BuildServiceProvider();
        var fetch = () => PolicyServices.Of(provider).Secrets.GetAsync(new SecretReference("rag-key"), null, Ct).AsTask();
        var error = (await fetch.Should().ThrowAsync<AgentException>()).Which.Error;
        error.Code.Should().Be(AgentErrorCodes.ConfigurationInvalid);
        error.Message.Should().Contain("AddPrismGateway").And.Contain("rag-key");
    }

    [Fact]
    public async Task The_extension_reads_a_tenants_secret_by_its_identifier()
    {
        var provider = new RotatingProvider();
        (await provider.GetAsync(new SecretReference("k"), (TenantId?)new TenantId("acme"), Ct)).Reveal().Should().Be("acme/k/1");
        (await provider.GetAsync(new SecretReference("k"), (TenantId?)null, Ct)).Reveal().Should().Be("$deployment/k/1");
    }

    internal static SecretCache Cache(ISecretProvider provider, TimeProvider time, TimeSpan maxAge)
    {
        var services = new ServiceCollection();
        services.AddSingleton(provider);
        services.AddPrismAgents(o => o.Secrets.MaxAge = maxAge).UseTimeProvider(time);
        var built = services.BuildServiceProvider();
        return PolicyServices.Of(built).Secrets;
    }

    // Answers "<tenant>/<name>/<generation>"; each rotation moves every value to the next generation.
    private sealed class RotatingProvider : ISecretProvider
    {
        private int _generation = 1;

        public int Calls { get; private set; }

        public void Rotate() => _generation++;

        public ValueTask<SecretValue> GetAsync(SecretReference reference, string? tenant, CancellationToken ct)
        {
            Calls++;
            return ValueTask.FromResult(new SecretValue($"{tenant ?? "$deployment"}/{reference.Name}/{_generation}", _generation.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
    }
}
