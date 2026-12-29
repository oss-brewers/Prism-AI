namespace PrismRag.Retrieval;

/// <summary>The settings of retrieval (design document 06), under <c>Prism:Rag:Retrieval</c>.</summary>
internal sealed class RetrievalOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Prism:Rag:Retrieval";

    /// <summary>Query analysis, step 500 (design document 06, section 5).</summary>
    public QueryAnalysisOptions Analysis { get; set; } = new();

    /// <summary>Fusion and ranking, steps 600 and 800 (design document 06, sections 6.1 and 8).</summary>
    public Ranking.RankingOptions Ranking { get; set; } = new();

    /// <summary>Recall and the pipeline around it, steps 500 to 700 (design document 06, sections 5 to 7).</summary>
    public Pipeline.PipelineOptions Pipeline { get; set; } = new();

    /// <summary>Similarity attribution of citations (design document 06, section 13).</summary>
    public Citations.AttributionOptions Citations { get; set; } = new();

    public Reading.ChunkReadingOptions Reading { get; set; } = new();

    /// <summary>The first problem of the settings, or null when they are valid.</summary>
    public string? Problem() => Analysis.Problem() ?? Ranking.Problem() ?? Pipeline.Problem() ?? Citations.Problem() ?? Reading.Problem();
}

/// <summary>The numbers of query analysis (design document 06, section 5), each with the default the design gives.</summary>
internal sealed class QueryAnalysisOptions
{
    /// <summary>The share of the general inverse document frequency in a term's weight.</summary>
    public double GeneralIdfShare { get; set; } = 0.3;

    /// <summary>The share of the corpus's inverse document frequency; the general one stands in when the store has none.</summary>
    public double CorpusIdfShare { get; set; } = 0.7;

    /// <summary>The factor of a number or an alphanumeric identifier.</summary>
    public double IdentifierFactor { get; set; } = 2.0;

    /// <summary>The factor of a capitalised or quoted term.</summary>
    public double EmphasisFactor { get; set; } = 1.5;

    /// <summary>The factor of a stop word.</summary>
    public double StopWordFactor { get; set; } = 0.1;

    /// <summary>The most terms a query keeps, the highest-weighted.</summary>
    public int MaximumTerms { get; set; } = 32;

    /// <summary>The most synonyms a term adds.</summary>
    public int MaximumSynonymsPerTerm { get; set; } = 3;

    /// <summary>The weight of a synonym, as a share of its term's.</summary>
    public double SynonymWeight { get; set; } = 0.2;

    /// <summary>How far apart the two terms of a proximity phrase may be.</summary>
    public int PhraseSlop { get; set; } = 2;

    /// <summary>The boost of a phrase, times the larger weight of its terms.</summary>
    public double PhraseBoost { get; set; } = 1.5;

    /// <summary>The boost of the group of the main terms.</summary>
    public double MainTermBoost { get; set; } = 5;

    /// <summary>The boost of the group of the synonyms.</summary>
    public double SynonymBoost { get; set; } = 0.7;

    /// <summary>The share of the terms a record must match.</summary>
    public double MinimumShouldMatch { get; set; } = 0.3;

    /// <summary>The boost of a match in <c>keywords</c>, taken whole.</summary>
    public double KeywordsExactBoost { get; set; } = 30;

    /// <summary>The boost of an analysed match in <c>keywords</c>.</summary>
    public double KeywordsBoost { get; set; } = 20;

    /// <summary>The boost of a match in <c>questions</c>.</summary>
    public double QuestionsBoost { get; set; } = 20;

    /// <summary>The boost of a match in <c>title</c>.</summary>
    public double TitleBoost { get; set; } = 2;

    /// <summary>The boost of a match in <c>text</c>.</summary>
    public double TextBoost { get; set; } = 2;

    /// <summary>The boost of a match of a fine-grained token in <c>text</c>.</summary>
    public double FineTextBoost { get; set; } = 1;

    /// <summary>The first problem of the settings, or null when they are valid.</summary>
    public string? Problem()
    {
        if (GeneralIdfShare < 0 || CorpusIdfShare < 0 || Math.Abs(GeneralIdfShare + CorpusIdfShare - 1) > 1e-9)
        {
            return "The general and the corpus shares of a term's weight are not negative and add up to 1.";
        }

        if (MaximumTerms < 1 || MaximumSynonymsPerTerm < 0 || PhraseSlop < 0)
        {
            return "A query keeps at least one term; the synonyms per term and the phrase slop are not negative.";
        }

        if (MinimumShouldMatch is < 0 or > 1)
        {
            return "The minimum share of matching terms is from 0 to 1.";
        }

        double[] positive = [IdentifierFactor, EmphasisFactor, StopWordFactor, SynonymWeight, PhraseBoost, MainTermBoost, SynonymBoost, KeywordsExactBoost, KeywordsBoost, QuestionsBoost, TitleBoost, TextBoost, FineTextBoost];
        return positive.Any(value => value <= 0) ? "The factors, weights and boosts of query analysis are more than zero." : null;
    }
}
