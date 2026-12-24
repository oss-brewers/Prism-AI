using Prism.Agents.Runs;
using Prism.Agents.Testing;
using static Prism.Agents.PrismRag.Tests.PrismRagRig;

namespace Prism.Agents.PrismRag.Tests;

/// <summary>WP-5.6: only the configured datasets (design 07, section 6.5; CTX-6) — exit criterion 3. A dataset outside the definition's list is
/// denied before any call, whatever the model asks for; a tenant's narrower list wins; the model cannot widen the scope through a tool's
/// arguments; and an agent answers from a dataset the user may read and retrieves nothing from one the user may not.</summary>
[Trait("Category", "Component")]
public sealed class PrismRagDatasetScopeTests
{
    [Fact]
    public async Task A_dataset_outside_the_definitions_scope_is_denied_before_any_call_and_the_model_is_told_its_datasets()
    {
        var fake = FakePrismRag.Standard();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.WithRetrievalTools(Policies)), Connected(),
            ScriptedSteps.ToolCall(PrismRagToolProvider.Retrieve, new { question = "merger", dataset_ids = new[] { "secret" } }, "c1"), ScriptedSteps.Answer("I may not."));

        var run = await host.RunAsync(AsAnn("Tell me about the merger"), Ct);

        run.Status.Should().Be(RunStatus.Completed);
        fake.RequestsTo("POST /api/v1/retrieval").Should().BeEmpty();
        var told = ToolResult(host, "c1");
        told.Should().Contain("tool.arguments_invalid").And.Contain("must be one of \"policies\", \"contracts\"").And.NotContain("merger is confidential",
            "the schema names the agent's datasets, and the pipeline refuses another at validation");
    }

    [Fact]
    public async Task A_tenants_narrower_scope_wins_over_the_definitions()
    {
        var fake = FakePrismRag.Standard();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(Policies).WithRetrievalTools()), Connected(datasets: ["contracts"]),
            ScriptedSteps.ToolCall(PrismRagToolProvider.ListDocuments, new { dataset_id = "policies" }, "c1"), ScriptedSteps.Answer("Only contracts."));

        await host.RunAsync(AsAnn("refunds"), Ct);

        fake.RequestsTo("POST /api/v1/retrieval").Single().Body!["datasets"]!.AsArray().Select(d => d!.GetValue<string>()).Should().Equal("contracts");
        fake.RequestsTo("GET /api/v1/datasets/{datasetId}/documents").Should().BeEmpty();
        ToolResult(host, "c1").Should().Contain("You may search: contracts");
    }

    [Fact]
    public async Task The_model_cannot_widen_the_scope_through_a_documents_or_a_chunks_arguments()
    {
        var fake = FakePrismRag.Standard();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.WithRetrievalTools(Policies)), Connected(),
            ScriptedSteps.ToolCall(PrismRagToolProvider.ReadChunks, new { document_id = "doc-board" }, "c1"),
            ScriptedSteps.ToolCall(PrismRagToolProvider.Retrieve, new { question = "merger", document_ids = new[] { "doc-board" } }, "c2"),
            ScriptedSteps.ToolCall(PrismRagToolProvider.SearchMetadata, new { dataset_ids = new[] { "policies", "secret" }, conditions = new[] { new { key = "year", @operator = "is not empty" } } }, "c3"),
            ScriptedSteps.Answer("Nothing."));

        var run = await host.RunAsync(AsAnn("merger"), Ct);

        run.Status.Should().Be(RunStatus.Completed);
        fake.Requests.Should().BeEmpty("each call was refused on its arguments");
        var results = new[] { "c1", "c2", "c3" }.Select(c => ToolResult(host, c)).ToList();
        results[0].Should().Contain("was not shown to you");
        results[1].Should().Contain("was not shown to you");
        results[2].Should().Contain("tool.arguments_invalid").And.Contain("must be one of");
    }

    [Fact]
    public async Task An_agent_answers_from_a_dataset_the_user_may_read_and_retrieves_nothing_from_one_the_user_may_not()
    {
        var fake = FakePrismRag.Standard();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(o => o with { Datasets = ["policies"], OnUnavailable = KnowledgeFailure.Continue })), Connected(),
            ScriptedSteps.Answer("Refunds take 30 days [1]."), ScriptedSteps.Answer("I could not consult the documents."));

        var ann = await host.RunAsync(AsAnn("refunds"), Ct);
        var bob = await host.RunAsync(AsAnn("refunds", token: "user-token-bob") with { User = new RunPrincipal(new UserId("bob")) }, Ct);

        ann.Result.Sources.Should().ContainSingle(s => s.Chunk == "c-refund-1");
        ann.Result.Citations.Should().ContainSingle().Which.Source.Dataset.Should().Be("policies");
        bob.Status.Should().Be(RunStatus.Completed);
        bob.Result.Sources.Should().BeEmpty("Prism-RAG refused the dataset Bob may not read, and nothing of it reached the model");
        host.Model("helper").Requests[1].Messages.Select(m => m.Text).Should().NotContain(t => t.Contains("Refunds are paid", StringComparison.Ordinal))
            .And.Contain(t => t.Contains("Knowledge was not available", StringComparison.Ordinal));
    }
}
