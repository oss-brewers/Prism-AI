using System.Net;
using System.Text.Json;
using Npgsql;
using Prism.Studio.TestSupport;

namespace Prism.Studio.E2E.Tests;

/// <summary>T4.5, end to end: a host in single mode creates its workspace through the saga, which makes it active only once Prism Gateway and
/// Prism-Agents have it; and its owner's deletion removes it from Studio and from both, followed to its end.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "E2E")]
public sealed class WorkspaceLifecycleTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_workspace_is_created_in_every_component_and_deleted_from_every_one()
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();

        // Prism-Agents carries out a tenant's deletion in its retention pass, which reads across tenants through its management login.
        var management = "agents_mgmt_" + Guid.NewGuid().ToString("N")[..8];
        await ScalarAsync(owner, $"CREATE ROLE {management} LOGIN PASSWORD 'mgmt-test' NOSUPERUSER; GRANT prism_agents_management TO {management}");
        var managementConnection = new NpgsqlConnectionStringBuilder(owner) { Username = management, Password = "mgmt-test" }.ConnectionString;
        await using var host = HostProcess.Start(new Dictionary<string, string>
        {
            ["Prism:Studio:Host:Roles"] = "all",
            ["Prism:Studio:Host:PublicAddress"] = "http://localhost:8080",
            ["Prism:Studio:Stores:PostgreSql:ConnectionString"] = app,
            ["Prism:Studio:Tenancy:Mode"] = "Single",
            ["Prism:Studio:Tenancy:SingleWorkspace"] = "eval",
            ["Prism:Gateway:Stores:PostgreSql:AllowInsecureTransport"] = "true",
            ["Prism:Agents:Stores:PostgreSql:AllowInsecureTransport"] = "true",
            ["Prism:Agents:Tenancy:DeletionGrace"] = "00:00:00",
            ["Prism:Agents:Retention:Interval"] = "00:00:02",
            ["Prism:Agents:Stores:PostgreSql:ManagementConnectionString"] = managementConnection,
        });
        (await host.WaitForAsync("/health/ready", TimeSpan.FromSeconds(90), Ct)).Should().Be(HttpStatusCode.OK, host.Output);
        using var client = new HttpClient { BaseAddress = host.Address };

        var active = await UntilAsync(client, view => view.GetProperty("state").GetString() == "active", TimeSpan.FromSeconds(60));
        active.GetProperty("targets").EnumerateArray().Should().OnlyContain(t => t.GetProperty("state").GetString() == "applied", host.Output);
        (await ScalarAsync(owner, "SELECT status FROM prism_agents.tenants WHERE tenant_id = 'eval'")).Should().Be("active");
        (await ScalarAsync(owner, "SELECT count(*) FROM prism_gateway.tenant_settings WHERE tenant_id = 'eval'")).Should().Be(1L);

        var deleted = await client.DeleteAsync(new Uri("/api/v1/workspaces/eval", UriKind.Relative), Ct);
        deleted.StatusCode.Should().Be(HttpStatusCode.Accepted, await deleted.Content.ReadAsStringAsync(Ct));

        JsonElement gone;
        try
        {
            gone = await UntilAsync(client, view => view.GetProperty("state").GetString() == "deleted", TimeSpan.FromSeconds(120));
        }
        catch (TimeoutException timeout)
        {
            throw new TimeoutException(timeout.Message + Environment.NewLine + host.Output[^Math.Min(host.Output.Length, 6000)..], timeout);
        }

        gone.GetProperty("operation").GetProperty("state").GetString().Should().Be("completed", host.Output);
        (await ScalarAsync(owner, "SELECT count(*) FROM prism_studio.workspaces")).Should().Be(0L);
        (await ScalarAsync(owner, "SELECT count(*) FROM prism_gateway.tenant_settings WHERE tenant_id = 'eval'")).Should().Be(0L);
        (await ScalarAsync(owner, "SELECT coalesce((SELECT status FROM prism_agents.tenants WHERE tenant_id = 'eval'), 'gone')")).Should().NotBe("active");
    }

    private static async Task<JsonElement> UntilAsync(HttpClient client, Func<JsonElement, bool> done, TimeSpan timeout)
    {
        var until = DateTimeOffset.UtcNow + timeout;
        JsonElement last = default;
        while (DateTimeOffset.UtcNow < until)
        {
            var response = await client.GetAsync(new Uri("/api/v1/workspaces/eval/provisioning", UriKind.Relative), Ct);
            if (response.StatusCode == HttpStatusCode.OK)
            {
                last = JsonElement.Parse(await response.Content.ReadAsStringAsync(Ct));
                if (done(last))
                {
                    return last;
                }
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);
        }

        throw new TimeoutException($"The workspace did not reach the state in {timeout}: {last}");
    }

    private static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }
}
