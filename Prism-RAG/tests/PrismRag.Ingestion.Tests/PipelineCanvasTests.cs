using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Models;
using PrismRag.AI.Canvas;
using PrismRag.Ingestion.Application;
using PrismRag.Ingestion.Domain;
using PrismRag.Ingestion.Pipeline;
using PrismRag.Knowledge.Contracts;
using PrismRag.Models.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Tests;

/// <summary>
/// The models a pipeline names (FR-ING-032): every <c>model</c> or <c>…Model</c> setting, however deep in a node's
/// settings, and why one of them cannot be used; and which chunks the transformer enriches.
/// </summary>
[Trait("Category", "Unit")]
public sealed class PipelineCanvasTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static CanvasDocument Canvas(object enrichConfig) => CanvasSerializer.Deserialize(PipelineCanvases.Of(
        [PipelineCanvases.Node("begin", "begin"), PipelineCanvases.Node("parse", "parser", new { visionModel = "vision@main@openai" }), PipelineCanvases.Node("enrich", "transformer", enrichConfig)],
        [PipelineCanvases.Edge("begin", "parse"), PipelineCanvases.Edge("parse", "enrich")]));

    [Fact]
    public void The_models_of_a_canvas__are_found_in_nested_settings_and_lists__and_empty_or_non_text_values_are_not_models()
    {
        var document = Canvas(new
        {
            model = "chat@main@openai",
            steps = new object[] { new { summaryModel = "summary@main@openai" }, "plain", 3 },
            nested = new { deeper = new { embeddingModel = "embed@main@openai" } },
            emptyModel = string.Empty,
            numberModel = 4,
        });

        var models = PipelineCanvas.Models(document);

        models.Should().BeEquivalentTo(new[]
        {
            ("parse", "vision@main@openai"),
            ("enrich", "chat@main@openai"),
            ("enrich", "summary@main@openai"),
            ("enrich", "embed@main@openai"),
        });
    }

    [Fact]
    public async Task A_model__is_missing_when_it_is_not_a_reference_or_cannot_be_resolved()
    {
        var models = new Models();

        var notAReference = await PipelineCanvas.MissingAsync(models, "gpt-4o", Cancellation);
        var gone = await PipelineCanvas.MissingAsync(models, "gone@main@openai", Cancellation);
        var usable = await PipelineCanvas.MissingAsync(models, "chat@main@openai", Cancellation);

        notAReference.Should().Be("'gpt-4o' is not a model reference: write it as model@instance@provider.");
        gone.Should().StartWith("The model gone@main@openai cannot be used:").And.Contain("The instance is gone.");
        usable.Should().BeNull();
    }

    [Fact]
    public async Task The_checklist__adds_an_error_for_each_model_the_workspace_cannot_use()
    {
        var document = Canvas(new { model = "gone@main@openai" });

        var checklist = await PipelineCanvas.ChecklistAsync(document, PipelineCanvases.Catalog(), new Models(), Cancellation);

        checklist.Items.Should().Contain(item => item.NodeId == "enrich" && item.Severity == "error" && item.Code == CanvasIssueCodes.ModelMissing);
        checklist.Items.Should().NotContain(item => item.NodeId == "parse" && item.Code == CanvasIssueCodes.ModelMissing, "the vision model can be used");
        checklist.HasErrors.Should().BeTrue();
    }

    [Fact]
    public void The_transformer__enriches_a_chunk_by_its_index_text__and_never_one_kept_out_of_search()
    {
        var byIndexText = new Chunk { Id = "a", Kind = ChunkKind.Text, Ordinal = 0, Text = "  ", IndexText = "Indexed text." };
        var blankIndexText = new Chunk { Id = "b", Kind = ChunkKind.Text, Ordinal = 1, Text = "Text.", IndexText = " " };
        var readBack = new Chunk { Id = "c", Kind = ChunkKind.Text, Ordinal = 2, Text = "Parent." };
        readBack.Fields["searchable"] = JsonDocument.Parse("false").RootElement.Clone();
        var searchable = new Chunk { Id = "d", Kind = ChunkKind.Text, Ordinal = 3, Text = "Searched." };
        searchable.Fields["searchable"] = true;

        TransformerNodeFactory.IsEnriched(byIndexText).Should().BeTrue();
        TransformerNodeFactory.IsEnriched(blankIndexText).Should().BeFalse("the index text, when there is one, is what is enriched");
        TransformerNodeFactory.IsEnriched(readBack).Should().BeFalse();
        TransformerNodeFactory.IsEnriched(searchable).Should().BeTrue();
        TransformerNodeFactory.Enabled(JsonDocument.Parse("[]").RootElement).Should().BeEmpty();
    }

    [Fact]
    public void The_transformer_of_a_template__takes_built_in_metadata_alone__and_fields_without_a_description_or_values()
    {
        var builtInOnly = new EnrichmentSettings(Questions: 2, BuiltInMetadata: ["file_name"]);
        var bareField = new EnrichmentSettings(MetadataFields: [new MetadataFieldDefinition("department", "text", null, null)]);

        var builtIn = Transformer(builtInOnly);
        var bare = Transformer(bareField);

        TransformerNodeFactory.Enabled(builtIn).Select(entry => entry.Id).Should().Equal("questions", "metadata");
        builtIn.GetProperty("questions").GetProperty("count").GetInt32().Should().Be(2);
        builtIn.GetProperty("metadata").GetProperty("fields").GetArrayLength().Should().Be(0);
        builtIn.GetProperty("metadata").GetProperty("builtIn")[0].GetString().Should().Be("file_name");
        builtIn.TryGetProperty("model", out _).Should().BeFalse();
        builtIn.TryGetProperty("required", out _).Should().BeFalse();
        var field = bare.GetProperty("metadata").GetProperty("fields")[0];
        field.GetProperty("description").GetString().Should().BeEmpty();
        field.GetProperty("values").GetArrayLength().Should().Be(0);
        bare.GetProperty("metadata").GetProperty("builtIn").GetArrayLength().Should().Be(0);
    }

    private static JsonElement Transformer(EnrichmentSettings enrichment) =>
        BuiltInPipelineResolver.Resolve(EffectiveConfiguration.From(Modes.General() with { Enrichment = enrichment }))!.Nodes.Single(node => node.Type == PipelineNodeTypes.Transformer).Config;

    // Models by name: chat and vision models resolve, any other cannot.
    private sealed class Models : IModelResolver
    {
        public ValueTask<ModelDescriptor> DescribeAsync(ModelRef model, CancellationToken cancellationToken = default) => model.Model switch
        {
            "chat" or "vision" => ValueTask.FromResult(new ModelDescriptor(model.Model, ModelCapabilities.Chat)),
            _ => throw new ModelResolutionException(Error.Unexpected(ModelsErrorCodes.ProviderUnavailable, "The instance is gone.")),
        };

        public ValueTask<IChatClient> GetChatClientAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<IEmbeddingGenerator<string, Embedding<float>>> GetEmbeddingGeneratorAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<IReranker> GetRerankerAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<ISpeechToText> GetSpeechToTextAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<ITextToSpeech> GetTextToSpeechAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<IDocumentOcr> GetDocumentOcrAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<ModelRef> ResolveDefaultAsync(ModelCapabilities capability, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IModelResolver InWorkspace(WorkspaceId owningWorkspace) => this;
    }
}
