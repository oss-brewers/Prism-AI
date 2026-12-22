using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Conformance;

namespace PrismRag.Plugins.Chunking.Tests;

public sealed class TokenFixture : ChunkerFixture
{
    public override IChunker Chunker { get; } = new TokenChunker();

    public override JsonElement? Settings { get; } = JsonDocument.Parse("""{"chunkSize":64}""").RootElement;

    public override int TokenBudget => 64;
}

/// <summary>The token chunker with an overlap of a fifth, over documents whose sentences give it pieces to repeat.</summary>
public sealed class OverlappingTokenFixture : ChunkerFixture
{
    public override IChunker Chunker { get; } = new TokenChunker();

    public override JsonElement? Settings { get; } = JsonDocument.Parse("""{"chunkSize":64,"overlapPercent":20,"delimiters":"\n!?`. `"}""").RootElement;

    public override int TokenBudget => 64;

    public override double Overlap => 0.2;

    public override IReadOnlyList<ParsedDocument> Documents { get; } = [.. ChunkerSamples.Documents, Samples.Sentences(40)];
}

public sealed class OneFixture : ChunkerFixture
{
    public override IChunker Chunker { get; } = new OneChunker();

    public override JsonElement? Settings => null;

    public override int TokenBudget => int.MaxValue;
}

[Trait("Category", "Conformance")]
public sealed class TokenChunkerConformance(TokenFixture fixture) : ChunkerConformanceTests<TokenFixture>(fixture), IClassFixture<TokenFixture>;

[Trait("Category", "Conformance")]
public sealed class OverlappingTokenChunkerConformance(OverlappingTokenFixture fixture) : ChunkerConformanceTests<OverlappingTokenFixture>(fixture), IClassFixture<OverlappingTokenFixture>;

[Trait("Category", "Conformance")]
public sealed class OneChunkerConformance(OneFixture fixture) : ChunkerConformanceTests<OneFixture>(fixture), IClassFixture<OneFixture>;
