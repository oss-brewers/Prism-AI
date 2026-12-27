using System.Text.Json;
using System.Text.Json.Nodes;
using NSubstitute;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Functions;
using PrismRag.Abstractions.Models;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Templates.Application;
using PrismRag.Templates.Contracts;
using PrismRag.Abstractions.Retrieval;

namespace PrismRag.Templates.Tests;

/// <summary>
/// The validator with fakes for everything it asks (C4.3): a template store with a few published templates, plugins of
/// each port, a function and a skill catalogue, a model resolver, datasets and the host's capabilities.
/// </summary>
internal sealed class ValidatorRig
{
    public static readonly JsonElement ChunkerSchema = JsonElement.Parse("""{"type":"object","properties":{"size":{"type":"integer","minimum":1}},"additionalProperties":false}""");

    private readonly Dictionary<(TemplateKind, string), JsonObject> _published = new();

    public ValidatorRig()
    {
        Publish(TemplateKind.Retrieval, "builtin/hybrid@1", """{"template":"prism.rag/1.0","kind":"retrieval","strategy":"hybrid"}""");
        Publish(TemplateKind.Retrieval, "builtin/naive@1", """{"template":"prism.rag/1.0","kind":"retrieval","strategy":"naive"}""");
        Publish(TemplateKind.Ingestion, "builtin/general@1", """{"template":"prism.rag/1.0","kind":"ingestion","stages":{"parse":{"parser":"auto"},"chunk":{"chunker":"token"},"embed":{"fields":["text"]},"index":{"batchSize":64}}}""");
        Publish(TemplateKind.Ingestion, "broken@1", """{"template":"prism.rag/1.0","kind":"ingestion","stages":{"parse":{"parser":"auto"},"chunk":{"chunker":"missing"},"embed":{"fields":["text"]},"index":{"batchSize":64}}}""");
        Publish(TemplateKind.Extraction, "chat-memory@1", """{"template":"prism.rag/1.0","kind":"extraction","scope":"message","instructions":"x","output":{"target":"memory","schema":{"type":"object"}}}""");
        Publish(TemplateKind.Extraction, "dates@1", """{"template":"prism.rag/1.0","kind":"extraction","scope":"document","instructions":"x","output":{"target":"metadata","schema":{"type":"object","properties":{"date":{"type":"string"}}}}}""");
    }

    public IReadOnlyDictionary<string, TemplateDataset> Datasets { get; init; } = new Dictionary<string, TemplateDataset>
    {
        ["a"] = new(DatasetId.New(), "a", "conn/embed-1", []),
        ["b"] = new(DatasetId.New(), "b", "conn/embed-2", []),
        ["c"] = new(DatasetId.New(), "c", "conn/embed-1", null),
    };

    public HostCapabilities Host { get; init; } = new(SkillScripts: false, AgenticRetriever: false, WebSearch: false);

    public void Publish(TemplateKind kind, string reference, string json) => _published[(kind, reference)] = (JsonObject)JsonNode.Parse(json)!;

    public TemplateValidator Build()
    {
        var resolver = new FakeResolver(_published);
        var plugins = new PluginDescriptors(
            [Parser("pdf.text", IsolationMode.InProcess), Parser("pdf.layout", IsolationMode.ParserHost)],
            [Chunker("token")],
            [Enricher("summary")],
            [Compiler("compilation.graph", CompilationScope.Dataset), Compiler("compilation.communities", CompilationScope.Dataset), Compiler("compilation.tree", CompilationScope.Document)]);
        var functions = new FakeFunctions();
        var skills = new FakeSkills();
        var strategies = new DefaultStrategyCatalogue([
            new FakeStrategy(new("hybrid", "Hybrid")),
            new FakeStrategy(new("corrective", "Corrective") { Requires = StrategyRequirements.GraderModel }),
            new FakeStrategy(new("graph", "Graph") { Requires = StrategyRequirements.Graph }),
            new FakeStrategy(new("agentic", "Agentic") { Requires = StrategyRequirements.HostRetriever }),
        ], [new AnyRetriever()]);
        var services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(ITemplateDatasets)).Returns(new FakeDatasets(Datasets));
        ITemplateRule[] rules =
        [
            new PluginLoadedRule(plugins), new PluginOptionsRule(plugins), new PluginCapabilitiesRule(plugins), new StrategyRegisteredRule(strategies),
            new TemplateReferencesRule(resolver), new NoCycleRule(resolver), new SkillReferencesRule(skills), new SkillScriptsRule(skills, Host),
            new FunctionReferencesRule(functions), new FunctionSchemasRule(functions),
            new ModelTargetsRule(), new ModelResolutionRule(Models()),
            new IngestionStagesRule(), new MatchRule(), new IngestionExtractionScopeRule(resolver), new OutputSchemaSubsetRule(), new MapFieldsRule(),
            new TargetShapeRule(), new SkillOrInstructionsRule(), new OntologyTargetRule(), new CompilerDependenciesRule(),
            new RetrievalDatasetsRule(strategies, services), new StrategyAvailableRule(strategies, Host), new OntologyRule(functions), new ProfileRule(),
            new BoundsRule(), new ExtractionLimitsRule(),
        ];
        return new TemplateValidator(resolver, rules);
    }

    private static IModelResolver Models()
    {
        var models = Substitute.For<IModelResolver>();
        models.DescribeAsync(Arg.Any<string?>(), Arg.Any<ModelKind>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var target = call.ArgAt<string?>(0);
            return target switch
            {
                "conn/structured" => ValueTask.FromResult(new ModelFacts(target, ModelKind.Chat, new ModelDescriptor("structured", ModelCapabilities.Chat | ModelCapabilities.StructuredOutput))),
                "conn/plain" => ValueTask.FromResult(new ModelFacts(target, ModelKind.Chat, new ModelDescriptor("plain", ModelCapabilities.Chat))),
                _ => throw new ModelUnavailableException(Error.NotFound("model_not_found", $"No model '{target}'.")),
            };
        });
        return models;
    }

    private static IDocumentParser Parser(string id, IsolationMode isolation)
    {
        var parser = Substitute.For<IDocumentParser>();
        parser.Descriptor.Returns(new ParserDescriptor { Id = id, DisplayName = id, Version = "1", Formats = ["pdf"], Isolation = isolation });
        return parser;
    }

    private static IChunker Chunker(string id)
    {
        var chunker = Substitute.For<IChunker>();
        chunker.Descriptor.Returns(new ChunkerDescriptor { Id = id, DisplayName = id, OptionsSchema = JsonSchemaDocument.Parse(ChunkerSchema.GetRawText()) });
        return chunker;
    }

    private static IChunkEnricher Enricher(string id)
    {
        var enricher = Substitute.For<IChunkEnricher>();
        enricher.Descriptor.Returns(new EnricherDescriptor { Id = id, DisplayName = id, ProducesFields = ["summary"] });
        return enricher;
    }

    private static IKnowledgeCompiler Compiler(string id, CompilationScope scope)
    {
        var compiler = Substitute.For<IKnowledgeCompiler>();
        compiler.Descriptor.Returns(new CompilerDescriptor { Id = id, DisplayName = id, ArtifactKind = id, Scope = scope });
        return compiler;
    }

    private sealed class FakeResolver(Dictionary<(TemplateKind, string), JsonObject> published) : ITemplateResolver
    {
        public Task<Result<ResolvedTemplate>> ResolveAsync(TemplateKind kind, string reference, bool forNewPin, CancellationToken cancellationToken)
        {
            _ = TemplateReference.TryParse(reference, out var parsed);
            var prefix = parsed.IsBuiltIn ? TemplateReference.BuiltInPrefix : string.Empty;
            var key = parsed.Identity is { } identity
                ? published.Keys.FirstOrDefault(entry => entry.Item1 == kind && entry.Item2.StartsWith(prefix + parsed.Name + "@", StringComparison.Ordinal) && TemplateCanonical.Identity(published[entry]) == identity)
                : (kind, parsed.Version is null ? reference + "@1" : reference);
            if (key.Item2 is null || !published.TryGetValue(key, out var document))
            {
                Result<ResolvedTemplate> missing = Error.NotFound(TemplateErrorCodes.NotFound, "not found");
                return Task.FromResult(missing);
            }

            Result<ResolvedTemplate> found = new ResolvedTemplate(TemplateVersionId.New(), kind, parsed.Name, 1, TemplateCanonical.Identity(document), JsonSerializer.SerializeToElement(document));
            return Task.FromResult(found);
        }

        public Task<Result<ResolvedTemplate>> GetAsync(TemplateVersionId id, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeFunctions : IFunctionCatalogue
    {
        public IReadOnlyList<IKnowledgeFunction> Functions { get; } =
        [
            new Fake("dates.normalise", """{"type":"string"}"""),
            new Fake("text.slug", """{"type":"string"}"""),
            new Fake("json.any", """{"type":"object"}"""),
        ];

        public IKnowledgeFunction? Find(string id, int version) => Functions.FirstOrDefault(function => function.Descriptor.Id == id && function.Descriptor.Version == version);

        // A function whose input schema is given: an object schema is one a model can call.
        private sealed class Fake(string id, string input) : IKnowledgeFunction
        {
            public FunctionDescriptor Descriptor { get; } = new(id, 1)
            {
                Summary = id,
                InputSchema = JsonSchemaDocument.Parse(input),
                OutputSchema = JsonSchemaDocument.Parse("""{}"""),
            };

            public ValueTask<JsonNode?> InvokeAsync(JsonNode? input, FunctionContext context, CancellationToken cancellationToken) => ValueTask.FromResult(input);
        }
    }

    private sealed class FakeSkills : ISkillLibrary
    {
        public Task<SkillPrompt?> BuildPromptAsync(string reference, int tokenBudget, CancellationToken cancellationToken) => Task.FromResult<SkillPrompt?>(null);

        public Task<SkillInfo?> FindAsync(string reference, CancellationToken cancellationToken) => Task.FromResult(reference.Split('@')[0] switch
        {
            "contract-review" => new SkillInfo("contract-review", new string('a', 64), HasScripts: false),
            "scripted" => new SkillInfo("scripted", new string('b', 64), HasScripts: true),
            _ => null,
        });
    }

    private sealed class FakeDatasets(IReadOnlyDictionary<string, TemplateDataset> datasets) : ITemplateDatasets
    {
        public Task<TemplateDataset?> FindAsync(string nameOrId, CancellationToken cancellationToken) => Task.FromResult(datasets.GetValueOrDefault(nameOrId));
    }
}

[Trait("Category", "Unit")]
public sealed class TemplateValidatorTests
{
    private const string Ingestion = """{"template":"prism.rag/1.0","kind":"ingestion","stages":{"parse":{"parser":"auto"},"chunk":{"chunker":"token"},"embed":{"fields":["text"]},"index":{"batchSize":64}}}""";

    private const string Extraction = """{"template":"prism.rag/1.0","kind":"extraction","scope":"document","instructions":"Find the date.","output":{"target":"metadata","schema":{"type":"object","properties":{"date":{"type":"string"}}}}}""";

    private const string Compilation = """{"template":"prism.rag/1.0","kind":"compilation","compilers":[{"compiler":"compilation.graph","scope":"dataset"}]}""";

    private const string Retrieval = """{"template":"prism.rag/1.0","kind":"retrieval","strategy":"hybrid"}""";

    private const string Ontology = """{"template":"prism.rag/1.0","kind":"ontology","entityTypes":[{"name":"Person"},{"name":"Organisation"}],"relationTypes":[{"name":"WORKS_FOR","from":["Person"],"to":["Organisation"]}]}""";

    private const string Profile = """{"template":"prism.rag/1.0","kind":"profile","architecture":"naive","parameters":{"type":"object","properties":{}},"ingestion":["builtin/general@1"],"retrieval":"builtin/naive@1"}""";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>Each code, with a template that has exactly that fault: the code, the severity and the pointer.</summary>
    public static TheoryData<string, string, string, string> Faults { get; } = new()
    {
        { "TPL-101", Retrieval, "/kind", """{"kind":"extraction"}""" },
        { "TPL-102", Retrieval, "/template", """{"template":"prism.rag/2.0"}""" },
        { "TPL-103", Retrieval, "", """{"settings":{"a":{"b":{"c":{"d":{"e":{"f":{"g":{"h":{"i":{"j":{"k":{"l":1}}}}}}}}}}}}}""" },
        { "TPL-201", Retrieval, "/extends", """{"extends":"nowhere@1"}""" },
        { "TPL-202", Extraction, "/extends", """{"extends":"builtin/hybrid@1"}""" },
        { "TPL-203", Retrieval, "/extends", """{"name":"loop","extends":"loop@1"}""" },
        { "TPL-301", Ingestion, "/stages/chunk/chunker", """{"stages":{"chunk":{"chunker":"missing"}}}""" },
        { "TPL-302", Ingestion, "/stages/chunk/size", """{"stages":{"chunk":{"size":0}}}""" },
        { "TPL-303", Compilation, "/compilers/0/scope", """{"compilers":[{"compiler":"compilation.graph","scope":"document"}]}""" },
        { "TPL-304", Retrieval, "/strategy", """{"strategy":"telepathy"}""" },
        { "TPL-401", Ingestion, "/stages/extract/0", """{"stages":{"extract":["nothing@1"]}}""" },
        { "TPL-402", Extraction, "/skill", """{"instructions":null,"skill":"unknown-skill"}""" },
        { "TPL-403", Extraction, "/map/date", """{"map":{"date":"dates.normalise"}}""" },
        { "TPL-405", Extraction, "/skill", """{"instructions":null,"skill":"scripted"}""" },
        { "TPL-406", Extraction, "/tools/0", """{"tools":["text.slug@1"]}""" },
        { "TPL-501", Extraction, "/model", """{"model":"not a model"}""" },
        { "TPL-502", Extraction, "/model", """{"model":"route:missing"}""" },
        { "TPL-503", Extraction, "/model", """{"model":"conn/plain"}""" },
        { "TPL-601", Ingestion, "/stages", """{"stages":{"index":null}}""" },
        { "TPL-602", Ingestion, "/match/mediaTypes/0", """{"match":{"mediaTypes":["*/pdf"]}}""" },
        { "TPL-603", Ingestion, "/stages/extract/0", """{"stages":{"extract":["chat-memory@1"]}}""" },
        { "TPL-611", Extraction, "/output/schema/oneOf", """{"output":{"schema":{"oneOf":[]}}}""" },
        { "TPL-612", Extraction, "/map/missing", """{"map":{"missing":"dates.normalise@1"}}""" },
        { "TPL-613", Extraction, "/output/schema", """{"output":{"target":"graph","schema":{"type":"object","properties":{"entities":{"type":"array"}}}}}""" },
        { "TPL-614", Extraction, "/instructions", """{"skill":"contract-review"}""" },
        { "TPL-621", Compilation, "/compilers/0/compiler", """{"compilers":[{"compiler":"compilation.communities","scope":"dataset"}]}""" },
        { "TPL-631", Retrieval, "/datasets", """{"datasets":["a","b"]}""" },
        { "TPL-632", Retrieval, "/datasets/0", """{"strategy":"graph","datasets":["a"]}""" },
        { "TPL-633", Retrieval, "/strategy", """{"strategy":"agentic"}""" },
        { "TPL-641", Ontology, "/entityTypes/1/name", """{"entityTypes":[{"name":"Person"},{"name":"Person"}],"relationTypes":[]}""" },
        { "TPL-642", Ontology, "/entityTypes/0/attributes/0/normalise", """{"entityTypes":[{"name":"Person","attributes":[{"name":"age","type":"number","normalise":"dates.normalise@1"}]},{"name":"Organisation"}]}""" },
        { "TPL-643", Extraction, "/ontology", """{"ontology":"builtin/general@1"}""" },
        { "TPL-651", Profile, "/parameters/type", """{"parameters":{"type":"array"}}""" },
        { "TPL-652", Profile, "/retrieval", """{"retrieval":"{{nowhere}}"}""" },
        { "TPL-653", Profile, "/retrieval", """{"retrieval":null}""" },
        { "TPL-701", Ingestion, "/budgets/pages", """{"budgets":{"pages":99999999}}""" },
        { "TPL-702", Extraction, "/limits/rounds", """{"limits":{"rounds":9}}""" },
    };

    [Theory]
    [MemberData(nameof(Faults))]
    public async Task A_template_with_one_fault__has_that_code__as_an_error__at_its_pointer(string code, string valid, string at, string patch)
    {
        var document = Patched(valid, patch);
        var kind = TemplateKinds.TryParse(document["kind"]?.GetValue<string>(), out var parsed) ? parsed : TemplateKind.Retrieval;
        var expectedKind = TemplateKinds.TryParse(JsonNode.Parse(valid)!["kind"]!.GetValue<string>(), out var original) ? original : kind;

        var report = await new ValidatorRig().Build().ValidateAsync(expectedKind, name: null, document, ValidationStage.Publish, Cancellation);

        report.Findings.Should().Contain(finding => finding.Code == code && finding.Severity == FindingSeverity.Error && finding.Pointer == at,
            string.Join("; ", report.Findings.Select(finding => $"{finding.Code} {finding.Severity} {finding.Pointer}: {finding.Message}")));
        report.Identity.Should().BeNull("a template with an error has no identity");
    }

    [Theory]
    [InlineData(Ingestion)]
    [InlineData(Extraction)]
    [InlineData(Compilation)]
    [InlineData(Retrieval)]
    [InlineData(Ontology)]
    [InlineData(Profile)]
    public async Task The_valid_template_of_each_kind__has_no_finding(string valid)
    {
        var document = (JsonObject)JsonNode.Parse(valid)!;
        TemplateKinds.TryParse(document["kind"]!.GetValue<string>(), out var kind).Should().BeTrue();

        var report = await new ValidatorRig().Build().ValidateAsync(kind, name: null, document, ValidationStage.Publish, Cancellation);

        report.Findings.Should().BeEmpty(string.Join("; ", report.Findings.Select(finding => $"{finding.Code} {finding.Pointer}: {finding.Message}")));
        report.Identity.Should().HaveLength(64);
    }

    [Fact]
    public async Task A_fault_inherited_from_the_parent__points_at_extends()
    {
        var document = (JsonObject)JsonNode.Parse("""{"template":"prism.rag/1.0","kind":"ingestion","extends":"broken@1"}""")!;

        var report = await new ValidatorRig().Build().ValidateAsync(TemplateKind.Ingestion, name: null, document, ValidationStage.Publish, Cancellation);

        report.Findings.Should().ContainSingle(finding => finding.Code == "TPL-301").Which.Pointer.Should().Be("/extends");
    }

    [Fact]
    public async Task In_a_draft__an_unresolved_reference_or_model_is_a_warning__and_at_publication_an_error()
    {
        var document = Patched(Extraction, """{"model":"route:missing"}""");
        var rig = new ValidatorRig().Build();

        var draft = await rig.ValidateAsync(TemplateKind.Extraction, name: null, document, ValidationStage.Draft, Cancellation);
        var publish = await rig.ValidateAsync(TemplateKind.Extraction, name: null, document, ValidationStage.Publish, Cancellation);

        draft.Findings.Should().ContainSingle(finding => finding.Code == "TPL-502").Which.Severity.Should().Be(FindingSeverity.Warning);
        publish.Findings.Should().ContainSingle(finding => finding.Code == "TPL-502").Which.Severity.Should().Be(FindingSeverity.Error);
    }

    [Fact]
    public async Task At_publication__references_are_pinned_in_the_resolved_document_and_listed_in_refs()
    {
        var document = Patched(Ingestion, """{"stages":{"extract":["dates"],"enrich":[{"enricher":"summary","skill":"contract-review","model":"conn/structured"}]}}""");

        var report = await new ValidatorRig().Build().ValidateAsync(TemplateKind.Ingestion, name: null, document, ValidationStage.Publish, Cancellation);

        report.Findings.Should().BeEmpty(string.Join("; ", report.Findings.Select(finding => $"{finding.Code} {finding.Pointer}: {finding.Message}")));
        report.Resolved!["stages"]!["extract"]![0]!.GetValue<string>().Should().StartWith("dates@sha256:");
        report.Resolved["stages"]!["enrich"]![0]!["skill"]!.GetValue<string>().Should().Be($"contract-review@sha256:{new string('a', 64)}");
        report.Refs["templates"]!.AsArray().Select(node => node!.GetValue<string>()).Should().ContainSingle().Which.Should().StartWith("dates@sha256:");
        report.Refs["skills"]!.AsArray().Should().HaveCount(1);
        report.Refs["models"]!.AsArray().Select(node => node!.GetValue<string>()).Should().Equal("conn/structured");
        report.Refs["plugins"]!.AsArray().Select(node => node!.GetValue<string>()).Should().BeEquivalentTo(["chunker:token", "enricher:summary"]);
    }

    [Fact]
    public void Every_rule__has_a_code_and_a_pass_and_every_code_of_passes_3_to_7_is_tested()
    {
        var validator = new ValidatorRig().Build();
        var tested = Faults.Select(row => row.Data.Item1).ToHashSet();

        validator.Rules.Should().OnlyContain(rule => rule.Code.StartsWith("TPL-", StringComparison.Ordinal) && rule.Pass >= 3 && rule.Pass <= 7);
        validator.Rules.Select(rule => rule.Code).Where(code => code != "TPL-404").Should().OnlyContain(code => tested.Contains(code));
    }

    [Fact]
    public void The_metadata_operators__are_those_of_the_retrieval_filter()
    {
        TemplateBounds.MetadataOperators.Should().Equal(PrismRag.Abstractions.Retrieval.MetadataCondition.Operators);
    }

    // A valid template with a patch merged in: an object member merges, a list or a value replaces, null removes.
    private static JsonObject Patched(string valid, string patch) =>
        Engine.TemplateMerge.Merge((JsonObject)JsonNode.Parse(valid)!, (JsonObject)JsonNode.Parse(patch)!);
}

/// <summary>A strategy that only describes itself, for the validator's catalogue.</summary>
internal sealed class FakeStrategy(StrategyDescriptor descriptor) : IRetrievalStrategy
{
    public StrategyDescriptor Descriptor { get; } = descriptor;

    public Task<Result<RetrievalResponse>> RetrieveAsync(StrategyContext context, CancellationToken cancellationToken) => throw new NotSupportedException();
}

/// <summary>A host's agentic retriever that is present and never called, so that <c>agentic</c> is available to the validator.</summary>
internal sealed class AnyRetriever : PrismRag.Abstractions.Hosting.IAgenticRetriever
{
    public Task<PrismRag.SharedKernel.Result<PrismRag.Abstractions.Hosting.AgenticResult>> RetrieveAsync(PrismRag.Abstractions.Hosting.AgenticRequest request, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}
