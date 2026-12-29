using PrismRag.AI.Agents;
using PrismRag.Infrastructure.Http;

namespace PrismRag.AI.Tests.Agents;

/// <summary>Which MCP servers a host may reach or start (NFR-SEC-010): no private address, and no command, the operator did not allow.</summary>
[Trait("Category", "Unit")]
public sealed class McpUrlPolicyTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static McpOptions Stdio(bool allowed, params string[] commands)
    {
        var options = new McpOptions { AllowStdio = allowed };
        foreach (var command in commands)
        {
            options.StdioCommands.Add(command);
        }

        return options;
    }

    [Fact]
    public void A_command__is_started_only_where_processes_are_allowed_and_it_is_listed()
    {
        McpUrlPolicy.StdioProblem("npx", Stdio(allowed: false, "npx")).Should().Be("MCP servers started as processes are not allowed on this host: the operator sets Prism:Rag:Agents:Mcp:AllowStdio.");
        McpUrlPolicy.StdioProblem("npx", Stdio(allowed: true, "uvx", "npx")).Should().BeNull();
        McpUrlPolicy.StdioProblem("NPX", Stdio(allowed: true, "npx")).Should().Be("The command 'NPX' is not one the operator lists in Prism:Rag:Agents:Mcp:StdioCommands.");
        McpUrlPolicy.StdioProblem("sh", Stdio(allowed: true, "npx")).Should().NotBeNull();
        McpUrlPolicy.StdioProblem("npx", Stdio(allowed: true)).Should().NotBeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void No_command__is_never_allowed__even_when_the_list_has_an_empty_one(string? command)
    {
        McpUrlPolicy.StdioProblem(command, Stdio(allowed: true, "", " ")).Should().NotBeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("/relative")]
    [InlineData("ftp://93.184.216.34/mcp")]
    [InlineData("file:///etc/passwd")]
    public async Task An_address__is_absolute_and_http_or_https(string? address)
    {
        var url = address is null ? null : new Uri(address, UriKind.RelativeOrAbsolute);

        (await McpUrlPolicy.UrlProblemAsync(url, new OutboundHttpOptions { AllowPrivateNetworks = true }, Cancellation)).Should().Be("An MCP server's address is an absolute http or https address.");
    }

    [Theory]
    [InlineData("http://93.184.216.34/mcp")]
    [InlineData("https://93.184.216.34/mcp")]
    public async Task A_public_address__may_be_used(string address)
    {
        (await McpUrlPolicy.UrlProblemAsync(new Uri(address), new OutboundHttpOptions(), Cancellation)).Should().BeNull();
    }

    [Theory]
    [InlineData("http://127.0.0.1:8080/mcp", "127.0.0.1")]
    [InlineData("http://10.1.2.3/mcp", "10.1.2.3")]
    [InlineData("http://169.254.169.254/latest/meta-data", "169.254.169.254")]
    [InlineData("http://[::1]/mcp", "[::1]")]
    [InlineData("http://localhost/mcp", "localhost")]
    public async Task A_private_address__is_refused__unless_the_operator_allows_the_host_or_all_of_them(string address, string host)
    {
        var url = new Uri(address);
        var named = new OutboundHttpOptions();
        named.AllowedHosts.Add("other.example");
        named.AllowedHosts.Add(host.ToUpperInvariant());
        var another = new OutboundHttpOptions();
        another.AllowedHosts.Add("other.example");

        (await McpUrlPolicy.UrlProblemAsync(url, new OutboundHttpOptions(), Cancellation)).Should().Be($"'{url.Host}' is a private address, which an MCP server may not be at unless the operator adds it to {OutboundHttpOptions.Section}:AllowedHosts.");
        (await McpUrlPolicy.UrlProblemAsync(url, another, Cancellation)).Should().NotBeNull();
        (await McpUrlPolicy.UrlProblemAsync(url, named, Cancellation)).Should().BeNull();
        (await McpUrlPolicy.UrlProblemAsync(url, new OutboundHttpOptions { AllowPrivateNetworks = true }, Cancellation)).Should().BeNull();
    }

    [Fact]
    public async Task A_host_that_does_not_resolve__is_refused_by_name()
    {
        (await McpUrlPolicy.UrlProblemAsync(new Uri("http://no-such-host.invalid/"), new OutboundHttpOptions(), Cancellation)).Should().Be("The host 'no-such-host.invalid' cannot be resolved.");
    }

    [Fact]
    public void The_transports__are_three()
    {
        McpTransports.All.Should().BeEquivalentTo("http", "sse", "stdio");
    }
}
