using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;
using static Prism.Agents.Mcp.Tests.McpRig;

namespace Prism.Agents.Mcp.Tests;

/// <summary>WP-9.4, findings R-16, R-17 and R-18 for the MCP client: a stdio server starts with a minimal environment and only the secrets its
/// registration names; plain http is a registration's own opt-in, to its own host, and the log names it; and a server on a private address is
/// reached through the allow-list of the purpose <c>mcp</c>, which no other purpose's client shares.</summary>
public sealed class McpTransportSecurityTests
{
    private static readonly string[] Minimal = OperatingSystem.IsWindows() ? ["PATH", "PATHEXT", "SYSTEMROOT", "SYSTEMDRIVE", "TEMP", "USERPROFILE"] : ["PATH", "HOME"];

    [Fact]
    public async Task A_stdio_server_starts_with_a_minimal_environment_and_the_secrets_its_registration_names_and_nothing_else_of_the_hosts()
    {
        await using var rig = await StartAsync();
        rig.Secrets.Set(TenantA.Value, "orders-db", "postgres://orders:s3cret-db-value@db/orders");
        var connector = new McpClientConnector(rig.Services, Options.Create(new McpOptions { AllowStdio = true, StdioCommands = ["node"] }),
            rig.Services.GetRequiredService<IOptions<PrismAgentsOptions>>());
        var stdio = new McpServerRegistration
        {
            Name = "local",
            Transport = McpTransportKind.Stdio,
            Command = "node",
            Arguments = ["server.js"],
            DefaultRisk = ToolRisk.ReadOnly,
            Environment = new Dictionary<string, string> { ["ORDERS_DB"] = "orders-db" },
        };

        var started = await connector.StdioOptionsAsync(TenantA, stdio, Ct);

        started.InheritEnvironmentVariables.Should().BeFalse("the server inherits nothing of the host's environment (R-17)");
        started.EnvironmentVariables.Should().NotBeNull();
        started.EnvironmentVariables!.Keys.Should().OnlyContain(k => Minimal.Contains(k, StringComparer.OrdinalIgnoreCase) || k == "ORDERS_DB");
        started.EnvironmentVariables.Should().ContainKey("PATH", "a process needs PATH to find what it runs");
        started.EnvironmentVariables["ORDERS_DB"].Should().Be("postgres://orders:s3cret-db-value@db/orders", "a variable is the secret its registration names, fetched in the tenant's scope");
        rig.Secrets.Reads.Should().Contain((TenantA.Value, "orders-db"));
        (started.Command, started.Arguments!.Single()).Should().Be(("node", "server.js"));
        McpClientConnector.MinimalEnvironment().Keys.Should().OnlyContain(k => Minimal.Contains(k, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_stdio_server_that_is_not_allowed_is_refused_before_any_secret_is_read()
    {
        await using var rig = await StartAsync();
        var connector = new McpClientConnector(rig.Services, Options.Create(new McpOptions()), rig.Services.GetRequiredService<IOptions<PrismAgentsOptions>>());
        var stdio = new McpServerRegistration
        {
            Name = "local",
            Transport = McpTransportKind.Stdio,
            Command = "node",
            DefaultRisk = ToolRisk.ReadOnly,
            Environment = new Dictionary<string, string> { ["ORDERS_DB"] = "orders-db" },
        };

        await FluentActions.Awaiting(() => connector.StdioOptionsAsync(TenantA, stdio, Ct)).Should().ThrowAsync<PermanentPortException>();
        rig.Secrets.Reads.Should().NotContain(r => r.Name == "orders-db");
    }

    [Fact]
    public void An_environment_and_a_plain_http_opt_in_are_checked_with_their_settings()
    {
        var http = new McpServerRegistration
        {
            Name = "web",
            Transport = McpTransportKind.StreamableHttp,
            Url = new Uri("https://mcp.example.com/mcp"),
            DefaultRisk = ToolRisk.ReadOnly,
            Environment = new Dictionary<string, string> { ["TOKEN"] = "token" },
        };
        var stdio = new McpServerRegistration
        {
            Name = "local",
            Transport = McpTransportKind.Stdio,
            Command = "node",
            DefaultRisk = ToolRisk.ReadOnly,
            AllowPlainHttp = true,
            Environment = new Dictionary<string, string> { ["1BAD"] = "token", ["GOOD"] = " " },
        };
        var allowed = new McpOptions { AllowStdio = true, StdioCommands = ["node"] };

        McpServerPolicy.Problems(http, allowed).Select(p => p.Setting).Should().Equal("Prism:Agents:Mcp:Servers:web:Environment:TOKEN");
        McpServerPolicy.Problems(stdio, allowed).Select(p => p.Setting).Should().BeEquivalentTo(
            "Prism:Agents:Mcp:Servers:local:Environment:1BAD", "Prism:Agents:Mcp:Servers:local:Environment:GOOD", "Prism:Agents:Mcp:Servers:local:AllowPlainHttp");
        McpServerPolicy.Problems(stdio with { AllowPlainHttp = false, Environment = new Dictionary<string, string> { ["ORDERS_DB"] = "orders-db" } }, allowed).Should().BeEmpty();
        McpServerPolicy.Problems(http with { Environment = new Dictionary<string, string>(), AllowPlainHttp = true }, allowed).Should().BeEmpty();
    }

    [Fact]
    public async Task A_registration_that_allows_plain_http_reaches_its_server_where_TLS_is_required_and_the_log_names_it()
    {
        await using var rig = await StartAsync(agents: o => o.Http.Outbound.RequireTls = true);

        var refused = await FluentActions.Awaiting(() => rig.ProviderAsync(rig.Registration())).Should().ThrowAsync<OutboundBlockedException>();
        var provider = await rig.ProviderAsync(rig.Registration() with { AllowPlainHttp = true });
        var result = await rig.InvokeAsync(await rig.FunctionAsync(provider, "test__echo"), new { text = "over plain http" });

        refused.Which.Reason.Should().Be(OutboundBlockReason.TlsRequired, "without its own setting a server needs TLS");
        provider.Describe().Should().NotBeEmpty();
        result!.ToString().Should().Contain("over plain http");
        rig.Log.Lines.Should().ContainSingle(l => l.Contains("Warning", StringComparison.Ordinal) && l.Contains("The MCP server 'test'", StringComparison.Ordinal)
            && l.Contains("uses plain text", StringComparison.Ordinal) && l.Contains(rig.Server.Endpoint.GetLeftPart(UriPartial.Authority), StringComparison.Ordinal));
        using var other = rig.Services.GetRequiredService<IGuardedHttpClientFactory>().CreateClient("http_fetch");
        var fetch = await FluentActions.Awaiting(() => other.GetAsync(rig.Server.Endpoint, Ct)).Should().ThrowAsync<OutboundBlockedException>();
        fetch.Which.Reason.Should().Be(OutboundBlockReason.TlsRequired, "the opt-in is the registration's, and no other client of the guard gains plain http");
    }

    [Fact]
    public async Task A_server_on_a_private_address_is_reached_through_the_mcp_purposes_allow_list_which_http_fetch_does_not_share()
    {
        await using var rig = await StartAsync(agents: o =>
        {
            o.Http.Outbound.AllowedHosts.Clear();
            o.Http.Outbound.AllowedHostsByPurpose["mcp"] = ["127.0.0.1"];
        });

        var provider = await rig.ProviderAsync();
        using var fetch = rig.Services.GetRequiredService<IGuardedHttpClientFactory>().CreateClient("http_fetch");
        var refused = await FluentActions.Awaiting(() => fetch.GetAsync(rig.Server.Endpoint, Ct)).Should().ThrowAsync<OutboundBlockedException>();

        provider.Describe().Should().NotBeEmpty("the mcp purpose may reach the loopback server");
        refused.Which.Reason.Should().Be(OutboundBlockReason.Address, "http_fetch may not reach a host listed for mcp alone (R-18)");
        var outbound = new OutboundHttpOptions { AllowedHostsByPurpose = { ["mcp"] = ["192.168.1.4"] } };
        await McpServerPolicy.CheckAddressAsync(Http("https://192.168.1.4/mcp"), outbound, Ct);
        await FluentActions.Awaiting(() => McpServerPolicy.CheckAddressAsync(Http("https://192.168.1.4/mcp"), new OutboundHttpOptions { AllowedHostsByPurpose = { ["sandbox"] = ["192.168.1.4"] } }, Ct))
            .Should().ThrowAsync<OutboundBlockedException>("a host listed for another purpose is not the MCP server's");
        await FluentActions.Awaiting(() => McpServerPolicy.CheckAddressAsync(Http("http://8.8.8.8/mcp"), new OutboundHttpOptions(), Ct)).Should().ThrowAsync<OutboundBlockedException>();
        await McpServerPolicy.CheckAddressAsync(Http("http://8.8.8.8/mcp") with { AllowPlainHttp = true }, new OutboundHttpOptions(), Ct);
    }

    private static McpServerRegistration Http(string url) => new() { Name = "web", Transport = McpTransportKind.StreamableHttp, Url = new Uri(url), DefaultRisk = ToolRisk.ReadOnly };
}
