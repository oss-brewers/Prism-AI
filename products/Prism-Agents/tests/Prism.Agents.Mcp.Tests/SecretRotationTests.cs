using static Prism.Agents.Mcp.Tests.McpRig;
using static Prism.Agents.Mcp.Tests.TenantResourceIsolationTests;

namespace Prism.Agents.Mcp.Tests;

/// <summary>WP-2.7, SEC-12: a rotated credential of an MCP server takes effect without a restart (design 06, section 7). A connection lives no
/// longer than <c>Prism:Agents:Secrets:MaxAge</c>: after it, the next call connects with the credential of the moment, and the connection made
/// with the old one is closed, at once when it is idle and when its last call ends otherwise. Joins the class of WP-3.7.</summary>
[Trait("Category", "Component")]
public sealed class SecretRotationTests
{
    [Fact]
    public async Task A_rotated_credential_is_used_after_the_maximum_age_with_no_restart()
    {
        await using var rig = await StartAsync(agents: o => o.Secrets.MaxAge = TimeSpan.FromMinutes(5));
        var header = await rig.FunctionAsync(await rig.ProviderAsync(), "test__header");
        var first = Text(await rig.InvokeAsync(header));

        rig.Secrets.Set("default", "mcp-token", "Bearer rotated-token-91aa");
        var beforeAge = Text(await rig.InvokeAsync(header));
        rig.Clock.Advance(TimeSpan.FromMinutes(5));
        var afterAge = Text(await rig.InvokeAsync(header));

        first.Should().Be("Bearer default-token-7c1f");
        beforeAge.Should().Be("Bearer default-token-7c1f", "a connection is kept until the maximum age");
        afterAge.Should().Be("Bearer rotated-token-91aa");
    }

    [Fact]
    public async Task A_connection_made_with_the_old_credential_is_closed()
    {
        await using var rig = await StartAsync(agents: o => o.Secrets.MaxAge = TimeSpan.FromMinutes(5));
        var header = await rig.FunctionAsync(await rig.ProviderAsync(), "test__header");
        var old = rig.Pool.ClientsOf(Tenancy.TenantId.Default).Single();

        rig.Secrets.Set("default", "mcp-token", "Bearer rotated-token-91aa");
        rig.Clock.Advance(TimeSpan.FromMinutes(5));
        await rig.InvokeAsync(header);

        rig.Pool.ClientsOf(Tenancy.TenantId.Default).Should().ContainSingle().Which.Should().NotBeSameAs(old);
        rig.Clock.Advance(TimeSpan.FromMinutes(5));
        (await rig.Pool.CloseExpiredAsync(Ct)).Should().Be(1, "the reaper closes a connection that reached the age");
        rig.Pool.Count.Should().Be(0);
    }

    [Fact]
    public async Task A_connection_in_use_at_the_maximum_age_is_closed_when_its_last_call_ends()
    {
        await using var rig = await StartAsync(agents: o => o.Secrets.MaxAge = TimeSpan.FromMinutes(5));
        var registration = rig.Registration();
        await rig.ProviderAsync(registration);
        var lease = await rig.Pool.AcquireAsync(Tenancy.TenantId.Default, registration, Ct);

        rig.Clock.Advance(TimeSpan.FromMinutes(5));
        var closedWhileUsed = await rig.Pool.CloseExpiredAsync(Ct);
        await lease.DisposeAsync();

        closedWhileUsed.Should().Be(0, "a call in flight keeps its connection");
        rig.Pool.Count.Should().Be(0, "the connection closes when its last call ends");
    }
}
