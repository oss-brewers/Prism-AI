using Microsoft.Extensions.AI;
using PrismRag.Testing.Models;

namespace PrismRag.Testing.Tests.Models;

[Trait("Category", "Unit")]
public sealed class CassetteTests : IDisposable
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static readonly ChatOptions _options = new() { ModelId = "gpt-test", Temperature = 0.1f };

    private readonly string _folder = Directory.CreateTempSubdirectory("prismrag-cassette-").FullName;

    private string File => Path.Combine(_folder, "exchange.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task Record_then_replay__returns_the_same_response()
    {
        var cassette = new Cassette();
        using var model = new ScriptedChatClient().Reply("Revenue grew.").CallTool("lookup", new Dictionary<string, object?> { ["year"] = 2026 });
        using var recorder = new RecordingChatClient(model, cassette);
        var first = await recorder.GetResponseAsync(Question("What grew?"), _options, cancellationToken: Cancellation);
        var second = await recorder.GetResponseAsync(Question("Look it up."), _options, cancellationToken: Cancellation);
        cassette.Save(File);

        using var replay = new ReplayChatClient(Cassette.Load(File));
        var replayedFirst = await replay.GetResponseAsync(Question("What grew?"), _options, cancellationToken: Cancellation);
        var replayedSecond = await replay.GetResponseAsync(Question("Look it up."), _options, cancellationToken: Cancellation);

        replayedFirst.Text.Should().Be(first.Text);
        replayedFirst.Usage!.OutputTokenCount.Should().Be(first.Usage!.OutputTokenCount);
        replayedFirst.FinishReason.Should().Be(first.FinishReason);
        var call = replayedSecond.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().Should().ContainSingle().Subject;
        call.Name.Should().Be("lookup");
        second.FinishReason.Should().Be(ChatFinishReason.ToolCalls);
        replayedSecond.FinishReason.Should().Be(ChatFinishReason.ToolCalls);
    }

    [Fact]
    public async Task Record_then_replay__a_streamed_exchange__streams_the_same_text()
    {
        var cassette = new Cassette();
        using var model = new ScriptedChatClient().ReplyStreaming("Rev", "enue ", "grew.");
        using var recorder = new RecordingChatClient(model, cassette);
        var recorded = string.Empty;
        await foreach (var update in recorder.GetStreamingResponseAsync(Question("What grew?"), _options, cancellationToken: Cancellation))
        {
            recorded += update.Text;
        }

        using var replay = new ReplayChatClient(cassette);
        var replayed = string.Empty;
        await foreach (var update in replay.GetStreamingResponseAsync(Question("What grew?"), _options, cancellationToken: Cancellation))
        {
            replayed += update.Text;
        }

        recorded.Should().Be("Revenue grew.");
        replayed.Should().Be(recorded);
        cassette.Entries.Should().ContainSingle();
    }

    [Fact]
    public void KeyOf__ignores_what_changes_from_run_to_run()
    {
        var cassette = new Cassette();
        ChatMessage[] first =
        [
            new(ChatRole.User, "Look it up.") { MessageId = "msg_1", CreatedAt = DateTimeOffset.UnixEpoch },
            new(ChatRole.Assistant, [new FunctionCallContent("call_abc", "lookup", new Dictionary<string, object?> { ["year"] = 2026 })]),
            new(ChatRole.Tool, [new FunctionResultContent("call_abc", 42)]),
        ];
        ChatMessage[] second =
        [
            new(ChatRole.User, "Look it up.") { MessageId = "msg_9", CreatedAt = DateTimeOffset.UnixEpoch.AddYears(50) },
            new(ChatRole.Assistant, [new FunctionCallContent("call_xyz", "lookup", new Dictionary<string, object?> { ["year"] = 2026 })]),
            new(ChatRole.Tool, [new FunctionResultContent("call_xyz", 42)]) { AdditionalProperties = new() { ["latency"] = 12 } },
        ];

        cassette.KeyOf(second, _options).Should().Be(cassette.KeyOf(first, _options));
        cassette.KeyOf(first, new ChatOptions { ModelId = "gpt-test", Temperature = 0.1f, ConversationId = "conv_7" })
            .Should().Be(cassette.KeyOf(first, _options));
    }

    [Fact]
    public void KeyOf__changes_with_what_decides_the_answer()
    {
        var cassette = new Cassette();
        var key = cassette.KeyOf(Question("What grew?"), _options);
        var tool = AIFunctionFactory.Create(() => 42, "lookup");

        string[] others =
        [
            cassette.KeyOf(Question("What shrank?"), _options),
            cassette.KeyOf(Question("What grew?"), new ChatOptions { ModelId = "other", Temperature = 0.1f }),
            cassette.KeyOf(Question("What grew?"), new ChatOptions { ModelId = "gpt-test", Temperature = 0.9f }),
            cassette.KeyOf(Question("What grew?"), new ChatOptions { ModelId = "gpt-test", Temperature = 0.1f, Tools = [tool] }),
            cassette.KeyOf(Question("What grew?"), new ChatOptions { ModelId = "gpt-test", Temperature = 0.1f, ResponseFormat = ChatResponseFormat.Json }),
            cassette.KeyOf(Question("What grew?")),
            cassette.KeyOf([new ChatMessage(ChatRole.System, "What grew?")], _options),
            cassette.KeyOf([new ChatMessage(ChatRole.User, [new DataContent(new byte[] { 1, 2, 3 }, "image/png")])], _options),
            cassette.KeyOf([new ChatMessage(ChatRole.User, [new UriContent("https://example.org/a.png", "image/png")])], _options),
        ];

        others.Should().NotContain(key);
        others.Should().OnlyHaveUniqueItems();
        key.Should().MatchRegex("^[0-9a-f]{64}$");
    }

    [Fact]
    public async Task Replay__a_request_that_was_not_recorded__fails_with_a_diff()
    {
        var cassette = new Cassette();
        using var model = new ScriptedChatClient().Reply("Revenue grew.");
        using var recorder = new RecordingChatClient(model, cassette);
        await recorder.GetResponseAsync(Question("What grew in 2026?"), _options, cancellationToken: Cancellation);
        using var replay = new ReplayChatClient(cassette);

        var act = () => replay.GetResponseAsync(Question("What grew in 2027?"), _options, cancellationToken: Cancellation);

        var message = (await act.Should().ThrowAsync<CassetteMissException>()).Which.Message;
        message.Should().Contain("No recorded response matches this request");
        message.Should().Contain("-").And.Contain("What grew in 2026?");
        message.Should().Contain("+").And.Contain("What grew in 2027?");
        message.Should().NotContain("\"role\": \"user\"", "lines that are the same are left out of the diff");
    }

    [Fact]
    public async Task Replay__from_an_empty_cassette__says_that_it_is_empty()
    {
        using var replay = new ReplayChatClient(new Cassette());

        var act = () => replay.GetResponseAsync(Question("What grew?"), cancellationToken: Cancellation);

        (await act.Should().ThrowAsync<CassetteMissException>()).WithMessage("*The cassette is empty.*");
    }

    [Fact]
    public async Task Save__scrubs_secrets_from_the_stored_file()
    {
        var cassette = new Cassette().Scrub(@"acct-\d{6}", "[account]");
        using var model = new ScriptedChatClient().Reply("Your key sk-abcdefghijklmnop1234 belongs to acct-123456.");
        using var recorder = new RecordingChatClient(model, cassette);

        await recorder.GetResponseAsync(Question("Use Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.payload for acct-123456."), _options, cancellationToken: Cancellation);
        cassette.Save(File);

        var stored = await System.IO.File.ReadAllTextAsync(File, Cancellation);
        stored.Should().NotContain("sk-abcdefghijklmnop1234").And.NotContain("eyJhbGciOiJIUzI1NiJ9").And.NotContain("acct-123456");
        stored.Should().Contain("[scrubbed]").And.Contain("Bearer [scrubbed]").And.Contain("[account]");
    }

    [Fact]
    public async Task Replay__matches_a_request_whose_secret_differs_from_the_recorded_one()
    {
        var cassette = new Cassette();
        using var model = new ScriptedChatClient().Reply("Done.");
        using var recorder = new RecordingChatClient(model, cassette);
        await recorder.GetResponseAsync(Question("Call it with sk-aaaaaaaaaaaaaaaaaaaa."), _options, cancellationToken: Cancellation);
        using var replay = new ReplayChatClient(cassette);

        var response = await replay.GetResponseAsync(Question("Call it with sk-bbbbbbbbbbbbbbbbbbbb."), _options, cancellationToken: Cancellation);

        response.Text.Should().Be("Done.");
    }

    [Fact]
    public async Task Record__the_same_request_twice__keeps_the_last_response()
    {
        var cassette = new Cassette();
        using var model = new ScriptedChatClient().Reply("First.").Reply("Second.");
        using var recorder = new RecordingChatClient(model, cassette);

        await recorder.GetResponseAsync(Question("What grew?"), _options, cancellationToken: Cancellation);
        await recorder.GetResponseAsync(Question("What grew?"), _options, cancellationToken: Cancellation);

        cassette.Entries.Should().ContainSingle().Which.Response.Should().Contain("Second.");
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{"version":2,"entries":[]}""")]
    [InlineData("""{"version":1}""")]
    [InlineData("""{"version":1,"entries":[{"key":"abc"}]}""")]
    public void Load__a_file_that_is_not_a_cassette__fails_clearly(string content)
    {
        System.IO.File.WriteAllText(File, content);

        var act = () => Cassette.Load(File);

        act.Should().Throw<InvalidDataException>().WithMessage("*cassette*");
    }

    [Fact]
    public void ReplayChatClient__offers_itself_as_a_service_and_needs_a_cassette()
    {
        using var replay = new ReplayChatClient(new Cassette());

        replay.GetService(typeof(ReplayChatClient)).Should().BeSameAs(replay);
        replay.GetService(typeof(string)).Should().BeNull();
        FluentActions.Invoking(() => new ReplayChatClient(null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new RecordingChatClient(replay, null!)).Should().Throw<ArgumentNullException>();
    }

    private static ChatMessage[] Question(string text) => [new(ChatRole.User, text)];
}
