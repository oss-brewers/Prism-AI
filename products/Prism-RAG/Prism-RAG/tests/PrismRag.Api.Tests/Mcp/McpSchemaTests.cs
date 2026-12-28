using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using NSubstitute;
using PrismRag.Server.Mcp;
using PrismRag.Knowledge.Contracts;
using PrismRag.Retrieval.Contracts;

namespace PrismRag.Api.Tests.Mcp;

/// <summary>
/// The MCP tools' names, descriptions and input schemas (WP-8.8; product document 05, section 6) against the published
/// snapshot, <c>Mcp/tools.snapshot.json</c>: a change to a tool's contract shows here first, and the snapshot is changed
/// with it on purpose; the test writes what it found beside the snapshot in its output, as <c>tools.snapshot.json.received</c>.
/// </summary>
[Trait("Category", "Unit")]
public sealed class McpSchemaTests
{
    private static readonly JsonSerializerOptions _indented = new() { WriteIndented = true };

    public static string Snapshot => Path.Combine(AppContext.BaseDirectory, "Mcp", "tools.snapshot.json");

    [Fact]
    public void The_tools__match_the_published_contract()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Substitute.For<IKnowledgeBrowser>());
        services.AddSingleton(Substitute.For<IRetrievalService>());
        services.AddSingleton(Substitute.For<IDatasetCatalog>());
        services.AddSingleton(Substitute.For<IChunkReader>());
        services.AddSingleton(Substitute.For<IChunkStore>());
        services.AddMcpServer().WithTools<McpTools>();
        using var provider = services.BuildServiceProvider();

        var tools = new JsonArray([.. provider.GetServices<McpServerTool>().OrderBy(tool => tool.ProtocolTool.Name, StringComparer.Ordinal).Select(tool => (JsonNode)new JsonObject
        {
            ["name"] = tool.ProtocolTool.Name,
            ["description"] = tool.ProtocolTool.Description,
            ["inputSchema"] = JsonNode.Parse(tool.ProtocolTool.InputSchema.GetRawText()),
        })]);
        var actual = tools.ToJsonString(_indented).ReplaceLineEndings("\n");
        File.WriteAllText(Snapshot + ".received", actual);

        File.Exists(Snapshot).Should().BeTrue($"the snapshot is published; it would read:\n{actual}");
        JsonNode.DeepEquals(JsonNode.Parse(File.ReadAllText(Snapshot)), tools).Should().BeTrue($"the tools keep to the published snapshot; they would read:\n{actual}");
    }
}
