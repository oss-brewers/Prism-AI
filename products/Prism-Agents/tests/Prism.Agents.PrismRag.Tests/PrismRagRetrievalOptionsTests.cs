using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Prism.Agents.PrismRag.Tests;

/// <summary>WP-5.6: the retrieval options (design 07, section 6.4; CTX-3). Each option maps to its field of the retrieval route's request, the
/// defaults are the design's, and an option Prism-RAG does not support is reported with the option and the fix.</summary>
[Trait("Category", "Unit")]
public sealed class PrismRagRetrievalOptionsTests
{
    [Fact]
    public void Each_option_maps_to_its_request_field()
    {
        var options = new PrismRagRetrievalOptions
        {
            Datasets = ["policies"],
            TopN = 12,
            SimilarityThreshold = 0.25,
            KeywordWeight = 0.4,
            RerankModel = "rerank@local@test",
            CrossLanguages = ["de", "fr"],
            MetadataCondition = JsonElement.Parse("""{"conditions":[{"key":"owner","operator":"in","value":["finance","legal"]}],"logic":"or"}"""),
        };

        var request = Json(PrismRagRequests.Retrieval("What?", ["policies"], options, documents: ["doc-1"]));

        request["question"]!.GetValue<string>().Should().Be("What?");
        request["datasets"]!.AsArray().Select(d => d!.GetValue<string>()).Should().Equal("policies");
        request["documents"]!.AsArray().Select(d => d!.GetValue<string>()).Should().Equal("doc-1");
        var settings = request["settings"]!;
        settings["topN"]!.GetValue<int>().Should().Be(12);
        settings["similarityThreshold"]!.GetValue<double>().Should().Be(0.25);
        settings["keywordWeight"]!.GetValue<double>().Should().Be(0.4);
        settings["rerankModel"]!.GetValue<string>().Should().Be("rerank@local@test");
        settings["crossLanguages"]!.AsArray().Select(l => l!.GetValue<string>()).Should().Equal("de", "fr");
        settings["metadataFilter"]!["logic"]!.GetValue<string>().Should().Be("or");
        settings["metadataFilter"]!["conditions"]![0]!["value"]!.AsArray().Select(v => v!.GetValue<string>()).Should().Equal("finance", "legal");
        ContractSchema.Problems(request, ContractSchema.Named("RetrievalRequest"), strict: true).Should().BeEmpty();
    }

    [Fact]
    public void The_defaults_are_the_designs_and_leave_prism_rags_own_to_it()
    {
        var options = new PrismRagRetrievalOptions { Datasets = ["policies"] };

        (options.PassageTokenBudget, options.Cite, options.OnUnavailable, options.Timeout, options.AllowServiceIdentity).Should().Be((4_000, true, KnowledgeFailure.FailRun, TimeSpan.FromSeconds(10), false));
        var settings = Json(PrismRagRequests.Retrieval("q", ["policies"], options))["settings"]!.AsObject();
        settings.Where(p => p.Value is not null).Should().BeEmpty("an option the definition leaves unset is Prism-RAG's default");
        options.Should().Be(new PrismRagRetrievalOptions { Datasets = ["policies"] });
        options.Should().NotBe(options with { TopN = 3 });
    }

    [Theory]
    [InlineData("TopN")]
    [InlineData("SimilarityThreshold")]
    [InlineData("KeywordWeight")]
    [InlineData("MetadataCondition")]
    [InlineData("PassageTokenBudget")]
    [InlineData("Datasets")]
    [InlineData("Timeout")]
    public void An_option_prism_rag_does_not_support_is_reported_with_the_option_and_the_fix(string option)
    {
        var valid = new PrismRagRetrievalOptions { Datasets = ["policies"] };
        var invalid = option switch
        {
            "TopN" => valid with { TopN = 2_000 },
            "SimilarityThreshold" => valid with { SimilarityThreshold = 1.5 },
            "KeywordWeight" => valid with { KeywordWeight = -0.1 },
            "MetadataCondition" => valid with { MetadataCondition = JsonElement.Parse("""[{"key":"year","operator":"between","value":1}]""") },
            "PassageTokenBudget" => valid with { PassageTokenBudget = 0 },
            "Datasets" => valid with { Datasets = [] },
            _ => valid with { Timeout = TimeSpan.Zero },
        };

        var problem = invalid.Problems().Should().ContainSingle().Subject;
        problem.Setting.Should().Be($"PrismRag:Retrieve:{option}");
        problem.Fix.Should().NotBeNullOrWhiteSpace();
        var build = () => new PrismRagContextProvider(invalid);
        build.Should().Throw<AgentConfigurationException>();
        valid.Problems().Should().BeEmpty();
    }

    [Theory]
    [InlineData("""[]""", true)]
    [InlineData("""{"logic":"and"}""", false)]
    [InlineData("""{"conditions":[],"logic":"xor"}""", false)]
    [InlineData("""[{"operator":"="}]""", false)]
    [InlineData("\"year\"", false)]
    public void A_metadata_condition_is_checked_before_it_is_sent(string condition, bool valid) =>
        (PrismRagRequests.ConditionProblem(JsonElement.Parse(condition)) is null).Should().Be(valid);

    [Theory]
    [InlineData("=", "finance", true)]
    [InlineData("≠", "finance", false)]
    [InlineData("contains", "fin", true)]
    [InlineData("not contains", "fin", false)]
    [InlineData("starts with", "fi", true)]
    [InlineData("ends with", "ce", true)]
    [InlineData("is empty", null, false)]
    [InlineData("is not empty", null, true)]
    public void The_rest_binding_compares_metadata_as_prism_rag_does(string op, string? value, bool matches)
    {
        var metadata = JsonElement.Parse("""{"owner":"finance","year":2026}""");
        var condition = JsonSerializer.SerializeToElement(new[] { new { key = "owner", @operator = op, value } });

        PrismRagRequests.Matches(metadata, condition).Should().Be(matches);
        PrismRagRequests.Matches(metadata, JsonElement.Parse("""[{"key":"year","operator":">","value":2025}]""")).Should().BeTrue();
        PrismRagRequests.Matches(metadata, JsonElement.Parse("""[{"key":"year","operator":"≤","value":2025}]""")).Should().BeFalse();
        PrismRagRequests.Matches(metadata, JsonElement.Parse("""[{"key":"owner","operator":"in","value":["legal","finance"]}]""")).Should().BeTrue();
        PrismRagRequests.Matches(null, JsonElement.Parse("""[{"key":"owner","operator":"not in","value":["legal"]}]""")).Should().BeTrue();
        PrismRagRequests.Matches(metadata, JsonElement.Parse("""{"conditions":[{"key":"owner","operator":"=","value":"x"},{"key":"year","operator":"≥","value":2026}],"logic":"or"}""")).Should().BeTrue();
    }

    [Fact]
    public void The_deployments_settings_are_read_from_configuration_and_checked()
    {
        var options = new PrismRagOptions();
        options.Bind(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["MaxRetries"] = "1", ["Timeout"] = "00:00:05", ["MaxPassageCharacters"] = "500" }).Build());

        (options.MaxRetries, options.Timeout, options.MaxPassageCharacters).Should().Be((1, TimeSpan.FromSeconds(5), 500));
        new PrismRagOptionsValidator().Validate(null, options).Succeeded.Should().BeTrue();
        var invalid = new PrismRagOptionsValidator().Validate(null, new PrismRagOptions { MaxRetries = -1, Timeout = TimeSpan.Zero, MaxPassageCharacters = 10 });
        invalid.Failures.Should().HaveCount(3).And.OnlyContain(f => f.StartsWith(PrismRagOptions.SectionName, StringComparison.Ordinal));
        _ = Options.Create(options);
    }

    private static JsonNode Json(global::PrismRag.Client.Generated.Models.RetrievalRequest request)
    {
        // A client registers the generated client's JSON serialisation, which the serialiser here uses.
        using (global::PrismRag.Client.PrismRagClient.Create(new global::PrismRag.Client.PrismRagClientOptions { BaseAddress = new Uri("https://rag.example") }))
        {
        }

        return JsonNode.Parse(Microsoft.Kiota.Abstractions.Serialization.KiotaJsonSerializer.SerializeAsStringAsync(request, serializeOnlyChangedValues: false, Ct).GetAwaiter().GetResult())!;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
