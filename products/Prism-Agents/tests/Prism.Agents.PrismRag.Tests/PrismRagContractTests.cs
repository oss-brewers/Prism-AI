using System.Text.Json.Nodes;
using Prism.Agents.Runs;
using Prism.Agents.Testing;
using static Prism.Agents.PrismRag.Tests.PrismRagRig;

namespace Prism.Agents.PrismRag.Tests;

/// <summary>WP-5.5: the recorded contract (design 07, section 6.1). Every request the package sends meets the contract's schema of its route, and
/// every answer it reads is checked against it: an unknown field is tolerated, a missing required field is a clear error. The contract file is
/// committed with the version and commit of Prism-RAG it was read from. (The plan's WireMock is replaced by the in-process fake, which applies the
/// same contract: STATUS.md, section 4.)</summary>
[Trait("Category", "Component")]
public sealed class PrismRagContractTests
{
    [Fact]
    public void The_contract_names_every_route_the_package_calls_with_its_source_version()
    {
        PrismRagContract.ApiVersion.Should().Be("1.0.0");
        PrismRagContract.SourceCommit.Should().NotBeNullOrWhiteSpace();
        PrismRagContract.SupportedApiVersions.Should().Be(">=1.0.0 <2.0.0");
        PrismRagContract.Operations.Should().BeEquivalentTo(
            "POST /api/v1/retrieval", "GET /api/v1/datasets", "GET /api/v1/datasets/{datasetId}/documents", "GET /api/v1/datasets/{datasetId}/documents/{documentId}/chunks",
            "GET /api/v1/memories", "POST /api/v1/memories/{memoryId}/messages", "GET /api/v1/memories/{memoryId}/items", "POST /api/v1/memories/{memoryId}/items/search",
            "DELETE /api/v1/memories/{memoryId}/items/{itemId}");
        foreach (var operation in PrismRagContract.Operations)
        {
            ContractSchema.ResponseSchema(operation).HasValue.Should().Be(!operation.StartsWith("DELETE", StringComparison.Ordinal), operation);
        }
    }

    [Fact]
    public async Task Each_request_the_package_sends_meets_the_contract_of_its_route()
    {
        var fake = FakePrismRag.Standard();
        fake.MemoryItems.Add(new FakeMemoryItem(Guid.NewGuid(), fake.Memories["support-memory"], "Ann prefers email about refunds.", "ann", "support", null));
        await using var host = await HostAsync(fake,
            a => a.UsePrismRag(r => r.Retrieve(o => Policies(o) with
            {
                SimilarityThreshold = 0.2,
                KeywordWeight = 0.3,
                RerankModel = "rerank@local@test",
                CrossLanguages = ["de"],
                MetadataCondition = System.Text.Json.JsonElement.Parse("""[{"key":"year","operator":"≥","value":2025}]"""),
            }).WithRetrievalTools().WithMemory("support-memory")),
            Connected(),
            ScriptedSteps.ToolCall(PrismRagToolProvider.ListDatasets, null, "c1"),
            ScriptedSteps.ToolCall(PrismRagToolProvider.ListDocuments, new { dataset_id = "policies" }, "c2"),
            ScriptedSteps.ToolCall(PrismRagToolProvider.ReadChunks, new { document_id = "doc-refunds" }, "c3"),
            ScriptedSteps.ToolCall(PrismRagToolProvider.SearchMetadata, new { conditions = new[] { new { key = "owner", @operator = "=", value = "finance" } } }, "c4"),
            ScriptedSteps.ToolCall(PrismRagToolProvider.Retrieve, new { question = "refunds", document_ids = new[] { "doc-refunds" }, top_n = 3 }, "c5"),
            ScriptedSteps.Answer("Refunds take 30 days [1]."));

        var run = await host.RunAsync(AsAnn("How long do refunds take?"), Ct);

        run.Status.Should().Be(RunStatus.Completed);
        fake.Violations.Should().BeEmpty();
        fake.Requests.Select(r => r.Operation).Distinct().Should().BeEquivalentTo(
            "POST /api/v1/retrieval", "GET /api/v1/datasets", "GET /api/v1/datasets/{datasetId}/documents", "GET /api/v1/datasets/{datasetId}/documents/{documentId}/chunks",
            "GET /api/v1/memories", "POST /api/v1/memories/{memoryId}/items/search", "POST /api/v1/memories/{memoryId}/messages");
        var settings = fake.RequestsTo("POST /api/v1/retrieval")[0].Body!["settings"]!;
        (settings["similarityThreshold"]!.GetValue<double>(), settings["keywordWeight"]!.GetValue<double>(), settings["rerankModel"]!.GetValue<string>())
            .Should().Be((0.2, 0.3, "rerank@local@test"));
        settings["metadataFilter"]!["mode"]!.GetValue<string>().Should().Be("manual");
    }

    [Fact]
    public async Task An_unknown_field_in_an_answer_is_tolerated()
    {
        var fake = FakePrismRag.Standard();
        fake.Tamper = (operation, answer) =>
        {
            if (answer is JsonObject o)
            {
                o["addedInALaterVersion"] = new JsonObject { ["anything"] = 1 };
                foreach (var chunk in o["chunks"]?.AsArray() ?? [])
                {
                    chunk!["newScore"] = 0.1;
                }
            }
        };
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(Policies)), Connected(), ScriptedSteps.Answer("30 days."));

        var run = await host.RunAsync(AsAnn("refunds"), Ct);

        run.Status.Should().Be(RunStatus.Completed);
        KnowledgeBlock(host).Should().Contain("Refunds are paid within 30 days.");
    }

    [Fact]
    public async Task A_missing_required_field_in_an_answer_is_a_clear_error()
    {
        var fake = FakePrismRag.Standard();
        fake.Tamper = (operation, answer) =>
        {
            foreach (var chunk in answer["chunks"]?.AsArray() ?? [])
            {
                chunk!.AsObject().Remove("document");
            }
        };
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(Policies)), Connected(), ScriptedSteps.Answer("never"));

        var run = await host.RunAsync(AsAnn("refunds"), Ct);

        (run.Status, run.EndReason).Should().Be((RunStatus.Failed, RunEndReason.KnowledgeUnavailable));
        run.Result.Error!.Message.Should().Contain("does not meet the recorded contract").And.Contain("RankedChunk.document");
    }

    [Fact]
    public void The_fakes_answers_meet_the_contract_they_are_built_from()
    {
        foreach (var name in new[] { "RankedChunk", "RetrievalResponse", "DatasetDto", "DocumentDto", "ChunkView", "MemoryDto", "MemoryItemDto", "PageOfDatasetDto" })
        {
            ContractSchema.Problems(ContractSchema.Sample(name), ContractSchema.Named(name), strict: true).Should().BeEmpty(name);
        }

        ContractSchema.Problems(new JsonObject { ["question"] = "q" }, ContractSchema.Named("RetrievalRequest"), strict: true).Should().Contain(p => p.Contains("datasets", StringComparison.Ordinal));
        ContractSchema.Problems(new JsonObject { ["question"] = "q", ["datasets"] = new JsonArray(), ["extra"] = 1 }, ContractSchema.Named("RetrievalRequest"), strict: true)
            .Should().ContainSingle().Which.Should().Contain("extra");
    }
}
