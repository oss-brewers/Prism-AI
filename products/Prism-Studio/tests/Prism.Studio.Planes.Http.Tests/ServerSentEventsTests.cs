using System.Text;

namespace Prism.Studio.Planes.Http.Tests;

/// <summary>T12.3: the reader of server-sent events the agent and run planes follow streams with.</summary>
public sealed class ServerSentEventsTests
{
    private static async Task<List<SseFrame>> ReadAsync(string text)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text));
        return await ServerSentEvents.ReadAsync(stream, TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Frames_carry_their_id_type_and_data_and_comments_are_skipped()
    {
        var frames = await ReadAsync(": keep-alive\n\nid: 7\nevent: run.started\ndata: {\"a\":1}\n\n: heartbeat\nevent: content.delta\ndata:{\"b\":2}\n\n");
        frames.Should().HaveCount(2);
        frames[0].Should().Be(new SseFrame("7", "run.started", "{\"a\":1}"));
        frames[1].Id.Should().BeNull("a transient event has no identifier");
        frames[1].Data.Should().Be("{\"b\":2}");
    }

    [Fact]
    public async Task Data_lines_are_joined_and_a_last_frame_without_a_blank_line_is_read()
    {
        var frames = await ReadAsync("data: one\ndata: two\nretry: 10\nunknown\n\ndata: [DONE]");
        frames.Select(f => f.Data).Should().Equal("one\ntwo", "[DONE]");
        frames[0].Event.Should().Be("message");
    }
}
