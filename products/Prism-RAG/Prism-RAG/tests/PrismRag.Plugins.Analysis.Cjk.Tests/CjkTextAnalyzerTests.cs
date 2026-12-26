using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Plugins;
using PrismRag.Conformance;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Infrastructure.Text;
using PrismRag.Plugins.Analysis.Standard;

namespace PrismRag.Plugins.Analysis.Cjk.Tests;

public sealed class CjkAnalyzerFixture : TextAnalyzerFixture
{
    public override ITextAnalyzer Analyzer { get; } = new CjkTextAnalyzer();

    public override IReadOnlyList<(string Language, string Text)> Samples { get; } =
    [
        ("zh", "我们使用太阳能发电，也研究风力发电和中华人民共和国的电网。"),
        ("zh-TW", "我們使用太陽能發電，也研究風力發電與臺灣的電網。"),
        ("zh", "Prism-RAG 支持中文检索，版本 2.1 于 2026年发布；ＦＵＬＬ ｗｉｄｔｈ。"),
        ("ja", "太陽光発電とカタカナ、ひらがな、漢字の混在した文章です。ｶﾀｶﾅ"),
        ("ko", "태양광 발전은 재생 에너지입니다. 한국어 문장."),
        ("auto", "数据集 dataset 和 문서 と 文書"),
    ];
}

[Trait("Category", "Conformance")]
public sealed class CjkAnalyzerConformance(CjkAnalyzerFixture fixture)
    : TextAnalyzerConformanceTests<CjkAnalyzerFixture>(fixture), IClassFixture<CjkAnalyzerFixture>;

[Trait("Category", "Unit")]
public sealed class CjkTextAnalyzerTests
{
    private static readonly CjkTextAnalyzer _analyzer = new();

    private static List<string> Words(string text, string language = "zh", AnalysisMode mode = AnalysisMode.Index) =>
        [.. _analyzer.ForLanguage(language).Analyze(text, mode).Select(token => token.Text)];

    [Theory]
    [InlineData("我们使用太阳能发电", "我们|使用|太阳能|发电")]
    [InlineData("中华人民共和国成立了", "中华人民共和国|成立|了")]
    [InlineData("我来到北京清华大学", "我|来到|北京|清华大学")]
    [InlineData("他说的确实在理", "他|说|的|确实|在|理")]
    public void Chinese__is_cut_into_the_words_of_the_dictionary(string text, string expected)
    {
        Words(text).Should().Equal(expected.Split('|'));
    }

    [Fact]
    public void Traditional_characters__fold_to_simplified__so_that_both_forms_match()
    {
        Words("我們使用太陽能發電").Should().Equal(Words("我们使用太阳能发电"));
        Words("臺灣的電網", "zh-Hant").Should().Equal(Words("台湾的电网"));
    }

    [Fact]
    public void Latin_text_and_digits_between_Chinese__are_words_folded_as_the_standard_analyser_folds_them()
    {
        var tokens = _analyzer.Analyze("Prism-RAG支持Café检索ＡＢＣ２０２６年", AnalysisMode.Index);

        tokens.Select(token => token.Text).Should().Equal("prism", "rag", "支持", "cafe", "检索", "abc2026", "年");
        tokens[2].Start.Should().Be(9);
        tokens[2].Length.Should().Be(2);
        tokens[5].Length.Should().Be(7, "the offsets are those of the full-width characters as given");
    }

    [Fact]
    public void Japanese_and_Korean__become_overlapping_pairs__and_a_lone_character_a_token_of_its_own()
    {
        Words("太陽光発電", "ja").Should().Equal("太陽", "陽光", "光発", "発電");
        Words("한국어 문장", "ko").Should().Equal("한국", "국어", "문장");
        Words("の", "ja").Should().Equal("の");
        Words("ｶﾀｶﾅ", "ja").Should().Equal("カタ", "タカ", "カナ");
        Words("東京タワー", "zh").Should().Equal(["东京", "タワ", "ワー"], "kana in Chinese text are pairs too");
    }

    [Fact]
    public void Fine_mode__adds_the_words_inside_a_longer_word_and_the_characters_of_a_pair()
    {
        Words("中华人民共和国", mode: AnalysisMode.Fine).Should().Contain(["中华人民共和国", "中华", "华人", "人民", "共和", "共和国"]);
        Words("太陽光", "ja", AnalysisMode.Fine).Should().Equal("太陽", "陽光", "太", "陽", "光");
        Words("太阳能", mode: AnalysisMode.Query).Should().Equal(Words("太阳能"));
    }

    [Fact]
    public void A_language__chooses_the_dictionary_or_the_pairs()
    {
        ((CjkTextAnalyzer)_analyzer.ForLanguage("ja-JP")).SegmentsChinese.Should().BeFalse();
        ((CjkTextAnalyzer)_analyzer.ForLanguage("KO")).SegmentsChinese.Should().BeFalse();
        _analyzer.ForLanguage("zh-TW").Should().BeSameAs(_analyzer);
        _analyzer.ForLanguage(null).Should().BeSameAs(_analyzer);
        _analyzer.Descriptor.Languages.Should().Equal("zh", "ja", "ko");
        _analyzer.Analyze(string.Empty, AnalysisMode.Index).Should().BeEmpty();
        _analyzer.Analyze("\uD800 孤", AnalysisMode.Index).Select(token => token.Text).Should().Equal(["孤"], "a lone surrogate is skipped");
    }

    [Fact]
    public void A_dictionary__knows_its_words_and_their_prefixes__and_the_simplified_form_of_a_character()
    {
        var dictionary = ChineseDictionary.Parse(new StringReader("太阳能 10\n太阳 20\n能 5\nbroken\nword x\n"), new StringReader("陽\t阳\n\n"));
        var analyzer = new CjkTextAnalyzer(dictionary);

        dictionary.IsWord("太阳能").Should().BeTrue();
        dictionary.IsWord("太").Should().BeFalse("a prefix is known but is no word");
        dictionary.TryGet("太", out var prefix).Should().BeTrue();
        prefix.Should().Be(0);
        dictionary.TryGet("word", out _).Should().BeFalse();
        dictionary.Simplified['陽'].Should().Be('阳');
        analyzer.Analyze("太陽能", AnalysisMode.Index).Select(token => token.Text).Should().Equal("太阳能");
    }

    [Fact]
    public void The_registry__chooses_the_CJK_analyser_for_its_languages_and_the_standard_one_for_the_others()
    {
        var registry = new AnalyzerRegistry([new StandardTextAnalyzer(), _analyzer]);

        registry.For("zh-CN").Should().BeSameAs(_analyzer);
        registry.For("ja").Should().BeOfType<CjkTextAnalyzer>().Which.SegmentsChinese.Should().BeFalse();
        registry.For("en").Should().BeOfType<StandardTextAnalyzer>();
    }

    [Fact]
    public void The_plugin__registers_the_analyser_for_its_languages()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Prism:Rag:Plugins:Load:Enabled:0"] = AnalysisCjkPlugin.PluginId }).Build();

        services.AddPrismRagPlugins(configuration, new Environment(), PluginCatalog.FromAssemblies(typeof(AnalysisCjkPlugin).Assembly));
        using var provider = services.BuildServiceProvider();

        provider.GetServices<ITextAnalyzer>().Should().ContainSingle().Which.Should().BeOfType<CjkTextAnalyzer>();
        new AnalysisCjkPlugin().Manifest.Implements.Should().Equal(PortId.TextAnalyzer);
    }

    private sealed class Environment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";

        public string ApplicationName { get; set; } = "PrismRag.Plugins.Analysis.Cjk.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
