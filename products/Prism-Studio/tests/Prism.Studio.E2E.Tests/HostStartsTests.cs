using System.Net;
using Prism.Studio.TestSupport;

namespace Prism.Studio.E2E.Tests;

/// <summary>T0.4's exit: the host starts with PostgreSQL, after every component's migrations, and answers /health/ready.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "E2E")]
public sealed class HostStartsTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task The_host_starts_the_three_components_in_one_process_and_reports_ready()
    {
        var (_, app) = await postgres.CreateMigratedDatabaseAsync();
        await using var host = HostProcess.Start(new Dictionary<string, string>
        {
            ["Prism:Studio:Host:Roles"] = "all",
            ["Prism:Studio:Host:PublicAddress"] = "http://localhost:8080",
            ["Prism:Studio:Stores:PostgreSql:ConnectionString"] = app,
            ["Prism:Gateway:Stores:PostgreSql:AllowInsecureTransport"] = "true",
            ["Prism:Agents:Stores:PostgreSql:AllowInsecureTransport"] = "true",
        });

        var status = await host.WaitForAsync("/health/ready", TimeSpan.FromSeconds(90), TestContext.Current.CancellationToken);
        status.Should().Be(HttpStatusCode.OK, host.Output);
    }

    [Fact]
    public async Task A_host_with_a_wrong_setting_exits_and_names_the_key()
    {
        await using var host = HostProcess.Start(new Dictionary<string, string> { ["Prism:Studio:Host:Roles"] = "runtime" });
        await host.WaitForAsync("/health/live", TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        host.HasExited.Should().BeTrue();
        host.Output.Should().Contain("Prism:Studio:Stores:PostgreSql:ConnectionString");
    }
}
