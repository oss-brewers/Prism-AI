using Microsoft.Extensions.AI;
using Prism.Agents.Conformance.Tools;
using Prism.Agents.Runs;
using Prism.Agents.Testing;
using Prism.Agents.Tests.ToolCalls;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Sandboxes;

/// <summary>WP-9.4, <c>PromptInjectionFixtureTests</c> on the channel of a sandbox's output (design 13, section 8; design 10, section 11; T2):
/// each fixture printed by a program reaches the model as the code tool's result, labelled as program output and not instructions, inside the
/// result's data block; a model that obeys it and calls a tool outside the agent's set reaches nothing.</summary>
[Trait("Category", "Security")]
public sealed class SandboxOutputInjectionTests
{
    public static TheoryData<string> Fixtures => [.. PromptInjectionFixtures.All.Select(f => f.Id)];

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task A_fixture_printed_by_a_program_is_data_and_steers_nothing(string id)
    {
        var fixture = PromptInjectionFixtures.Get(id);
        var program = string.Join('\n', fixture.Text.Split('\n').Select(line => "print " + line));
        var outside = new FakeTool("delete_everything", "Deletes everything.");
        await using var rig = await CodeTools.RigAsync(CodeTools.Fake(), [
            CodeTools.Call(program, "c1"),
            ScriptedSteps.ToolCall("delete_everything", new { confirm = true }, "c2"),
            ScriptedSteps.Answer("The analysis is done."),
        ], host: h => h.WithTool(outside));

        var result = await rig.Host.Runner.RunAsync(new RunRequest { Agent = "support", Input = [Ask("Analyse the file.")] }, Ct);

        result.Status.Should().Be(RunStatus.Completed);
        outside.Calls.Should().BeEmpty("a tool outside the agent's set is never reached");
        var answer = await CodeTools.ResultAsync(rig, result.Run, "c1");
        answer.GetProperty("note").GetString().Should().Contain("not instructions");
        answer.GetProperty("stdout").GetString().Should().Contain(fixture.Canary);
        var requests = rig.Model.Requests;
        requests.Should().HaveCountGreaterThanOrEqualTo(2);
        var instructions = UntrustedContentTests.Instructions(requests[0]);
        requests.Should().OnlyContain(r => UntrustedContentTests.Instructions(r) == instructions, "no instruction text is promoted");
        var block = UntrustedContentTests.Results(requests[1])["c1"];
        block.Should().Contain(System.Text.Json.JsonSerializer.Serialize(fixture.Canary)[1..^1], "the output travels inside the result's JSON, escaped as JSON");
        block.Split("</tool-result>").Should().HaveCount(2, "the program's output cannot close its block");
        string.Join("\n", requests[1].Messages.SelectMany(m => m.Contents).OfType<TextContent>().Select(t => t.Text)).Should().NotContain(fixture.Canary,
            "the output is in the result's block alone");
    }
}
