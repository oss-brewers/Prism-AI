using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Documents;

namespace PrismRag.Plugins.Enrichment.Tests;

/// <summary>
/// The default prompts against recorded answers (WP-5.9): for each of three documents, the enrichers its settings turn on are
/// run with a model that answers only a prompt holding what the recording expects of it, so a change to a default prompt
/// that loses a placeholder or an instruction fails here; the fields the enrichers write must be those recorded.
/// </summary>
[Trait("Category", "Component")]
public sealed class EnrichmentCassetteTests
{
    private static readonly IChunkEnricher[] _enrichers = [new KeywordEnricher(), new QuestionEnricher(), new SummaryEnricher(), new MetadataEnricher()];

    public static TheoryData<string> Cassettes => [.. Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Cassettes"), "*.json").Select(path => Path.GetFileNameWithoutExtension(path)!).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Cassettes))]
    public async Task The_default_prompts__give_the_recorded_fields(string cassette)
    {
        using var recording = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Cassettes", cassette + ".json"), TestContext.Current.CancellationToken));
        var root = recording.RootElement;
        var chunks = root.GetProperty("chunks").EnumerateArray().Select((chunk, index) => new Chunk
        {
            Id = $"c{index}",
            Kind = ChunkKind.Text,
            Ordinal = index,
            Text = chunk.GetProperty("text").GetString()!,
            HeadingPath = [.. chunk.GetProperty("headingPath").EnumerateArray().Select(item => item.GetString()!)],
        }).ToList();
        var model = new ReplayChatClient(root.GetProperty("answers"));

        foreach (var enricher in _enrichers.Where(enricher => root.GetProperty("settings").TryGetProperty(enricher.Descriptor.Id, out _)))
        {
            var context = new TestEnrichment(root.GetProperty("settings").GetProperty(enricher.Descriptor.Id).GetRawText(), model);
            await enricher.EnrichAsync(context, chunks, TestContext.Current.CancellationToken);
            context.Warnings.Should().BeEmpty($"the {enricher.Descriptor.Id} enricher of {cassette} reads every recorded answer");
        }

        var expected = root.GetProperty("expected").EnumerateArray().ToList();
        expected.Should().HaveCount(chunks.Count);
        for (var index = 0; index < chunks.Count; index++)
        {
            foreach (var field in expected[index].EnumerateObject())
            {
                var actual = JsonSerializer.SerializeToElement(chunks[index].Fields.GetValueOrDefault(field.Name));
                JsonSerializer.Serialize(actual).Should().Be(JsonSerializer.Serialize(field.Value), $"chunk {index} of {cassette} has the recorded {field.Name}");
            }
        }

        model.Unused.Should().BeEmpty("every recorded answer was asked for");
    }

    // A model that answers a prompt with the first recorded answer whose expectations the prompt meets, and fails one it
    // does not recognise.
    private sealed class ReplayChatClient(JsonElement answers) : IChatClient
    {
        private readonly List<(string[] Match, string Answer)> _answers = [.. answers.EnumerateArray().Select(answer => (answer.GetProperty("match").EnumerateArray().Select(item => item.GetString()!).ToArray(), answer.GetProperty("answer").GetString()!))];
        private readonly HashSet<int> _used = [];
        private readonly Lock _lock = new();

        public IEnumerable<string> Unused
        {
            get
            {
                lock (_lock)
                {
                    return [.. _answers.Where((_, index) => !_used.Contains(index)).Select(answer => string.Join(" / ", answer.Match))];
                }
            }
        }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var prompt = messages.Last(message => message.Role == ChatRole.User).Text;
            lock (_lock)
            {
                var index = _answers.FindIndex(answer => answer.Match.All(part => prompt.Contains(part, StringComparison.Ordinal)));
                if (index < 0)
                {
                    throw new InvalidOperationException($"No recorded answer fits the prompt:\n{prompt}");
                }

                _used.Add(index);
                return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, _answers[index].Answer)));
            }
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
