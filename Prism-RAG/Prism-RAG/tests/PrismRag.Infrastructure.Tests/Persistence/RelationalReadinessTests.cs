using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PrismRag.Infrastructure.Persistence;
using PrismRag.ServiceDefaults;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Infrastructure.Tests.Persistence;

/// <summary>
/// Readiness reflects the relational store (NFR-AVAIL-008): found by the chaos suite of WP-9.9, where the API answered
/// <c>/health/ready</c> with 200 while its PostgreSQL was paused. A server that accepts connections and never answers
/// stands for the paused one here.
/// </summary>
[Trait("Category", "Component")]
[Collection(PersistenceDatabaseCollection.Name)]
public sealed class RelationalReadinessTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_database_that_answers__keeps_the_host_ready()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        await using var provider = Services(database);

        var report = await provider.GetRequiredService<HealthCheckService>().CheckHealthAsync(Cancellation);

        report.Status.Should().Be(HealthStatus.Healthy);
        report.Entries.Should().ContainKey(RelationalStoreHealthCheck.Name);
    }

    [Fact]
    public async Task A_database_that_does_not_answer__makes_the_host_not_ready_within_the_bound__and_leaves_liveness_alone()
    {
        // Connections are accepted by the listener's backlog and never answered, as by a paused server.
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        var port = ((IPEndPoint)silent.LocalEndpoint).Port;
        await using var provider = Services($"Host=127.0.0.1;Port={port};Database=prismrag;Username=prismrag;Timeout=60;Command Timeout=60");
        var health = provider.GetRequiredService<HealthCheckService>();

        var started = TimeProvider.System.GetTimestamp();
        var ready = await health.CheckHealthAsync(Cancellation);
        var took = TimeProvider.System.GetElapsedTime(started);
        var live = await health.CheckHealthAsync(check => check.Tags.Contains(ServiceDefaultsExtensions.LiveTag), Cancellation);

        ready.Status.Should().Be(HealthStatus.Unhealthy, "readiness reflects the database");
        ready.Entries[RelationalStoreHealthCheck.Name].Description.Should().Contain("did not answer");
        took.Should().BeLessThan(RelationalStoreHealthCheck.Timeout + TimeSpan.FromSeconds(2), "the probe answers within its bound, not the connection's timeout");
        live.Status.Should().Be(HealthStatus.Healthy, "a lost database does not make the process dead");
    }

    [Fact]
    public async Task A_database_that_refuses_connections__makes_the_host_not_ready()
    {
        // A port nothing listens on: the connection is refused at once.
        using var closed = new TcpListener(IPAddress.Loopback, 0);
        closed.Start();
        var port = ((IPEndPoint)closed.LocalEndpoint).Port;
        closed.Stop();
        await using var provider = Services($"Host=127.0.0.1;Port={port};Database=prismrag;Username=prismrag");

        var report = await provider.GetRequiredService<HealthCheckService>().CheckHealthAsync(Cancellation);

        report.Status.Should().Be(HealthStatus.Unhealthy);
    }

    private static ServiceProvider Services(string connectionString)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddHealthChecks().AddCheck("self", () => HealthCheckResult.Healthy(), [ServiceDefaultsExtensions.LiveTag]);
        services.AddPrismRagPersistence(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [$"ConnectionStrings:{PersistenceOptions.ConnectionStringName}"] = connectionString }).Build());
        return services.BuildServiceProvider();
    }
}
