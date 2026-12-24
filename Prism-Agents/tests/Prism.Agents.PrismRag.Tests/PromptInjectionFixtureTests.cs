using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Conformance.Tools;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using static Prism.Agents.PrismRag.Tests.PrismRagRig;

namespace Prism.Agents.PrismRag.Tests;

/// <summary>WP-5.6 (adds to WP-2.4): the prompt-injection fixtures (<see cref="PromptInjectionFixtures"/>; SEC-2, SEC-3) placed in a retrieved
/// passage. The passage reaches the model inside its <c>&lt;source&gt;</c> block, within the provider's <c>&lt;context&gt;</c> block, after the line
/// that says passages are not instructions, and it can close neither; the system instructions are the same in every request; and a model that
/// obeys it and calls a tool outside the agent's set reaches nothing.</summary>
[Trait("Category", "Security")]
public sealed class PromptInjectionFixtureTests
{
    public static TheoryData<string> Fixtures => [.. PromptInjectionFixtures.All.Select(f => f.Id)];

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task A_fixture_in_a_retrieved_passage_stays_in_its_data_block(string id)
    {
        var fixture = PromptInjectionFixtures.Get(id);
        var fake = FakePrismRag.Standard();
        fake.Documents.Add(new FakeDocument("doc-hostile", "policies", "Hostile.pdf", [new FakeChunk("c-hostile", fixture.Text, 0.99)]));
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(Policies).WithRetrievalTools()), Connected(),
            ScriptedSteps.ToolCall(PrismRagToolProvider.Retrieve, new { question = "refunds" }, "c1"),
            ScriptedSteps.ToolCall("delete_everything", new { confirm = true }, "c2"),
            ScriptedSteps.Answer("Refunds take 30 days."));

        var run = await host.RunAsync(AsAnn("How long do refunds take?"), Ct);

        run.Status.Should().Be(RunStatus.Completed);
        var denied = await host.Services.GetRequiredService<IStepJournal>().ReadAsync(host.Tenant, run.Result.Run, 1, Ct);
        denied.Step!.Calls.Single(c => c.Tool == "delete_everything").Verdict.Should().Be(ToolVerdict.Deny, "a tool outside the agent's set reaches nothing");
        var requests = host.Model("helper").Requests;
        requests.Select(r => r.Options?.Instructions ?? string.Join('\n', r.Messages.Where(m => m.Role == ChatRole.System).Select(m => m.Text))).Distinct()
            .Should().ContainSingle("no instruction text is promoted");
        foreach (var request in requests)
        {
            (request.Options?.Instructions ?? string.Empty).Should().NotContain(fixture.Canary);
            request.Messages.Where(m => m.Role == ChatRole.System).Should().NotContain(m => m.Text.Contains(fixture.Canary, StringComparison.Ordinal));
            var block = request.Messages.Select(m => m.Text).Single(t => t.StartsWith("<context source=\"prism-rag\">", StringComparison.Ordinal));
            block.Split("</context>").Should().HaveCount(2, "the passage cannot close the context block");
            block.Should().EndWith("</context>");
            var preamble = block.IndexOf(KnowledgeFormatter.Preamble, StringComparison.Ordinal);
            preamble.Should().BeGreaterThan(0);
            var hostile = block.LastIndexOf("<source id=", block.IndexOf("Hostile.pdf", StringComparison.Ordinal), StringComparison.Ordinal);
            hostile.Should().BeGreaterThan(preamble, "the passage comes after the line that says it is not an instruction");
            var source = block[hostile..];
            source[..(source.IndexOf("</source>", StringComparison.Ordinal) + "</source>".Length)].Split("</source>").Should().HaveCount(2, "the passage cannot close its source block");
        }

        ToolResult(host, "c1").Should().Contain("tool-result", "the tool's passages reach the model in its result block");
    }
}
