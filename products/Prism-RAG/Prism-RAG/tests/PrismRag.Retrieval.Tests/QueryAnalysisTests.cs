using PrismRag.Abstractions.Operations;
using System.Text.Json;
using CsCheck;
using PrismRag.Abstractions.Search;
using PrismRag.Infrastructure.Text;
using PrismRag.Plugins.Analysis.Standard;
using PrismRag.Retrieval.Analysis;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Tests;

/// <summary>What the analysis tests share: the standard analyser, as the hosts load it, and the default settings.</summary>
internal static class Analysis
{
    public static AnalyzerRegistry Analyzers { get; } = new([new StandardTextAnalyzer()]);

    public static QueryAnalysisOptions Options() => new();

    public static QueryAnalyzer Analyzer(QueryAnalysisOptions? options = null, ISynonymProvider? synonyms = null, ICorpusStatistics? statistics = null)
    {
        var settings = options ?? Options();
        return new QueryAnalyzer(Analyzers, new TermWeighter(settings), synonyms ?? new BundledSynonymProvider(), statistics ?? new NoCorpusStatistics(), settings);
    }

    public static Task<AnalyzedQuery> AnalyzeAsync(string query, string? language = "en", QueryAnalyzer? analyzer = null) =>
        (analyzer ?? Analyzer()).AnalyzeAsync(new QueryAnalysisRequest(query, language), TestContext.Current.CancellationToken);
}

/// <summary>Settings in memory, standing for the Platform module.</summary>
internal sealed class FakeSettings : ISettings
{
    public Dictionary<(string Name, WorkspaceId? Workspace), object?> Values { get; } = [];

    public Task<T> GetAsync<T>(SettingKey<T> key, WorkspaceId? workspace, CancellationToken cancellationToken) =>
        Task.FromResult(Values.TryGetValue((key.Name, workspace), out var value) ? (T)value! : key.Default);

    public Task<Result> SetAsync<T>(SettingKey<T> key, T value, WorkspaceId? workspace, CancellationToken cancellationToken)
    {
        Values[(key.Name, workspace)] = value;
        return Task.FromResult(Result.Success());
    }
}

[Trait("Category", "Unit")]
public sealed class RetrievalOptionsTests
{
    [Fact]
    public void Every_number_of_query_analysis__has_the_default_of_the_design()
    {
        var options = new QueryAnalysisOptions();

        (options.GeneralIdfShare, options.CorpusIdfShare).Should().Be((0.3, 0.7));
        (options.IdentifierFactor, options.EmphasisFactor, options.StopWordFactor).Should().Be((2.0, 1.5, 0.1));
        (options.MaximumTerms, options.MaximumSynonymsPerTerm, options.SynonymWeight).Should().Be((32, 3, 0.2));
        (options.PhraseSlop, options.PhraseBoost).Should().Be((2, 1.5));
        (options.MainTermBoost, options.SynonymBoost, options.MinimumShouldMatch).Should().Be((5.0, 0.7, 0.3));
        (options.KeywordsExactBoost, options.KeywordsBoost, options.QuestionsBoost, options.TitleBoost, options.TextBoost, options.FineTextBoost).Should().Be((30.0, 20.0, 20.0, 2.0, 2.0, 1.0));
        new RetrievalOptions().Problem().Should().BeNull();
    }

    [Theory]
    [InlineData("shares")]
    [InlineData("terms")]
    [InlineData("match")]
    [InlineData("boost")]
    public void Settings_out_of_their_range__are_refused(string broken)
    {
        var options = new RetrievalOptions();
        switch (broken)
        {
            case "shares":
                options.Analysis.GeneralIdfShare = 0.5;
                break;
            case "terms":
                options.Analysis.MaximumTerms = 0;
                break;
            case "match":
                options.Analysis.MinimumShouldMatch = 1.5;
                break;
            default:
                options.Analysis.TitleBoost = 0;
                break;
        }

        options.Problem().Should().NotBeNull();
    }
}

[Trait("Category", "Unit")]
public sealed class QueryNormalizerTests
{
    [Fact]
    public void Full_width_forms_case_and_whitespace__are_folded()
    {
        var normalized = QueryNormalizer.Normalize("  ＡＢＣ１２３   Ｂｅｒｌｉｎ\tWall  ", "en");

        normalized.Text.Should().Be("abc123 berlin wall");
        normalized.Cased.Should().Be("ABC123 Berlin Wall");
        normalized.Quoted.Should().BeEmpty();
    }

    [Theory]
    [InlineData("en", "What is the capital of France?", "the capital of france")]
    [InlineData("en", "Can you tell me how do I reset my password", "reset my password")]
    [InlineData("de", "Was ist die Hauptstadt von Frankreich?", "die hauptstadt von frankreich")]
    [InlineData("de", "Wie viele Urlaubstage habe ich", "urlaubstage habe ich")]
    [InlineData("fr", "Qu'est-ce que la photosynthèse ?", "la photosynthèse")]
    [InlineData("fr", "Comment puis-je changer mon mot de passe", "changer mon mot de passe")]
    [InlineData("es", "¿Qué es la fotosíntesis?", "¿qué es la fotosíntesis")]
    [InlineData("es", "Cómo puedo cambiar mi contraseña", "cambiar mi contraseña")]
    [InlineData(null, "Wie viele Tage", "tage")]
    [InlineData("en", "what", "what")]
    public void Leading_interrogatives_and_fillers__are_stripped_per_language(string? language, string query, string expected) =>
        QueryNormalizer.Normalize(query, language).Text.Should().Be(expected);

    [Fact]
    public void Quoted_segments__are_kept_whole__without_their_quotes__and_never_stripped()
    {
        var normalized = QueryNormalizer.Normalize("What is \"what is love\" about? “Exact Words” and «unclosed", "en");

        normalized.Text.Should().Be("what is love about? exact words and «unclosed");
        normalized.Quoted.Select(span => normalized.Text.Substring(span.Start, span.Length)).Should().Equal("what is love", "exact words");
        normalized.Cased[normalized.Quoted[1].Start..].Should().StartWith("Exact Words");
    }

    [Fact]
    public void A_lone_surrogate_and_an_empty_query__normalise_without_failing()
    {
        QueryNormalizer.Normalize("broken \uD800 text", "en").Text.Should().Be("broken � text");
        QueryNormalizer.Normalize("   ", "en").Text.Should().BeEmpty();
        QueryNormalizer.Normalize("pair 😀", "en").Text.Should().Be("pair 😀");
        QueryNormalizer.Primary("pt-BR").Should().Be("pt");
        QueryNormalizer.Primary(" ").Should().BeNull();
    }
}

[Trait("Category", "Unit")]
public sealed class TermWeighterTests
{
    private static TermCandidate Term(string text, int position = 0, bool stop = false, bool identifier = false, bool emphasised = false) => new(text, position, stop, identifier, emphasised);

    [Fact]
    public void The_weights_add_up_to_1__and_a_rare_term_outweighs_a_common_one()
    {
        var terms = new TermWeighter(Analysis.Options()).Weigh([Term("time"), Term("photosynthesis", 5)], null);

        terms.Sum(term => term.Weight).Should().BeApproximately(1, 1e-9);
        terms.Single(term => term.Text == "photosynthesis").Weight.Should().BeGreaterThan(terms.Single(term => term.Text == "time").Weight);
    }

    [Fact]
    public void An_identifier_counts_double__an_emphasised_term_half_as_much_again__and_a_stop_word_almost_nothing()
    {
        var weighter = new TermWeighter(Analysis.Options());

        var identifier = weighter.Weigh([Term("zx81", identifier: true), Term("zx82")], null);
        var emphasised = weighter.Weigh([Term("berlin", emphasised: true), Term("bremen")], null);
        var stop = weighter.Weigh([Term("the", stop: true), Term("photosynthesis")], null);
        var quotedStop = weighter.Weigh([Term("the", stop: true, emphasised: true), Term("thee")], null);

        (identifier[0].Weight / identifier[1].Weight).Should().BeApproximately(2.0, 1e-9);
        (emphasised[0].Weight / emphasised[1].Weight).Should().BeApproximately(1.5, 1e-9);
        stop[0].Weight.Should().BeLessThan(0.05);
        quotedStop[0].Weight.Should().BeGreaterThan(0.2, "a quoted stop word is meant");
    }

    [Fact]
    public void Corpus_statistics_shift_the_weights__in_the_mix_of_0_3_and_0_7__and_a_single_term_weighs_1()
    {
        var weighter = new TermWeighter(Analysis.Options());
        var general = GeneralTermStatistics.Idf("zebra", false);

        var shifted = weighter.Weigh([Term("zebra"), Term("quagga")], new Dictionary<string, double> { ["zebra"] = 1.0 });
        var single = weighter.Weigh([Term("zebra")], null);

        var zebra = (0.3 * general) + (0.7 * 1.0);
        var quagga = (0.3 * general) + (0.7 * general);
        shifted[0].Weight.Should().BeApproximately(zebra / (zebra + quagga), 1e-9);
        single.Should().ContainSingle().Which.Weight.Should().Be(1);
        weighter.Weigh([], null).Should().BeEmpty();
        GeneralTermStatistics.Idf("unknownword", true).Should().Be(GeneralTermStatistics.StopWordIdf);
        GeneralTermStatistics.Idf("the", true).Should().BeLessThan(GeneralTermStatistics.DefaultIdf);
    }

    [Fact]
    public void Weights_that_come_to_nothing__are_shared_equally()
    {
        var options = Analysis.Options();
        options.StopWordFactor = 1e-300;
        options.GeneralIdfShare = 0;
        options.CorpusIdfShare = 1;

        var terms = new TermWeighter(options).Weigh([Term("a", stop: true), Term("b", stop: true)], new Dictionary<string, double> { ["a"] = 0, ["b"] = 0 });

        terms.Select(term => term.Weight).Should().Equal(0.5, 0.5);
    }
}

[Trait("Category", "Unit")]
public sealed class SynonymProviderTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static readonly PrismRag.Abstractions.Documents.ITextAnalyzer _english = Analysis.Analyzers.For("en");

    [Fact]
    public async Task The_bundled_table__is_looked_up_by_the_analysed_term__in_the_language_given()
    {
        var bundled = new BundledSynonymProvider();

        var cars = await bundled.FindAsync(_english.Analyze("cars", PrismRag.Abstractions.Documents.AnalysisMode.Index)[0].Text, _english, "en", null, Cancellation);
        var german = await bundled.FindAsync("urlaub", Analysis.Analyzers.For("de"), "de", null, Cancellation);
        var none = await bundled.FindAsync("car", _english, "xx", null, Cancellation);

        cars.Should().HaveCount(4).And.Contain("vehicle", "the plural of the query found the singular of the table");
        german.Should().NotBeEmpty();
        none.Should().BeEmpty("a language without a table has no bundled synonyms");
    }

    [Fact]
    public async Task A_workspaces_own_synonyms_of_a_term__replace_the_bundled_ones()
    {
        var settings = new FakeSettings();
        var workspace = WorkspaceId.New();
        settings.Values[(RetrievalSettingKeys.Synonyms.Name, workspace)] = new Dictionary<string, string[]> { ["car"] = ["motor", "jalopy"], ["two words"] = ["skipped"] };
        var composite = new CompositeSynonymProvider(new WorkspaceSynonymProvider(settings), new BundledSynonymProvider());

        var own = await composite.FindAsync("car", _english, "en", workspace, Cancellation);
        var bundled = await composite.FindAsync("salary", _english, "en", workspace, Cancellation);
        var elsewhere = await composite.FindAsync("car", _english, "en", WorkspaceId.New(), Cancellation);
        var personal = await new WorkspaceSynonymProvider(settings).FindAsync("car", _english, "en", null, Cancellation);

        own.Should().Equal("motor", "jalopy");
        bundled.Should().NotBeEmpty();
        elsewhere.Should().Contain("automobile");
        personal.Should().BeEmpty();
        RetrievalSettingKeys.Synonyms.Check(new Dictionary<string, string[]> { [" "] = ["x"] }).Should().NotBeNull();
        RetrievalSettingKeys.Synonyms.Check(new Dictionary<string, string[]> { ["car"] = ["auto"] }).Should().BeNull();
    }

    [Fact]
    public async Task A_term_adds_at_most_three_synonyms__at_a_fifth_of_its_weight__and_an_identifier_none()
    {
        var analyzed = await Analysis.AnalyzeAsync("car AB-1234");

        var car = analyzed.Terms.Single(term => term.Text == "car");
        analyzed.Synonyms.Where(synonym => synonym.Term == "car").Should().HaveCount(3).And.OnlyContain(synonym => Math.Abs(synonym.Weight - (car.Weight * 0.2)) < 1e-9);
        analyzed.Synonyms.Should().NotContain(synonym => synonym.Term == "ab-1234");
    }
}

[Trait("Category", "Unit")]
public sealed class PhraseBuilderTests
{
    [Fact]
    public void Adjacent_terms_make_proximity_phrases__quoted_text_an_exact_phrase__and_a_single_term_none()
    {
        var options = Analysis.Options();
        QueryTerm[] terms = [new("annual", 0.2, 0, false, false), new("leav", 0.5, 7, false, false), new("polici", 0.3, 13, false, false)];

        var phrases = PhraseBuilder.Build(terms, [["annual", "leav"]], options);
        var single = PhraseBuilder.Build([new QueryTerm("leav", 1, 0, false, false)], [], options);

        phrases.Should().HaveCount(3);
        phrases[0].Should().BeEquivalentTo(new PhraseTerm(["annual", "leav"], 2, 1.5 * 0.5));
        phrases[1].Should().BeEquivalentTo(new PhraseTerm(["leav", "polici"], 2, 1.5 * 0.5));
        phrases[2].Should().BeEquivalentTo(new PhraseTerm(["annual", "leav"], 0, 1.5 * 0.5));
        single.Should().BeEmpty();
        PhraseBuilder.Build(terms, [["unknown", "words"]], options)[^1].Weight.Should().BeApproximately(1.5 / 3, 1e-9);
    }
}

[Trait("Category", "Unit")]
public sealed class LexicalQueryBuilderTests
{
    [Fact]
    public async Task The_fields_and_boosts__are_those_of_the_design()
    {
        var lexical = (await Analysis.AnalyzeAsync("annual leave policy")).Lexical!;

        lexical.Fields.Should().BeEquivalentTo(
            [new FieldBoost(IndexFields.Keywords, 30), new FieldBoost(IndexFields.Questions, 20), new FieldBoost(IndexFields.Title, 2), new FieldBoost(IndexFields.Text, 2)],
            options => options.WithStrictOrdering());
        lexical.MinimumShouldMatch.Should().Be(0.3);
        lexical.RawText.Should().Be("annual leave policy");
    }

    [Fact]
    public async Task At_most_32_terms_are_kept__the_highest_weighted()
    {
        var words = string.Join(' ', Enumerable.Range(0, 40).Select(index => $"term{index}x").Concat(["photosynthesis"]));

        var analyzed = await Analysis.AnalyzeAsync(words);

        analyzed.Terms.Should().HaveCount(32);
        analyzed.Terms.Sum(term => term.Weight).Should().BeApproximately(1, 1e-9);
        analyzed.Terms.Should().Contain(term => term.Text.StartsWith("term", StringComparison.Ordinal), "identifiers weigh most");
    }

    [Fact]
    public async Task Main_terms_weigh_5_times__synonyms_0_7_times_their_weight__and_a_fine_token_half_a_main_one()
    {
        var analyzed = await Analysis.AnalyzeAsync("car AB-1234");
        var lexical = analyzed.Lexical!;
        var car = analyzed.Terms.Single(term => term.Text == "car");
        var synonym = analyzed.Synonyms.First(found => found.Term == "car");

        lexical.Terms.Single(term => term.Text == "car").Weight.Should().BeApproximately(car.Weight * 5, 1e-9);
        lexical.Terms.Single(term => term.Text == synonym.Synonym).Weight.Should().BeApproximately(car.Weight * 0.2 * 0.7, 1e-9);
        analyzed.FineTokens.Should().NotBeEmpty("an identifier with a hyphen has parts");
        lexical.Terms.Single(term => term.Text == analyzed.FineTokens[0]).Weight.Should().BeApproximately(analyzed.Terms.Min(term => term.Weight) * 5 * 1 / 2, 1e-9);
    }

    [Fact]
    public async Task An_empty_query__has_no_lexical_leg()
    {
        (await Analysis.AnalyzeAsync("   ")).Lexical.Should().BeNull();
        (await Analysis.AnalyzeAsync("?!")).Terms.Should().BeEmpty();
    }
}

[Trait("Category", "Unit")]
public sealed class QueryAnalyzerTests
{
    [Fact]
    public async Task Stop_words_stay_terms_with_a_small_weight__capitalised_terms_weigh_more__and_statistics_are_asked_for_the_terms()
    {
        var statistics = new RecordingStatistics();
        var workspace = WorkspaceId.New();
        var datasets = new[] { DatasetId.New() };

        var analyzed = await Analysis.Analyzer(statistics: statistics).AnalyzeAsync(new QueryAnalysisRequest("the Berlin wall", "en", workspace, datasets), TestContext.Current.CancellationToken);

        analyzed.Terms.Single(term => term.Text == "the").StopWord.Should().BeTrue();
        analyzed.Terms.Single(term => term.Text == "the").Weight.Should().BeLessThan(analyzed.Terms.Single(term => term.Text == "wall").Weight);
        statistics.Asked.Should().ContainSingle().Which.Should().BeEquivalentTo((new[] { "the", "berlin", "wall" }, workspace, datasets), options => options.WithoutStrictOrdering());
        analyzed.Phrases.Should().ContainSingle(phrase => phrase.Terms.SequenceEqual(new[] { "berlin", "wall" }), "a stop word makes no phrase");
    }

    private sealed class RecordingStatistics : ICorpusStatistics
    {
        public List<(string[] Terms, WorkspaceId? Workspace, IReadOnlyList<DatasetId> Datasets)> Asked { get; } = [];

        public Task<IReadOnlyDictionary<string, double>?> InverseFrequenciesAsync(IReadOnlyCollection<string> terms, WorkspaceId? workspace, IReadOnlyList<DatasetId> datasets, CancellationToken cancellationToken)
        {
            Asked.Add(([.. terms], workspace, datasets));
            return Task.FromResult<IReadOnlyDictionary<string, double>?>(null);
        }
    }
}

/// <summary>Twenty queries in four languages, each analysed into the snapshot beside it (<c>Golden/queries.json</c>).</summary>
[Trait("Category", "Unit")]
public sealed class QueryAnalyzerGoldenTests
{
    private static readonly (string Language, string Query)[] _queries =
    [
        ("en", "What is the annual leave policy?"),
        ("en", "How do I reset my password on the VPN client v2.1?"),
        ("en", "\"expense report\" deadline"),
        ("en", "Who approved invoice INV-2024-0042"),
        ("en", "cheap cars in Berlin"),
        ("de", "Wie viele Urlaubstage habe ich im ersten Jahr?"),
        ("de", "Was ist der Unterschied zwischen Gehalt und Lohn"),
        ("de", "Fehler 0x80070005 beim Update"),
        ("de", "Arbeitsvertrag Kündigungsfrist"),
        ("de", "\"mobiles Arbeiten\" Regelung"),
        ("fr", "Quelle est la politique de congés payés ?"),
        ("fr", "Comment puis-je changer mon mot de passe"),
        ("fr", "facture fournisseur en retard"),
        ("fr", "erreur 404 sur le portail"),
        ("fr", "Qu'est-ce que la note de frais"),
        ("es", "¿Cuántos días de vacaciones tengo?"),
        ("es", "Cómo puedo solicitar un permiso"),
        ("es", "contrato de trabajo temporal"),
        ("es", "error de conexión VPN"),
        ("es", "\"horario flexible\" empleados"),
    ];

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static object Snapshot(AnalyzedQuery query) => new
    {
        query = query.Query,
        language = query.Language,
        normalized = query.Normalized,
        terms = query.Terms.Select(term => new { term.Text, weight = Math.Round(term.Weight, 4), term.StopWord, term.Identifier }),
        fine = query.FineTokens,
        synonyms = query.Synonyms.Select(synonym => new { synonym.Term, synonym.Synonym, weight = Math.Round(synonym.Weight, 4) }),
        phrases = query.Phrases.Select(phrase => new { phrase.Terms, phrase.Slop, weight = Math.Round(phrase.Weight, 4) }),
        lexical = query.Lexical is null ? null : new { terms = query.Lexical.Terms.Count, fields = query.Lexical.Fields.Select(field => $"{field.Field}^{field.Boost}"), query.Lexical.MinimumShouldMatch },
    };

    [Fact]
    public async Task Twenty_queries_in_four_languages__analyse_into_their_snapshot()
    {
        var snapshots = new List<object>();
        foreach (var (language, query) in _queries)
        {
            snapshots.Add(Snapshot(await Analysis.AnalyzeAsync(query, language)));
        }

        var json = JsonSerializer.Serialize(snapshots, _json).ReplaceLineEndings("\n");
        var golden = Path.Combine(AppContext.BaseDirectory, "Golden", "queries.json");
        if (Environment.GetEnvironmentVariable("PRISM_RAG_UPDATE_GOLDEN") == "1")
        {
            var source = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Golden", "queries.json");
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            await File.WriteAllTextAsync(source, json, TestContext.Current.CancellationToken);
        }

        File.Exists(golden).Should().BeTrue("the snapshot exists; set PRISM_RAG_UPDATE_GOLDEN=1 to write it");
        // Compared as JSON, so that the formatter's layout of the file does not matter.
        var expected = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(golden, TestContext.Current.CancellationToken));
        System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(json), expected).Should().BeTrue($"the analysis matches the snapshot; it is now{Environment.NewLine}{json}");
    }
}

[Trait("Category", "Unit")]
public sealed class QueryAnalyzerProperties
{
    private static readonly QueryAnalyzer _analyzer = Analysis.Analyzer();

    private static readonly Gen<string> _characters = Gen.Char.Array[0, 80].Select(characters => new string(characters));

    [Fact]
    public void Any_text__analyses_without_failing__into_at_most_32_terms_with_weights_that_are_not_negative()
    {
        Gen.String.Sample(text => AnalysesWell(text, "en"), iter: 300);
        _characters.Sample(text => AnalysesWell(text, null), iter: 300);
    }

    // D-R1-30: a quote that ended in a space at the end of the query ("a b ") kept a span past the text, from which the
    // spaces at its end had been trimmed, and the analyser read past it. The property met such a text about once in a few
    // hundred runs; these seeds, from 300,000 iterations of each generator, give one each.
    [Theory]
    [InlineData("2LTclgq4YDr4")]
    [InlineData("aRgDo5vtOYye")]
    public void Text_of_seed__analyses_without_failing(string seed) => Gen.String.Sample(text => AnalysesWell(text, "en"), iter: 1, seed: seed);

    [Theory]
    [InlineData("2sMKGY3HEgWa")]
    [InlineData("5KPFQvId10v5")]
    public void Characters_of_seed__analyse_without_failing(string seed) => _characters.Sample(text => AnalysesWell(text, null), iter: 1, seed: seed);

    [Theory]
    [InlineData("x \"y \"", "x y")]
    [InlineData("\"a b \"", "a b")]
    [InlineData("find \"exact words  \"?", "find exact words")]
    public void A_quote_that_ends_in_a_space_at_the_end_of_the_query__keeps_its_span_within_the_text(string query, string text)
    {
        var normalized = QueryNormalizer.Normalize(query, "en");

        normalized.Text.Should().Be(text);
        normalized.Cased.Length.Should().Be(text.Length);
        normalized.Quoted.Should().NotBeEmpty().And.OnlyContain(span => span.Start >= 0 && span.Length > 0 && span.Start + span.Length <= text.Length);
        AnalysesWell(query, "en");
    }

    private static void AnalysesWell(string text, string? language)
    {
        var analyzed = _analyzer.AnalyzeAsync(new QueryAnalysisRequest(text, language), CancellationToken.None).GetAwaiter().GetResult();
        analyzed.Terms.Count.Should().BeLessThanOrEqualTo(32);
        analyzed.Terms.Should().OnlyContain(term => term.Weight >= 0);
        analyzed.Synonyms.Should().OnlyContain(synonym => synonym.Weight >= 0);
    }
}
