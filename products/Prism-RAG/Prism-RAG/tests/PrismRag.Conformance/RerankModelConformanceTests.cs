using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;

namespace PrismRag.Conformance;

/// <summary>A rerank request as the provider received it.</summary>
/// <param name="Query">The query.</param>
/// <param name="Documents">The documents, in order.</param>
/// <param name="TopN">How many of the best it asked for, when it said.</param>
public sealed record WireRerankRequest(string Query, IReadOnlyList<string> Documents, int? TopN);

/// <summary>How a fixture scripts its provider's rerank endpoint, in the provider's wire protocol.</summary>
public interface IRerankWire
{
    /// <summary>The requests received, in order.</summary>
    IReadOnlyList<WireRerankRequest> Requests { get; }

    /// <summary>Forgets what was scripted and received.</summary>
    void Reset();

    /// <summary>
    /// The next answer: the score of each document by its index, which the provider may list in any order; listed in
    /// reverse when <paramref name="reversed"/>.
    /// </summary>
    void Scores(IReadOnlyList<double> scores, bool reversed = false);

    /// <summary>The next answer: an error status, with a time to try again when given.</summary>
    void Error(int status, TimeSpan? retryAfter = null);
}

/// <summary>A rerank model of a provider, its instance, and its scripted wire.</summary>
public abstract class RerankModelFixture : ConformanceFixture
{
    /// <summary>The provider's rerank factory.</summary>
    public abstract IRerankModelFactory Factory { get; }

    /// <summary>The instance the model is reached through.</summary>
    public abstract ProviderInstance Instance { get; }

    /// <summary>The model.</summary>
    public abstract ModelDescriptor Model { get; }

    /// <summary>The scripted endpoint.</summary>
    public abstract IRerankWire Wire { get; }
}

/// <summary>
/// The conformance kit of rerank models (<c>TCK-MODEL-RERANK</c>, design document 03, section 10): one score per document,
/// in the documents' order whatever order the provider lists them in, normalised to 0–1; no request for no documents; the
/// provider's errors mapped to the port's failures.
/// </summary>
/// <typeparam name="TFixture">The fixture of the provider.</typeparam>
public abstract class RerankModelConformanceTests<TFixture> : ConformanceTests<TFixture>
    where TFixture : RerankModelFixture
{
    /// <summary>Gives the kit its fixture, and resets the scripted server for the case.</summary>
    protected RerankModelConformanceTests(TFixture fixture)
        : base(fixture) => fixture?.Wire.Reset();

    private IReranker Reranker() => Fixture.Factory.CreateReranker(Fixture.Instance, Fixture.Model);

    [Fact]
    public async Task One_score_per_document__by_its_index__the_query_and_documents_sent_in_order()
    {
        Fixture.Wire.Scores([0.1, 0.9, 0.5]);

        var scores = await Reranker().RerankAsync("solar power", ["wind", "solar panels", "power lines"], cancellationToken: Cancellation);

        scores.Select(score => score.Index).Should().Equal(0, 1, 2);
        scores.Select(score => score.Score).Should().Equal(0.1, 0.9, 0.5);
        var request = Fixture.Wire.Requests.Single();
        request.Query.Should().Be("solar power");
        request.Documents.Should().Equal("wind", "solar panels", "power lines");
    }

    [Fact]
    public async Task The_scores__do_not_depend_on_the_order_the_provider_lists_them_in()
    {
        Fixture.Wire.Scores([0.2, 0.7, 0.4], reversed: true);

        var scores = await Reranker().RerankAsync("q", ["a", "b", "c"], cancellationToken: Cancellation);

        scores.ToDictionary(score => score.Index, score => score.Score).Should().Equal(new Dictionary<int, double> { [0] = 0.2, [1] = 0.7, [2] = 0.4 });
    }

    [Fact]
    public async Task Raw_scores__are_normalised_to_0_to_1__keeping_their_order()
    {
        Fixture.Wire.Scores([-3.0, 4.5, 0.0]);

        var scores = await Reranker().RerankAsync("q", ["a", "b", "c"], cancellationToken: Cancellation);

        scores.Should().OnlyContain(score => score.Score >= 0 && score.Score <= 1);
        scores.OrderByDescending(score => score.Score).Select(score => score.Index).Should().Equal(1, 2, 0);
    }

    [Fact]
    public async Task No_documents__give_no_scores_and_no_request()
    {
        var scores = await Reranker().RerankAsync("q", [], cancellationToken: Cancellation);

        scores.Should().BeEmpty();
        Fixture.Wire.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Errors__map_to_the_port_failures()
    {
        var reranker = Reranker();
        Fixture.Wire.Error(401);
        Fixture.Wire.Error(429, TimeSpan.FromSeconds(3));
        Fixture.Wire.Error(503);

        var refused = () => reranker.RerankAsync("q", ["a"], cancellationToken: Cancellation);
        await refused.Should().ThrowAsync<PermanentPortException>();
        (await refused.Should().ThrowAsync<ThrottledPortException>()).Which.RetryAfter.Should().Be(TimeSpan.FromSeconds(3));
        (await refused.Should().ThrowAsync<TransientPortException>()).Which.Should().NotBeOfType<ThrottledPortException>();
    }
}
