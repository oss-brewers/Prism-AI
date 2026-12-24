using System.Net;
using System.Text;
using Prism.Agents.Security;

namespace Prism.Agents.Tests.Net;

/// <summary>WP-2.6: an answer is read through a cap (design 06, sections 5 and 8; NFR-REL-3). Prism-RAG's <c>CappedContent</c> had no test of its own.</summary>
[Trait("Category", "Unit")]
public sealed class CappedContentTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("short", 10, "short", false)]
    [InlineData("exactly-10", 10, "exactly-10", false)]
    [InlineData("longer than ten", 10, "longer tha", true)]
    [InlineData("anything", 0, "", true)]
    [InlineData("", 0, "", false)]
    public async Task A_body_is_read_up_to_the_limit_and_says_whether_it_was_cut(string body, long limit, string text, bool truncated)
    {
        using var response = Answer(Encoding.UTF8.GetBytes(body), "text/plain; charset=utf-8");
        (await CappedContent.ReadAsStringAsync(response, limit, Ct)).Should().Be((text, truncated));
    }

    [Fact]
    public async Task A_character_cut_at_the_limit_is_dropped_not_replaced()
    {
        using var response = Answer(Encoding.UTF8.GetBytes("aé€😀"), "text/plain");
        (await CappedContent.ReadAsStringAsync(response, 2, Ct)).Should().Be(("a", true));
        using var again = Answer(Encoding.UTF8.GetBytes("aé€😀"), "text/plain");
        (await CappedContent.ReadAsStringAsync(again, 5, Ct)).Should().Be(("aé", true));
        using var whole = Answer(Encoding.UTF8.GetBytes("aé€😀"), "text/plain");
        (await CappedContent.ReadAsStringAsync(whole, 9, Ct)).Should().Be(("aé€", true));
    }

    [Fact]
    public async Task The_answers_character_set_is_honoured_and_an_unknown_one_falls_back_to_UTF8()
    {
        using var latin = Answer(Encoding.Latin1.GetBytes("café"), "text/plain; charset=iso-8859-1");
        (await CappedContent.ReadAsStringAsync(latin, 100, Ct)).Text.Should().Be("café");
        using var unknown = Answer(Encoding.UTF8.GetBytes("café"), "text/plain; charset=\"no-such-set\"");
        (await CappedContent.ReadAsStringAsync(unknown, 100, Ct)).Text.Should().Be("café");
    }

    [Fact]
    public async Task Bytes_are_read_up_to_the_limit_and_the_rest_is_not_read()
    {
        var source = new CountingStream(new byte[1_000_000]);
        using var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(source) };
        var (bytes, truncated) = await CappedContent.ReadAsBytesAsync(response, 1000, Ct);
        (bytes.Length, truncated).Should().Be((1000, true));
        source.Consumed.Should().BeLessThan(200_000, "the body past the limit is not read");
        var bad = async () => await CappedContent.ReadAsBytesAsync(response, -1, Ct);
        await bad.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    private static HttpResponseMessage Answer(byte[] body, string type)
    {
        var content = new ByteArrayContent(body);
        content.Headers.TryAddWithoutValidation("Content-Type", type);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private sealed class CountingStream(byte[] data) : MemoryStream(data)
    {
        public long Consumed { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = await base.ReadAsync(buffer, cancellationToken);
            Consumed += count;
            return count;
        }
    }
}
