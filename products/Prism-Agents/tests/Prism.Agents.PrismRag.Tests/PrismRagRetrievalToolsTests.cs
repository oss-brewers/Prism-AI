using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using static Prism.Agents.PrismRag.Tests.PrismRagRig;

namespace Prism.Agents.PrismRag.Tests;

/// <summary>WP-5.6: the retrieval tools (design 07, section 6.5; CTX-2). Each has a descriptor of read-only risk; each runs through the tool
/// pipeline, journalled with its result, which the model reads as untrusted data in its block; a tool's result is bounded by the result policy;
/// and its passages are numbered in the run's registry.</summary>
[Trait("Category", "Component")]
public sealed class PrismRagRetrievalToolsTests
{
    [Fact]
    public void Each_tool_has_a_read_only_descriptor_whose_schema_names_the_agents_datasets()
    {
        var provider = new PrismRagToolProvider(new PrismRagRetrievalOptions { Datasets = ["policies", "contracts"] });

        provider.Describe().Select(d => d.Name).Should().Equal(
            PrismRagToolProvider.Retrieve, PrismRagToolProvider.ReadChunks, PrismRagToolProvider.ListDatasets, PrismRagToolProvider.ListDocuments, PrismRagToolProvider.SearchMetadata);
        provider.Describe().Should().OnlyContain(d => d.Risk == ToolRisk.ReadOnly && d.ParameterSchema.GetProperty("type").GetString() == "object");
        var retrieve = provider.Describe()[0].ParameterSchema;
        retrieve.GetProperty("properties").GetProperty("dataset_ids").GetProperty("items").GetProperty("enum").EnumerateArray().Select(e => e.GetString())
            .Should().Equal("policies", "contracts");
        retrieve.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().Equal("question");
        provider.Name.Should().Be("prism-rag");
    }

    [Fact]
    public async Task Retrieve_runs_through_the_pipeline_and_its_numbered_passages_reach_the_model_as_a_tool_result()
    {
        var fake = FakePrismRag.Standard();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.WithRetrievalTools(Policies)), Connected(),
            ScriptedSteps.ToolCall(PrismRagToolProvider.Retrieve, new { question = "refunds", top_n = 2 }, "c1"), ScriptedSteps.Answer("Refunds take 30 days [1]."));

        var run = await host.RunAsync(AsAnn("How long do refunds take?"), Ct);

        run.Status.Should().Be(RunStatus.Completed);
        var result = ToolResult(host, "c1");
        result.Should().Contain("tool-result").And.Contain("\"number\":1").And.Contain("Refunds are paid within 30 days.");
        fake.RequestsTo("POST /api/v1/retrieval").Single().Body!["settings"]!["topN"]!.GetValue<int>().Should().Be(2);
        var step = await host.Services.GetRequiredService<IStepJournal>().ReadAsync(host.Tenant, run.Result.Run, 0, Ct);
        step.Step!.Calls.Should().ContainSingle(c => c.Tool == PrismRagToolProvider.Retrieve && c.Result != null, "the call and its result are journalled");
        run.Result.Sources.Select(s => (s.Number, s.Chunk, s.Origin)).Should().Equal((1, "c-refund-1", "retrieve"), (2, "c-msa-1", "retrieve"));
        run.Result.Citations.Should().ContainSingle().Which.Source.Chunk.Should().Be("c-refund-1");
    }

    [Fact]
    public async Task Each_listing_tool_returns_rows_and_read_chunks_reads_a_document_the_run_was_shown()
    {
        var fake = FakePrismRag.Standard();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.WithRetrievalTools(Policies)), Connected(),
            ScriptedSteps.ToolCall(PrismRagToolProvider.ListDatasets, null, "c1"),
            ScriptedSteps.ToolCall(PrismRagToolProvider.SearchMetadata, new { conditions = new[] { new { key = "year", @operator = "≥", value = 2025 } } }, "c2"),
            ScriptedSteps.ToolCall(PrismRagToolProvider.ReadChunks, new { document_id = "doc-refunds", offset = 1, count = 1 }, "c3"),
            ScriptedSteps.ToolCall(PrismRagToolProvider.ListDocuments, new { dataset_id = "contracts" }, "c4"),
            ScriptedSteps.Answer("Done."));

        var run = await host.RunAsync(AsAnn("What is there?"), Ct);

        run.Status.Should().Be(RunStatus.Completed);
        var results = new[] { "c1", "c2", "c3", "c4" }.Select(c => ToolResult(host, c)).ToList();
        results[0].Should().Contain("\"dataset_id\":\"policies\"").And.Contain("\"dataset_id\":\"contracts\"").And.NotContain("secret", "only the agent's datasets are listed");
        results[1].Should().Contain("doc-refunds").And.NotContain("doc-msa", "the master agreement is from 2024");
        results[2].Should().Contain("Gifts are refunded as credit.").And.NotContain("Refunds are paid within 30 days.");
        results[3].Should().Contain("doc-msa").And.Contain("Master agreement.docx");
        run.Result.Sources.Should().ContainSingle().Which.Chunk.Should().Be("c-refund-2");
    }

    [Fact]
    public async Task A_tools_result_is_bounded_by_the_result_policy()
    {
        var fake = FakePrismRag.Standard();
        fake.Documents.Add(new FakeDocument("doc-long", "policies", "Long.pdf", [.. Enumerable.Range(0, 40).Select(i => new FakeChunk($"c-long-{i}", new string('x', 3_000), 0.99))]));
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.WithRetrievalTools(Policies)), Connected(),
            ScriptedSteps.ToolCall(PrismRagToolProvider.Retrieve, new { question = "x", top_n = 40 }, "c1"), ScriptedSteps.Answer("Long."));

        var run = await host.RunAsync(AsAnn("x"), Ct);

        run.Status.Should().Be(RunStatus.Completed);
        var result = ToolResult(host, "c1");
        System.Text.Encoding.UTF8.GetByteCount(result).Should().BeLessThan(70 * 1024, "the descriptor's 64 KiB limit applies to the tool's result");
        result.Should().Contain("were left out");
    }

    [Fact]
    public async Task A_failure_of_prism_rag_is_the_calls_error_and_the_run_goes_on()
    {
        var fake = FakePrismRag.Standard();
        fake.FailWith = System.Net.HttpStatusCode.InternalServerError;
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.WithRetrievalTools(Policies)), Connected(),
            ScriptedSteps.ToolCall(PrismRagToolProvider.Retrieve, new { question = "refunds" }, "c1"), ScriptedSteps.Answer("I could not look."));

        var run = await host.RunAsync(AsAnn("refunds"), Ct);

        run.Status.Should().Be(RunStatus.Completed);
        ToolResult(host, "c1").Should().Contain("Prism-RAG failed").And.Contain("500");
        run.Result.Sources.Should().BeEmpty();
    }
}
