using PrismRag.Abstractions.Documents;

namespace PrismRag.Conformance;

/// <summary>The fixture of <c>TCK-ANALYZER</c>.</summary>
public abstract class TextAnalyzerFixture : ConformanceFixture
{
    /// <summary>The analyser under test.</summary>
    public abstract ITextAnalyzer Analyzer { get; }

    /// <summary>Texts in the languages the analyser serves, by language. The kit's own samples unless a fixture has better ones.</summary>
    public virtual IReadOnlyList<(string Language, string Text)> Samples { get; } =
    [
        ("en", "The quick brown foxes were running over 3 fences; see AB-123 and v2.1 at https://example.org/a_b."),
        ("de", "Die Häuser der Straße wurden 2026 renoviert, sagte Frau Müller über die Größe."),
        ("fr", "L'homme et les chevaux arrivèrent à l'école pour les grandes vacances d'été."),
        ("es", "Los niños jugaban en las ciudades españolas durante el año 1999."),
        ("ja", "太陽光発電とカタカナ、ひらがな、漢字の混在した文章です。"),
        ("und", "Ｆｕｌｌｗｉｄｔｈ ＡＢＣ １２３, ﬁnance, ① café naïve été Ünïcödé"),
    ];
}

/// <summary>
/// <c>TCK-ANALYZER</c>: what every text analyser must do (design document 03, section 12). Derive one class per
/// analyser and supply a fixture.
/// </summary>
/// <typeparam name="TFixture">The fixture that creates the analyser.</typeparam>
public abstract class TextAnalyzerConformanceTests<TFixture>(TFixture fixture) : ConformanceTests<TFixture>(fixture)
    where TFixture : TextAnalyzerFixture
{
    private static readonly AnalysisMode[] _modes = [AnalysisMode.Index, AnalysisMode.Query, AnalysisMode.Fine];

    private ITextAnalyzer AnalyzerFor(string language) => Fixture.Analyzer.ForLanguage(language);

    [Fact]
    public void Offsets__map_every_token_back_to_the_source_text_it_was_made_from()
    {
        foreach (var (language, text) in Fixture.Samples)
        {
            var analyzer = AnalyzerFor(language);
            foreach (var mode in _modes)
            {
                foreach (var token in analyzer.Analyze(text, mode))
                {
                    token.Start.Should().BeInRange(0, text.Length - 1, $"of '{token.Text}' in {language} ({mode})");
                    token.Length.Should().BePositive();
                    (token.Start + token.Length).Should().BeLessThanOrEqualTo(text.Length);
                    var span = text.Substring(token.Start, token.Length);
                    analyzer.Analyze(span, AnalysisMode.Fine).Select(again => again.Text).Should().Contain(token.Text, $"the token '{token.Text}' is made from '{span}' in {language} ({mode})");
                }
            }
        }
    }

    [Fact]
    public void Analysis__is_idempotent_on_its_own_output()
    {
        foreach (var (language, text) in Fixture.Samples)
        {
            var analyzer = AnalyzerFor(language);
            var tokens = analyzer.Analyze(text, AnalysisMode.Index).Select(token => token.Text).ToList();

            var again = analyzer.Analyze(string.Join(' ', tokens), AnalysisMode.Index).Select(token => token.Text);

            again.Should().Equal(tokens, $"analysing the tokens of the {language} sample again changes nothing");
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t\r\n    ")]
    [InlineData(".,;:!? - — ()[]{}")]
    public void Empty_whitespace_and_punctuation__give_no_tokens(string text)
    {
        foreach (var mode in _modes)
        {
            Fixture.Analyzer.Analyze(text, mode).Should().BeEmpty();
        }
    }

    [Fact]
    public void A_very_long_token__neither_fails_nor_points_outside_the_text()
    {
        var text = $"before {new string('x', 100_000)} after";

        var tokens = Fixture.Analyzer.Analyze(text, AnalysisMode.Index);

        tokens.Should().OnlyContain(token => token.Start >= 0 && token.Start + token.Length <= text.Length);
        tokens.Select(token => token.Text).Should().Contain(["before", "after"]);
    }

    [Fact]
    public void Analysis__is_deterministic_and_keeps_the_order_of_the_text()
    {
        foreach (var (language, text) in Fixture.Samples)
        {
            var first = AnalyzerFor(language).Analyze(text, AnalysisMode.Index);
            var second = AnalyzerFor(language).Analyze(text, AnalysisMode.Index);

            second.Should().Equal(first);
            first.Select(token => token.Start).Should().BeInAscendingOrder();
            first.Should().OnlyContain(token => token.Weight > 0);
        }
    }

    [Fact]
    public void A_query__never_holds_more_tokens_than_the_index_holds_for_the_same_text()
    {
        foreach (var (language, text) in Fixture.Samples)
        {
            var analyzer = AnalyzerFor(language);

            analyzer.Analyze(text, AnalysisMode.Query).Count.Should().BeLessThanOrEqualTo(analyzer.Analyze(text, AnalysisMode.Index).Count);
            analyzer.Analyze(text, AnalysisMode.Fine).Count.Should().BeGreaterThanOrEqualTo(analyzer.Analyze(text, AnalysisMode.Index).Count);
        }
    }
}
