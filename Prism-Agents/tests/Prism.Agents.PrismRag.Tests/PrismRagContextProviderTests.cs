using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using static Prism.Agents.PrismRag.Tests.PrismRagRig;

namespace Prism.Agents.PrismRag.Tests;

/// <summary>WP-5.6: the retrieval provider (design 07, section 6.4; CTX-2, CTX-3). Passages for the user's latest message reach the model as one
/// delimited block of data, within the passage budget, numbered for citing; the journal keeps them, so a replayed or later step retrieves
/// nothing again.</summary>
[Trait("Category", "Component")]
public sealed class PrismRagContextProviderTests
{
    [Fact]
    public async Task Passages_for_the_latest_message_reach_the_model_delimited_and_numbered()
    {
        var fake = FakePrismRag.Standard();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(Policies)), Connected(), ScriptedSteps.Answer("Refunds take 30 days [1]."));

        var run = await host.RunAsync(AsAnn("How long do refunds take?"), Ct);

        run.Status.Should().Be(RunStatus.Completed);
        var block = KnowledgeBlock(host);
        block.Should().NotBeNull();
        block!.Should().EndWith("</context>").And.Contain(KnowledgeFormatter.Preamble).And.Contain(PrismRagRetrievalOptions.DefaultCitationInstruction);
        block.Should().Contain("<source id=\"1\" document=\"Refund policy.pdf\" page=\"2\">\nRefunds are paid within 30 days.\n</source>");
        block.IndexOf("id=\"1\"", StringComparison.Ordinal).Should().BeLessThan(block.IndexOf("id=\"2\"", StringComparison.Ordinal), "Prism-RAG's order is kept");
        host.Model("helper").Requests[0].Messages[0].Text.Should().Be("How long do refunds take?", "the block comes after the user's message, as data");
        var request = fake.RequestsTo("POST /api/v1/retrieval").Should().ContainSingle().Subject;
        request.Body!["question"]!.GetValue<string>().Should().Be("How long do refunds take?");
        request.Body["datasets"]!.AsArray().Select(d => d!.GetValue<string>()).Should().Equal("policies", "contracts");
        fake.Violations.Should().BeEmpty();
    }

    [Fact]
    public async Task The_passage_budget_keeps_the_first_passages_that_fit()
    {
        var fake = FakePrismRag.Standard();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(o => Policies(o) with { PassageTokenBudget = 30 })), Connected(), ScriptedSteps.Answer("Noted."));

        var run = await host.RunAsync(AsAnn("refunds"), Ct);

        var block = KnowledgeBlock(host)!;
        block.Should().Contain("Refunds are paid within 30 days.").And.NotContain("The term is three years.");
        var item = (await host.Services.GetRequiredService<IContextItemStore>().ReadAsync(host.Tenant, run.Result.Run, Ct)).Single(i => i.ProviderKey == "prism-rag");
        Knowledge.KnowledgeSources.FromJson(item.Sources!.Value).Should().HaveCount(block.Split("<source ").Length - 1, "the journal holds the source of each passage the model saw");
    }

    [Fact]
    public async Task A_later_step_and_a_replay_read_the_journal_and_retrieve_nothing_again()
    {
        var fake = FakePrismRag.Standard();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(Policies)).AddTool(AIFunctionFactory.Create(() => "ok", "noop"), Tools.ToolRisk.ReadOnly),
            Connected(), ScriptedSteps.ToolCall("noop", null, "c1"), ScriptedSteps.Answer("Done."));

        await host.RunAsync(AsAnn("refunds"), Ct);

        fake.RequestsTo("POST /api/v1/retrieval").Should().ContainSingle("the provider is asked once per run");
        host.Model("helper").Requests.Should().HaveCount(2).And.OnlyContain(r => r.Messages.Any(m => m.Text.Contains("Refunds are paid within 30 days.", StringComparison.Ordinal)),
            "every step reads the recorded passages");
    }

    [Fact]
    public async Task No_retrieval_happens_without_a_user_message()
    {
        var fake = FakePrismRag.Standard();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(Policies)), Connected(), ScriptedSteps.Answer("Hello."));

        var run = await host.RunAsync(AsAnn("   "), Ct);

        run.Status.Should().Be(RunStatus.Completed);
        KnowledgeBlock(host).Should().BeNull();
        fake.RequestsTo("POST /api/v1/retrieval").Should().BeEmpty();
    }
}
