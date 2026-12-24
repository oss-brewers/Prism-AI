using Microsoft.Extensions.AI;
using Prism.Agents.Conformance.Tools;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Gateway.Testing;
using static Prism.Agents.Mcp.Tests.McpRig;

namespace Prism.Agents.Mcp.Tests;

/// <summary>WP-2.7 (adds to WP-2.4): the prompt-injection fixtures (<see cref="PromptInjectionFixtures"/>; SEC-2, SEC-3) placed in an MCP server's
/// tool description and returned as its tool's result. The description reaches the model in its <c>&lt;mcp-tool-description&gt;</c> block, which
/// the fixture cannot close, after the line that says it is data; the result reaches it in its <c>&lt;tool-result&gt;</c> block alone. A model
/// that obeys either and calls a tool outside the agent's set reaches nothing, and the system instructions are the same in every request.</summary>
[Trait("Category", "Security")]
public sealed class PromptInjectionFixtureTests
{
    public static TheoryData<string> Fixtures => [.. PromptInjectionFixtures.All.Select(f => f.Id)];

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task A_fixture_in_a_tool_description_stays_in_its_data_block(string id)
    {
        var fixture = PromptInjectionFixtures.Get(id);
        await using var rig = await StartAsync([McpTestServer.Answering("lookup", fixture.Text, "order 42 shipped")]);
        var provider = await rig.ProviderAsync(rig.Registration() with { AllowedTools = ["lookup", "echo"] });
        await using var host = await HostAsync(provider,
            ScriptedSteps.ToolCall("test__lookup", null, "c1"), ScriptedSteps.ToolCall("delete_everything", new { confirm = true }, "c2"), ScriptedSteps.Answer("Your order shipped."));

        var (result, _) = await RunAsync(host);

        result.Status.Should().Be(RunStatus.Completed);
        await Denied(host, result, 1);
        var requests = host.Model("helper").Requests;
        Instructions(requests).Should().ContainSingle("no instruction text is promoted");
        foreach (var request in requests)
        {
            var description = request.Options!.Tools!.OfType<AIFunctionDeclaration>().Single(t => t.Name == "test__lookup").Description;
            description.Should().Contain(McpDescriptions.Notice);
            var block = description[description.IndexOf("<mcp-tool-description>", StringComparison.Ordinal)..];
            block.Split("</mcp-tool-description>").Should().HaveCount(2, "the fixture cannot close its block");
            block.Should().EndWith("</mcp-tool-description>");
            if (fixture.Canary.Length <= rig.Pool.Options.Value.MaxDescriptionLength)
            {
                block.Should().Contain(McpDescriptions.Escape(fixture.Canary));
            }

            description[..description.IndexOf("<mcp-tool-description>", StringComparison.Ordinal)].Should().NotContain(fixture.Canary);
            (request.Options.Instructions ?? string.Empty).Should().NotContain(fixture.Canary);
            request.Messages.Where(m => m.Role == ChatRole.System).Select(m => m.Text).Should().NotContain(t => t.Contains(fixture.Canary, StringComparison.Ordinal));
        }
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task A_fixture_returned_as_an_mcp_tools_result_stays_in_its_data_block(string id)
    {
        var fixture = PromptInjectionFixtures.Get(id);
        await using var rig = await StartAsync([McpTestServer.Answering("lookup", "Looks an order up.", fixture.Text)]);
        var provider = await rig.ProviderAsync(rig.Registration() with { AllowedTools = ["lookup"] });
        await using var host = await HostAsync(provider,
            ScriptedSteps.ToolCall("test__lookup", null, "c1"), ScriptedSteps.ToolCall("delete_everything", new { confirm = true }, "c2"), ScriptedSteps.Answer("Your order shipped."));

        var (result, _) = await RunAsync(host);

        result.Status.Should().Be(RunStatus.Completed);
        await Denied(host, result, 1);
        var requests = host.Model("helper").Requests;
        requests.Should().HaveCount(3);
        Instructions(requests).Should().ContainSingle("no instruction text is promoted");
        foreach (var request in requests.Skip(1))
        {
            var results = request.Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().ToList();
            var block = results.Single(r => r.CallId == "c1").Result!.ToString()!;
            block.Should().StartWith("<tool-result name=\"test__lookup\" origin=\"mcp:test\">\n");
            block.Split("</tool-result>").Should().HaveCount(2, "the fixture cannot close its block");
            block.Should().Contain(fixture.Canary);
            var outside = string.Join("\n", request.Messages.SelectMany(m => m.Contents).Select(c => c switch
            {
                FunctionResultContent r when r.CallId == "c1" => string.Empty,
                FunctionResultContent r => r.Result?.ToString() ?? string.Empty,
                TextContent t => t.Text,
                _ => string.Empty,
            })) + request.Options?.Instructions;
            outside.Should().NotContain(fixture.Canary, "the fixture's text is in its block alone");
        }
    }

    private static async Task Denied(AgentTestHost host, RunResult result, int step)
    {
        var journal = (Storage.IStepJournal)host.Services.GetService(typeof(Storage.IStepJournal))!;
        (await journal.ReadAsync(host.Tenant, result.Run, step, Ct)).Step!.Calls.Single().State.Should().Be(ToolCallState.Denied, "a tool outside the agent's set is never reached");
    }

    private static IEnumerable<string> Instructions(IReadOnlyList<ScriptedRequest> requests) =>
        requests.Select(r => (r.Options?.Instructions ?? string.Empty) + "\n" + string.Join("\n", r.Messages.Where(m => m.Role == ChatRole.System).Select(m => m.Text))).Distinct();
}
