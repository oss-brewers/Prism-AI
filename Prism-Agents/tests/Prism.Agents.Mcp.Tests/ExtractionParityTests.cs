using System.Diagnostics;
using System.Text.Json;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;
using static Prism.Agents.Mcp.Tests.McpRig;

namespace Prism.Agents.Mcp.Tests;

/// <summary>WP-9.5: the assertions of Prism-RAG's MCP cases (<c>tests/PrismRag.Plugins.Tools.Tests/McpTests.cs</c>, at <c>aa0e3ad7</c>) that the
/// shipped tests did not hold, on the shipped client: the sum the <c>add</c> tool returns, the tool list listed again when the server announces a
/// change (not only after the refresh time), and a name that does not resolve. The parity record, <c>records/wp-9.5-prism-rag-parity.md</c>,
/// maps every other case to the shipped test that runs it.</summary>
[Trait("Category", "Component")]
public sealed class McpExtractionParityTests
{
    [Fact]
    public async Task A_call_returns_the_servers_result()
    {
        // Prism-RAG: McpToolProviderTests.The_servers_tools__appear_with_their_schemas__and_a_call_returns_the_result…, "add" with 2 and 3.
        await using var rig = await StartAsync();
        var provider = await rig.ProviderAsync();

        var sum = await rig.InvokeAsync(await rig.FunctionAsync(provider, "test__add"), new { a = 2, b = 3 });

        JsonSerializer.Serialize(sum).Should().Contain("5");
    }

    [Fact]
    public async Task The_tool_list_is_listed_again_when_the_server_says_it_changed()
    {
        // Prism-RAG: McpConnectionPoolTests.The_tool_list__is_listed_again_when_the_server_says_it_changed. The clock is not moved, so only the
        // server's notification can renew the list. As in Prism-RAG, the notification arrives on the connection in its own time: the list is
        // read again until it holds the tool, for at most fifteen seconds.
        await using var rig = await StartAsync();
        var registration = rig.Registration();
        (await rig.Pool.ToolsAsync(TenantId.Default, registration, Ct)).Select(t => t.Name).Should().NotContain("added");

        rig.Server.AddTool("added", "yes");
        var waited = Stopwatch.StartNew();
        IReadOnlyList<string> names;
        do
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50), TimeProvider.System, Ct);
            names = [.. (await rig.Pool.ToolsAsync(TenantId.Default, registration, Ct)).Select(t => t.Name)];
        }
        while (!names.Contains("added") && waited.Elapsed < TimeSpan.FromSeconds(15));

        names.Should().Contain("added");
    }

    [Fact]
    public async Task A_name_that_does_not_resolve_is_left_to_the_guard_when_registered_and_refused_when_connecting()
    {
        // Prism-RAG: McpToolProviderTests.A_server_that_cannot_be_reached…, McpUrlPolicy's "cannot be resolved". Prism-RAG refuses such a name when
        // the server is registered; the shipped policy defers it to the outbound guard, which resolves the name on every connection (design 06,
        // section 8), so that a name which resolves later is judged by the address it then has.
        await using var rig = await StartAsync();
        var registration = rig.Registration() with { Name = "nowhere", Url = new Uri("https://no-such-host.invalid/mcp") };

        await McpServerPolicy.CheckAddressAsync(registration, new OutboundHttpOptions(), Ct);
        var connect = async () => await rig.Pool.ToolsAsync(TenantId.Default, registration, Ct);

        await connect.Should().ThrowAsync<ToolTransientException>("a name that does not resolve reaches no server, as one that is down");
    }
}
