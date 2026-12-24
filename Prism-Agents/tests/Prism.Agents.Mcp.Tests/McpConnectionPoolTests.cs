using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;
using static Prism.Agents.Mcp.Tests.McpRig;

namespace Prism.Agents.Mcp.Tests;

/// <summary>WP-2.7: the pool of connections (design 06, section 7), on the fake clock: a connection is reused; the reaper closes one idle for
/// five minutes; a tenant holds no more than its cap, an idle connection making room; the tool list is listed again after the refresh time.</summary>
[Trait("Category", "Component")]
public sealed class McpConnectionPoolTests
{
    [Fact]
    public async Task The_health_check_is_degraded_while_a_server_cannot_be_reached_and_healthy_once_it_can()
    {
        await using var rig = await StartAsync();
        var check = rig.Services.GetServices<Prism.Agents.Diagnostics.IComponentHealthCheck>().OfType<McpHealthCheck>().Single();
        var context = new Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckContext();
        await rig.Pool.ToolsAsync(TenantId.Default, rig.Registration(), Ct);
        var up = await check.CheckHealthAsync(context, Ct);
        await rig.Server.DisposeAsync();
        await rig.Pool.CloseExpiredAsync(Ct);

        var gone = rig.Registration() with { Name = "gone" };
        await FluentActions.Awaiting(async () => await rig.Pool.ToolsAsync(TenantId.Default, gone, Ct)).Should().ThrowAsync<ToolTransientException>();
        var down = await check.CheckHealthAsync(context, Ct);

        (check.Required, check.Name).Should().Be((false, "prism-agents-mcp"), "an MCP server is optional: degraded, never unready");
        up.Status.Should().Be(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy);
        down.Status.Should().Be(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Degraded);
        down.Description.Should().Contain("gone").And.NotContain("http", "the description names the server, never its address");
        rig.Pool.UnreachableServers.Should().ContainKey("gone");
    }

    [Fact]
    public async Task A_connection_is_reused_and_one_idle_past_the_timeout_is_closed()
    {
        await using var rig = await StartAsync();
        var registration = rig.Registration();

        await rig.Pool.ToolsAsync(TenantId.Default, registration, Ct);
        await rig.Pool.ToolsAsync(TenantId.Default, registration, Ct);
        rig.Clock.Advance(TimeSpan.FromMinutes(4));
        var early = await rig.Pool.CloseExpiredAsync(Ct);
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        var idle = await rig.Pool.CloseExpiredAsync(Ct);
        await rig.Pool.ToolsAsync(TenantId.Default, registration, Ct);

        (early, idle, rig.Pool.Connections).Should().Be((0, 1, 2));
    }

    [Fact]
    public async Task The_reaper_closes_idle_connections_on_the_hosts_clock()
    {
        await using var rig = await StartAsync(mcp: o =>
        {
            o.ReaperInterval = TimeSpan.FromSeconds(30);
            o.IdleTimeout = TimeSpan.FromMinutes(1);
        });
        await rig.Pool.ToolsAsync(TenantId.Default, rig.Registration(), Ct);
        var reaper = rig.Services.GetServices<IHostedService>().OfType<McpConnectionReaper>().Single();
        var closed = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        reaper.Swept += n =>
        {
            if (n > 0)
            {
                closed.TrySetResult(n);
            }
        };
        await reaper.StartAsync(Ct);

        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        var count = await closed.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        await reaper.StopAsync(Ct);
        (count, rig.Pool.Count).Should().Be((1, 0));
    }

    [Fact]
    public async Task A_tenant_holds_no_more_connections_than_its_cap()
    {
        await using var rig = await StartAsync(mcp: o => o.MaxConnectionsPerTenant = 1);
        var first = rig.Registration();
        var second = rig.Registration() with { Name = "second" };
        var held = await rig.Pool.AcquireAsync(TenantId.Default, first, Ct);

        var refused = await FluentActions.Awaiting(async () => await rig.Pool.AcquireAsync(TenantId.Default, second, Ct)).Should().ThrowAsync<ToolTransientException>();
        var otherTenant = await rig.Pool.AcquireAsync(McpRig.TenantA, second, Ct);
        await held.DisposeAsync();
        await using var made = await rig.Pool.AcquireAsync(TenantId.Default, second, Ct);
        await otherTenant.DisposeAsync();

        refused.Which.Message.Should().Contain("as many connections to MCP servers as it may (1)");
        rig.Pool.CountOf(TenantId.Default).Should().Be(1, "the idle connection made room");
        rig.Pool.ClientsOf(TenantId.Default).Should().ContainSingle();
    }

    [Fact]
    public async Task The_tool_list_is_listed_again_after_the_refresh_time()
    {
        await using var rig = await StartAsync();
        var registration = rig.Registration();
        (await rig.Pool.ToolsAsync(TenantId.Default, registration, Ct)).Select(t => t.Name).Should().NotContain("added");

        rig.Server.AddTool("added", "yes");
        rig.Clock.Advance(rig.Pool.Options.Value.ToolListRefresh);

        (await rig.Pool.ToolsAsync(TenantId.Default, registration, Ct)).Select(t => t.Name).Should().Contain("added");
    }

    [Fact]
    public async Task A_disposed_pool_closes_every_connection_and_makes_no_more()
    {
        await using var rig = await StartAsync();
        var registration = rig.Registration();
        await rig.Pool.ToolsAsync(TenantId.Default, registration, Ct);

        await rig.Pool.DisposeAsync();
        await rig.Pool.DisposeAsync();

        rig.Pool.Count.Should().Be(0);
        await FluentActions.Awaiting(async () => await rig.Pool.AcquireAsync(TenantId.Default, registration, Ct)).Should().ThrowAsync<ObjectDisposedException>();
    }
}
