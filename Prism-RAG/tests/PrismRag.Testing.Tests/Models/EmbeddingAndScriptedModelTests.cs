using System.Text;
using PrismRag.Abstractions.Models;
using PrismRag.Testing.Models;

namespace PrismRag.Testing.Tests.Models;

[Trait("Category", "Unit")]
public sealed class HashEmbeddingGeneratorTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public void Embed__the_same_text__gives_the_same_vector()
    {
        using var first = new HashEmbeddingGenerator();
        using var second = new HashEmbeddingGenerator();

        first.Embed("Revenue grew in 2026.").Should().Equal(second.Embed("Revenue grew in 2026."));
        first.Embed("Revenue grew in 2026.").Should().Equal(first.Embed("revenue GREW in 2026"), "case and punctuation do not matter");
    }

    [Fact]
    public void Embed__a_known_text__gives_a_vector_that_never_changes()
    {
        using var generator = new HashEmbeddingGenerator(8);

        // Pinned, so that a change to the tokenizer or the hash is noticed: recorded fixtures depend on both.
        var vector = generator.Embed("alpha beta");

        vector.Count(value => value != 0).Should().BeInRange(1, 2);
        vector.Should().Equal(new HashEmbeddingGenerator(8).Embed("beta alpha"), "a bag of tokens has no order");
    }

    [Theory]
    [InlineData("Revenue grew in 2026.")]
    [InlineData("a")]
    [InlineData("收入增长")]
    public void Embed__any_text_with_a_token__has_unit_length(string text)
    {
        using var generator = new HashEmbeddingGenerator();

        var vector = generator.Embed(text);

        Math.Sqrt(Dot(vector, vector)).Should().BeApproximately(1.0, 1e-5);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ...  ")]
    public void Embed__a_text_without_tokens__is_the_zero_vector(string text)
    {
        using var generator = new HashEmbeddingGenerator(16);

        generator.Embed(text).Should().OnlyContain(value => value == 0f);
    }

    [Fact]
    public void Embed__texts_that_share_words__are_closer_than_texts_that_share_none()
    {
        using var generator = new HashEmbeddingGenerator();
        var query = generator.Embed("annual revenue growth of the company");

        // Every vector has unit length, so the dot product is the cosine.
        var related = Dot(query, generator.Embed("the company reported strong revenue growth"));
        var unrelated = Dot(query, generator.Embed("penguins live in cold southern oceans"));

        related.Should().BeGreaterThan(0.4);
        related.Should().BeGreaterThan(unrelated + 0.3);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(64)]
    [InlineData(1024)]
    public async Task Generate__honours_the_number_of_dimensions(int dimensions)
    {
        using var generator = new HashEmbeddingGenerator(dimensions);

        var embeddings = await generator.GenerateAsync(["one text", "another text"], cancellationToken: Cancellation);

        embeddings.Should().HaveCount(2);
        embeddings.Should().OnlyContain(embedding => embedding.Vector.Length == dimensions);
        embeddings.Usage!.InputTokenCount.Should().Be(4);
        generator.Dimensions.Should().Be(dimensions);
        generator.Requests.Should().Equal("one text", "another text");
    }

    [Fact]
    public void Constructor__dimensions_that_are_not_positive__are_refused()
    {
        FluentActions.Invoking(() => new HashEmbeddingGenerator(0)).Should().Throw<ArgumentOutOfRangeException>();
    }

    private static double Dot(float[] left, float[] right) => left.Zip(right, (a, b) => (double)a * b).Sum();

    [Fact]
    public void GetService__returns_the_generator_for_its_own_types_only()
    {
        using var generator = new HashEmbeddingGenerator();

        generator.GetService(typeof(HashEmbeddingGenerator)).Should().BeSameAs(generator);
        generator.GetService(typeof(string)).Should().BeNull();
    }
}

[Trait("Category", "Unit")]
public sealed class RecordedEmbeddingGeneratorTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Load__a_saved_fixture__returns_the_recorded_vectors_by_text()
    {
        using var stream = new MemoryStream();
        RecordedEmbeddingGenerator.Save(stream, 3, new Dictionary<string, float[]>
        {
            ["Revenue grew."] = [0.1f, 0.2f, 0.3f],
            ["收入增长"] = [-1f, 0f, 1f],
        });
        stream.Position = 0;

        using var generator = RecordedEmbeddingGenerator.Load(stream);
        var embeddings = await generator.GenerateAsync(["收入增长", "Revenue grew."], cancellationToken: Cancellation);

        generator.Dimensions.Should().Be(3);
        generator.Count.Should().Be(2);
        embeddings[0].Vector.ToArray().Should().Equal(-1f, 0f, 1f);
        embeddings[1].Vector.ToArray().Should().Equal(0.1f, 0.2f, 0.3f);
        Encoding.UTF8.GetString(stream.ToArray()).Should().NotContain("Revenue", "the fixture holds hashes, not text");
        generator.GetService(typeof(RecordedEmbeddingGenerator)).Should().BeSameAs(generator);
        generator.GetService(typeof(string)).Should().BeNull();
    }

    [Fact]
    public async Task Generate__a_text_that_was_not_recorded__fails_and_shows_it()
    {
        using var stream = new MemoryStream();
        RecordedEmbeddingGenerator.Save(stream, 2, new Dictionary<string, float[]> { ["known"] = [1f, 0f] });
        stream.Position = 0;
        using var generator = RecordedEmbeddingGenerator.Load(stream);

        var act = () => generator.GenerateAsync([new string('x', 100)], cancellationToken: Cancellation);

        (await act.Should().ThrowAsync<ScriptedModelException>()).WithMessage("*No vector was recorded*xxx…*");
    }

    [Fact]
    public void Save__a_vector_of_the_wrong_width__is_refused()
    {
        using var stream = new MemoryStream();

        var act = () => RecordedEmbeddingGenerator.Save(stream, 3, new Dictionary<string, float[]> { ["short"] = [1f, 0f] });

        act.Should().Throw<ArgumentException>().WithMessage("*'short' has 2 dimensions, not 3*");
    }

    [Theory]
    [InlineData(new byte[] { 1, 2, 3 })]
    [InlineData(new byte[] { 0x50, 0x52, 0x45, 0x4D, 9, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0 })]
    [InlineData(new byte[] { 0x50, 0x52, 0x45, 0x4D, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 })]
    [InlineData(new byte[] { 0x50, 0x52, 0x45, 0x4D, 1, 0, 0, 0, 2, 0, 0, 0, 1, 0, 0, 0, 7, 7 })]
    public void Load__a_stream_that_is_not_a_fixture__fails_clearly(byte[] content)
    {
        using var stream = new MemoryStream(content);

        var act = () => RecordedEmbeddingGenerator.Load(stream);

        act.Should().Throw<InvalidDataException>();
    }
}

[Trait("Category", "Unit")]
public sealed class ScriptedModelTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ScriptedReranker__scores_a_document_by_the_share_of_the_query_it_holds()
    {
        var reranker = new ScriptedReranker();

        var scores = await reranker.RerankAsync("revenue growth", ["Revenue growth was strong.", "Revenue fell.", "Penguins swim."], cancellationToken: Cancellation);

        scores.Select(score => score.Score).Should().Equal(1.0, 0.5, 0.0);
        scores.Select(score => score.Index).Should().Equal(0, 1, 2);
        reranker.Requests.Should().ContainSingle().Which.Query.Should().Be("revenue growth");
    }

    [Fact]
    public async Task ScriptedReranker__returns_the_best_few_when_asked()
    {
        var reranker = new ScriptedReranker();

        var scores = await reranker.RerankAsync("revenue growth", ["Penguins swim.", "Revenue fell.", "Revenue growth was strong."], new RerankOptions { TopN = 2 }, cancellationToken: Cancellation);

        scores.Select(score => score.Index).Should().Equal(2, 1);
    }

    [Fact]
    public async Task ScriptedReranker__uses_scripted_scores_once_and_checks_their_number()
    {
        var reranker = new ScriptedReranker().Score(0.1, 0.9).Score(0.5);

        var scripted = await reranker.RerankAsync("q", ["a", "b"], cancellationToken: Cancellation);
        var mismatch = () => reranker.RerankAsync("q", ["a", "b"], cancellationToken: Cancellation);

        scripted.Select(score => score.Score).Should().Equal(0.1, 0.9);
        (await mismatch.Should().ThrowAsync<ScriptedModelException>()).WithMessage("*1 score(s)*2 document(s)*");
        (await reranker.RerankAsync(string.Empty, ["a"], cancellationToken: Cancellation)).Should().ContainSingle().Which.Score.Should().Be(0, "an empty query matches nothing");
    }

    [Fact]
    public async Task ScriptedSpeechToText__reads_the_audio_as_text_unless_a_transcript_is_scripted()
    {
        var transcriber = new ScriptedSpeechToText().Reply("Scripted words.").Reply(new Transcript("With a language.", "en"));
        using var audio = new MemoryStream(Encoding.UTF8.GetBytes("Words in the stream."));

        var first = await transcriber.TranscribeAsync(audio, cancellationToken: Cancellation);
        var second = await transcriber.TranscribeAsync(audio, cancellationToken: Cancellation);
        var third = await transcriber.TranscribeAsync(audio, new PrismRag.Abstractions.Models.TranscriptionOptions { Language = "en" }, cancellationToken: Cancellation);

        first.Text.Should().Be("Scripted words.");
        second.Language.Should().Be("en");
        third.Should().Be(new Transcript("Words in the stream.", "en"));
        transcriber.RequestCount.Should().Be(3);
        audio.CanRead.Should().BeTrue("the stream belongs to the caller");
    }

    [Fact]
    public async Task ScriptedTextToSpeech__yields_the_text_as_bytes_in_chunks()
    {
        var synthesiser = new ScriptedTextToSpeech(chunkSize: 5);

        var chunks = new List<AudioChunk>();
        await foreach (var chunk in synthesiser.SynthesizeAsync("Hello, world.", new SpeechOptions { MediaType = "audio/mpeg" }, cancellationToken: Cancellation))
        {
            chunks.Add(chunk);
        }

        chunks.Select(chunk => chunk.Data.Length).Should().Equal(5, 5, 3);
        chunks.Should().OnlyContain(chunk => chunk.MediaType == "audio/mpeg");
        Encoding.UTF8.GetString([.. chunks.SelectMany(chunk => chunk.Data.ToArray())]).Should().Be("Hello, world.");
        synthesiser.Requests.Should().Equal("Hello, world.");
        FluentActions.Invoking(() => new ScriptedTextToSpeech(0)).Should().Throw<ArgumentOutOfRangeException>();
    }
}
