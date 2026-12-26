using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Conformance;
using PrismRag.Infrastructure.Plugins;

namespace PrismRag.Plugins.Analysis.Standard.Tests;

public sealed class StandardAnalyzerFixture : TextAnalyzerFixture
{
    public override ITextAnalyzer Analyzer { get; } = new StandardTextAnalyzer();
}

[Trait("Category", "Conformance")]
public sealed class StandardAnalyzerConformance(StandardAnalyzerFixture fixture)
    : TextAnalyzerConformanceTests<StandardAnalyzerFixture>(fixture), IClassFixture<StandardAnalyzerFixture>;

[Trait("Category", "Unit")]
public sealed class StandardTextAnalyzerTests
{
    private static List<string> Tokens(string language, string text, AnalysisMode mode = AnalysisMode.Index) =>
        [.. new StandardTextAnalyzer().ForLanguage(language).Analyze(text, mode).Select(token => token.Text)];

    [Fact]
    public void English__stems_plurals_and_verb_endings__and_drops_stop_words_only_in_a_query()
    {
        const string Text = "The studies of running foxes and the boxes they jumped over";

        Tokens("en", Text).Should().Equal("the", "study", "of", "run", "fox", "and", "the", "box", "they", "jump", "over");
        Tokens("en", Text, AnalysisMode.Query).Should().Equal("study", "run", "fox", "box", "jump");
        Tokens("en", "John's glasses, classes and falling leaves").Should().Equal("john", "glass", "class", "and", "fall", "leave");
    }

    [Fact]
    public void German__folds_umlauts_and_eszett__and_stems_lightly()
    {
        Tokens("de", "Die Häuser der Straße und die Größe").Should().Equal("die", "haus", "der", "strass", "und", "die", "gross");
        Tokens("de", "Die Häuser der Straße", AnalysisMode.Query).Should().Equal("haus", "strass");
        Tokens("de", "Tags Haus").Should().Equal("tag", "haus");
        Tokens("de", "Kindern Kindes Kinder").Should().OnlyContain(token => token == "kind");
    }

    [Fact]
    public void French__removes_elisions_plurals_and_feminine_endings()
    {
        Tokens("fr", "L'homme et les chevaux d'été").Should().Equal("homm", "et", "les", "cheval", "ete");
        Tokens("fr", "L'homme et les chevaux", AnalysisMode.Query).Should().Equal("homm", "cheval");
        Tokens("fr", "grande grands grand").Should().OnlyContain(token => token == "grand");
    }

    [Fact]
    public void Spanish__removes_plurals_and_gender()
    {
        Tokens("es", "Las ciudades y los perros").Should().Equal("las", "ciudad", "y", "los", "perr");
        Tokens("es", "Las ciudades y los perros", AnalysisMode.Query).Should().Equal("ciudad", "perr");
    }

    [Fact]
    public void Identifiers_and_numbers__are_kept_whole__and_split_as_well_in_fine_mode()
    {
        Tokens("en", "See AB-123, v2.1, 3.14 and 1,000 items in 2026").Should().Equal("see", "ab-123", "v2.1", "3.14", "and", "1,000", "item", "in", "2026");
        Tokens("en", "AB-123 v2.1", AnalysisMode.Fine).Should().Equal("ab-123", "ab", "123", "v2.1", "v", "2", "1");
        Tokens("en", "covid19 well-known e.g.").Should().Equal("covid19", "well", "known", "e", "g");
    }

    [Fact]
    public void Full_width_ligatures_and_accents__are_folded_consistently__with_offsets_into_the_source()
    {
        const string Text = "ＡＢＣ ﬁnance Café café ①";
        var tokens = new StandardTextAnalyzer().ForLanguage("und").Analyze(Text, AnalysisMode.Index);

        tokens.Select(token => token.Text).Should().Equal("abc", "finance", "cafe", "cafe", "1");
        tokens.Select(token => Text.Substring(token.Start, token.Length)).Should().Equal("ＡＢＣ", "ﬁnance", "Café", "café", "①");
    }

    [Fact]
    public void Ideographs_and_kana__are_a_token_each()
    {
        Tokens("ja", "太陽光とカナ").Should().Equal("太", "陽", "光", "と", "カ", "ナ");
    }

    [Fact]
    public void A_language_without_rules__is_folded_but_not_stemmed__and_auto_detects_per_text()
    {
        Tokens("nl", "De huizen staan").Should().Equal("de", "huizen", "staan");
        new StandardTextAnalyzer().Analyze("The houses were standing near the rivers", AnalysisMode.Query).Select(token => token.Text).Should().Equal("house", "stand", "near", "river");
        new StandardTextAnalyzer().ForLanguage(null).Should().BeSameAs(new StandardTextAnalyzer().ForLanguage(StandardTextAnalyzer.Auto));
        new StandardTextAnalyzer().Descriptor.Id.Should().Be(StandardTextAnalyzer.AnalyzerId);
        ((StandardTextAnalyzer)new StandardTextAnalyzer().ForLanguage("en-GB")).Language.Should().Be("en-GB");
    }

    [Fact]
    public void A_token_longer_than_the_limit__is_dropped()
    {
        Tokens("en", $"a {new string('x', StandardTextAnalyzer.MaximumTokenLength + 1)} b").Should().Equal("a", "b");
    }
}

[Trait("Category", "Unit")]
public sealed class SegmentationEdgeTests
{
    private static List<string> Tokens(string text, AnalysisMode mode = AnalysisMode.Index) =>
        [.. new StandardTextAnalyzer().ForLanguage("und").Analyze(text, mode).Select(token => token.Text)];

    [Theory]
    [InlineData("\u3041")]
    [InlineData("\u30A2")]
    [InlineData("\u31F0")]
    [InlineData("\u3400")]
    [InlineData("\u4E00")]
    [InlineData("\uFA0E")]
    [InlineData("\U00020000")]
    public void Every_ideograph_range__gives_a_token_per_character(string character) =>
        Tokens($"{character}{character}").Should().Equal(character, character);

    [Fact]
    public void Marks_supplementary_letters_and_lone_surrogates__are_handled()
    {
        Tokens("\u0939\u093F\u0928\u094D\u0926\u0940").Should().ContainSingle("a spacing combining mark belongs to its word");
        Tokens("a\u20DD b").Should().Equal("a", "b");
        Tokens(" \u0301 ").Should().BeEmpty("a mark alone folds to nothing");
        Tokens("\U00010330\U00010331" + "1", AnalysisMode.Fine).Should().HaveCount(3, "the identifier and its parts on both sides of the digit");
        Tokens("ab\uD800cd \uDC00").Should().Equal("ab", "cd");
    }

    [Fact]
    public void Stemmers__leave_tokens_that_are_not_only_letters__and_keep_doubled_vowels()
    {
        Stemmers.For("en")("abc1s").Should().Be("abc1s");
        Stemmers.For("en")("agreeing").Should().Be("agree");
        Stemmers.For("fr")("parler").Should().Be("parl");
        Stemmers.For("sv")("hundar").Should().Be("hundar");
        var act = () => StopWords.Resource("missing.txt");
        act.Should().Throw<InvalidOperationException>().WithMessage("*missing.txt*");
    }
}

[Trait("Category", "Unit")]
public sealed class LanguageDetectorTests
{
    [Theory]
    [InlineData("The weather was very good and we went out to the park with them", "en")]
    [InlineData("Wir sind mit dem Zug nach München gefahren und haben über die Stadt gesprochen", "de")]
    [InlineData("Nous sommes allés à la plage avec les enfants pour le week-end", "fr")]
    [InlineData("Los niños están en la escuela y sus padres trabajan en la ciudad", "es")]
    [InlineData("今日はとても良い天気です", "ja")]
    [InlineData("今天天气很好", "zh")]
    [InlineData("오늘은 날씨가 좋다", "ko")]
    [InlineData("Сегодня хорошая погода", "ru")]
    [InlineData("Σήμερα είναι ωραία", "el")]
    [InlineData("مرحبا بالعالم", "ar")]
    public void Detects_the_fixture_languages(string text, string language) => LanguageDetector.Detect(text, "xx").Should().Be(language);

    [Theory]
    [InlineData("\u30F2\u30F3", "ja")]
    [InlineData("\u31F0\u31F1", "ja")]
    [InlineData("\uFF66\uFF67", "ja")]
    [InlineData("\u3400\u3401", "zh")]
    [InlineData("\uF900\uF901", "zh")]
    [InlineData("\U00020000\U00020001", "zh")]
    [InlineData("\u1100\u1161", "ko")]
    [InlineData("\u05E9\u05DC\u05D5\u05DD", "he")]
    [InlineData("\u0750\u0751", "ar")]
    [InlineData("\u0928\u092E\u0938\u094D\u0924\u0947", "hi")]
    [InlineData("\u0E2A\u0E27\u0E31\u0E2A\u0E14\u0E35", "th")]
    public void Detects_each_script(string text, string language) => LanguageDetector.Detect(text, "xx").Should().Be(language);

    [Fact]
    public void Latin_letters_beyond_basic__count_as_latin__and_an_unknown_script_falls_back()
    {
        LanguageDetector.Detect("\u1E9E\u1E00 \u1E01 \u1E02", "de").Should().Be("de");
        LanguageDetector.Detect("\u10D0\u10D1\u10D2", "en").Should().Be("en");
    }

    [Theory]
    [InlineData("Revenue")]
    [InlineData("AB-123 42")]
    [InlineData("")]
    [InlineData("zzz qqq vvv")]
    public void Short_or_unclear_text__falls_back_to_the_dataset_language(string text) => LanguageDetector.Detect(text, "de").Should().Be("de");
}

[Trait("Category", "Unit")]
public sealed class TermStatisticsTests
{
    [Fact]
    public void Common_words__have_a_lower_idf_than_rare_ones__and_an_unknown_term_gets_the_default()
    {
        TermStatistics.IdfGeneral("the").Should().BeLessThan(TermStatistics.IdfGeneral("system"));
        TermStatistics.IdfGeneral("system").Should().BeLessThan(TermStatistics.IdfGeneral("photovoltaic"));
        TermStatistics.IdfGeneral("photovoltaic").Should().Be(TermStatistics.DefaultIdf);
        TermStatistics.IdfGeneral("The").Should().Be(TermStatistics.IdfGeneral("the"));
        TermStatistics.IdfGeneral("über").Should().BeLessThan(TermStatistics.DefaultIdf);
        TermStatistics.Count.Should().BeGreaterThan(300);
    }
}

[Trait("Category", "Unit")]
public sealed class AnalyzerRegistryTests
{
    private sealed class GermanAnalyzer : ITextAnalyzer
    {
        public AnalyzerDescriptor Descriptor { get; } = new("german-only", ["de"]);

        public IReadOnlyList<AnalyzedToken> Analyze(ReadOnlySpan<char> text, AnalysisMode mode) => [new("de", 0, 1)];
    }

    [Fact]
    public void An_analyser_naming_the_language__is_chosen__and_otherwise_the_standard_one_bound_to_it()
    {
        var german = new GermanAnalyzer();
        var registry = new Infrastructure.Text.AnalyzerRegistry([new StandardTextAnalyzer(), german]);

        registry.For("de").Should().BeSameAs(german);
        registry.For("de-AT").Should().BeSameAs(german, "a regional code is served by the language's analyser");
        ((StandardTextAnalyzer)registry.For("fr")).Language.Should().Be("fr");
        ((StandardTextAnalyzer)registry.For(null)).Language.Should().Be(StandardTextAnalyzer.Auto);
        ((ITextAnalyzer)german).ForLanguage("de").Should().BeSameAs(german, "an analyser of one language is bound already");
    }

    [Fact]
    public void Without_an_analyser_for_every_language__a_language_no_one_serves_is_refused()
    {
        var act = () => new Infrastructure.Text.AnalyzerRegistry([new GermanAnalyzer()]).For("fr");

        act.Should().Throw<InvalidOperationException>().WithMessage("*analysis.standard*");
    }

    [Fact]
    public void The_plugin__registers_the_analyser_that_the_registry_finds()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var settings = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Prism:Rag:Plugins:Load:Enabled:0"] = AnalysisStandardPlugin.PluginId })
            .Build();

        services.AddPrismRagPlugins(settings, new Environment(), PluginCatalog.FromAssemblies(typeof(AnalysisStandardPlugin).Assembly));
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<Infrastructure.Text.AnalyzerRegistry>().For("en").Should().BeOfType<StandardTextAnalyzer>();
        new AnalysisStandardPlugin().Manifest.Implements.Should().Equal(Abstractions.Plugins.PortId.TextAnalyzer);
    }

    private sealed class Environment : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";

        public string ApplicationName { get; set; } = "PrismRag.Plugins.Analysis.Standard.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
