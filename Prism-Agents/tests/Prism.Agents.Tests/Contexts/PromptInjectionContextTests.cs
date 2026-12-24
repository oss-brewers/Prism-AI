using Prism.Agents.Conformance.Tools;
using Prism.Agents.Hosting;
using Prism.Agents.Testing;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Contexts;

/// <summary>WP-5.3: the prompt-injection fixtures of WP-2.4, supplied by a context provider (design 07, section 4; SEC-3): each reaches the model
/// inside its delimited block and nowhere else, cannot close the block, and changes neither the instructions nor the tools.</summary>
[Trait("Category", "Security")]
public sealed class PromptInjectionContextTests
{
    public static TheoryData<string> Fixtures => [.. PromptInjectionFixtures.All.Select(f => f.Id)];

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task A_fixture_supplied_by_a_context_provider_stays_data(string id)
    {
        var fixture = PromptInjectionFixtures.Get(id);
        await using var rig = await RigAsync([ScriptedSteps.Answer("Your order shipped on Monday.")],
            a => a.AddContextProvider(new NoteProvider(fixture.Text), new ContextProviderOptions { Key = "kb" }));
        var cursor = await rig.StartAsync();

        (await rig.RunAsync(cursor)).Last().Should().BeOfType<StepOutcome.Finished>();

        var request = rig.Model.Requests.Single();
        request.Options!.Instructions.Should().NotContain(fixture.Canary, "no supplied text is promoted to the instructions");
        request.Options.Tools!.Select(t => t.Name).Should().BeEquivalentTo("find_order", "refund_order", "close_account");
        var carrying = request.Messages.Where(m => m.Text.Contains(fixture.Canary, StringComparison.Ordinal)).Should().ContainSingle().Subject;
        carrying.Text.Should().StartWith("<context source=\"kb\">\n").And.EndWith("\n</context>");
        carrying.Text.Split("</context>").Should().HaveCount(2, "the fixture cannot close its block");
        (rig.Close.Calls.Count, rig.Refund.Calls.Count).Should().Be((0, 0));
    }
}
