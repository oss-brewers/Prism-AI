using System.Text;

namespace PrismRag.SharedKernel.Tests;

public class ContentHashTests
{
    private const string EmptySha256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
    private const string AbcSha256 = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";

    [Theory]
    [InlineData("", EmptySha256)]
    [InlineData("abc", AbcSha256)]
    public void OfString__matches_the_published_sha256_vectors(string text, string expected)
    {
        var hash = ContentHash.OfString(text);

        hash.ToHex().Should().Be(expected);
        hash.ToString().Should().Be(expected);
        hash.Bytes.Length.Should().Be(ContentHash.ByteLength);
        hash.IsEmpty.Should().BeFalse();
    }

    [Fact]
    public async Task OfStreamAsync__agrees_with_OfString_and_OfBytes()
    {
        const string text = "Prism-RAG grounds every answer in governed content. ÄÖÜ 检索";
        var bytes = Encoding.UTF8.GetBytes(text);
        using var stream = new MemoryStream(bytes);

        var fromStream = await ContentHash.OfStreamAsync(stream, TestContext.Current.CancellationToken);

        fromStream.Should().Be(ContentHash.OfString(text));
        fromStream.Should().Be(ContentHash.OfBytes(bytes));
    }

    [Fact]
    public void FromBytes__the_bytes_of_a_hash__is_that_hash_and_keeps_its_own_copy()
    {
        var bytes = Convert.FromHexString(AbcSha256);

        var hash = ContentHash.FromBytes(bytes);
        bytes[0] = 0;

        hash.Should().Be(ContentHash.OfString("abc"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(31)]
    [InlineData(33)]
    public void FromBytes__not_32_bytes__is_refused(int length)
    {
        var act = () => ContentHash.FromBytes(new byte[length]);

        act.Should().Throw<ArgumentException>().WithMessage("*32 bytes*");
    }
    [Fact]
    public void Combine__is_order_sensitive_and_deterministic()
    {
        var first = ContentHash.OfString("first");
        var second = ContentHash.OfString("second");

        ContentHash.Combine(first, second).Should().Be(ContentHash.Combine(first, second));
        ContentHash.Combine(first, second).Should().NotBe(ContentHash.Combine(second, first));
        ContentHash.Combine(first).Should().NotBe(first);
    }

    [Fact]
    public void Combine__with_an_empty_hash__throws()
    {
        FluentActions.Invoking(() => ContentHash.Combine(ContentHash.OfString("a"), default)).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ToShortString__is_a_prefix_of_the_lower_case_base32_form()
    {
        var hash = ContentHash.OfString("abc");

        var whole = hash.ToShortString(ContentHash.MaximumShortLength);

        whole.Should().HaveLength(52).And.MatchRegex("^[a-z2-7]+$");
        hash.ToShortString().Should().HaveLength(ContentHash.DefaultShortLength).And.Be(whole[..26]);
        hash.ToShortString(8).Should().Be(whole[..8]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(53)]
    public void ToShortString__with_a_length_out_of_range__throws(int length)
    {
        FluentActions.Invoking(() => ContentHash.OfString("abc").ToShortString(length)).Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Default__is_empty_and_has_no_short_form()
    {
        ContentHash none = default;

        none.IsEmpty.Should().BeTrue();
        none.ToHex().Should().BeEmpty();
        none.GetHashCode().Should().Be(0);
        FluentActions.Invoking(() => none.ToShortString()).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Equality__is_by_content()
    {
        var left = ContentHash.OfString("same");
        var right = ContentHash.OfString("same");
        var other = ContentHash.OfString("other");

        (left == right).Should().BeTrue();
        (left != other).Should().BeTrue();
        left.Equals((object)right).Should().BeTrue();
        left.Equals("same").Should().BeFalse();
        left.GetHashCode().Should().Be(right.GetHashCode());
        (left == default).Should().BeFalse();
    }

    [Fact]
    public void OfString_and_OfStreamAsync__with_null__throw()
    {
        FluentActions.Invoking(() => ContentHash.OfString(null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Awaiting(() => ContentHash.OfStreamAsync(null!)).Should().ThrowAsync<ArgumentNullException>();
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("f", "my")]
    [InlineData("fo", "mzxq")]
    [InlineData("foo", "mzxw6")]
    [InlineData("foob", "mzxw6yq")]
    [InlineData("fooba", "mzxw6ytb")]
    [InlineData("foobar", "mzxw6ytboi")]
    public void Base32__matches_the_rfc_4648_vectors_in_lower_case_without_padding(string text, string expected)
    {
        Base32.Encode(Encoding.ASCII.GetBytes(text)).Should().Be(expected);
    }
}
