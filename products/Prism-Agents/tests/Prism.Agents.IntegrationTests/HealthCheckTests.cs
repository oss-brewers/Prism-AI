using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Prism.Agents.Diagnostics;
using Prism.Agents.Stores.PostgreSql;

namespace Prism.Agents.IntegrationTests;

/// <summary>WP-8.2: the stores' health check on PostgreSQL (design 11, section 7; OBS-7): ready when the database answers at a supported schema,
/// unready when it does not answer, within the check's time limit, with no connection string or password in what it reports.</summary>
[Trait("Category", "Integration")]
public sealed class HealthCheckTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Healthy_when_all_are_up()
    {
        await using var services = Services(db.AppConnectionString);

        var report = await services.GetRequiredService<HealthCheckService>().CheckHealthAsync(r => r.Tags.Contains(PrismAgentsHealthTags.Ready), Ct);

        report.Status.Should().Be(HealthStatus.Healthy);
        report.Entries["prism-agents-stores"].Description.Should().Contain("schema version 1.0");
    }

    [Fact]
    public async Task Unready_when_the_database_is_down()
    {
        await using var services = Services("Host=127.0.0.1;Port=1;Database=agents;Username=agents_app_login;Password=hunter2;Timeout=1");

        var report = await services.GetRequiredService<HealthCheckService>().CheckHealthAsync(Ct);

        report.Entries["prism-agents-stores"].Status.Should().Be(HealthStatus.Unhealthy);
        report.Entries["prism-agents-live"].Status.Should().Be(HealthStatus.Healthy);
        report.Entries.Values.Should().OnlyContain(e => !e.Description!.Contains("hunter2") && !e.Description.Contains("127.0.0.1") && e.Exception == null,
            "no description holds a secret or the server's address");
    }

    private static ServiceProvider Services(string connectionString)
    {
        var services = new ServiceCollection();
        services.AddPrismAgents(o => o.Tenancy.SingleTenant()).AddPostgreSqlStores(configure: o =>
        {
            o.ConnectionString = connectionString;
            o.AllowInsecureTransport = true;
            o.ManagementConnectionString = PostgresFixture.ManagementOf(connectionString);
        });
        services.AddLogging().AddHealthChecks().AddPrismAgentsHealthChecks();
        return services.BuildServiceProvider();
    }
}
