using System.Text;
using PrismRag.SharedKernel.Paging;

namespace PrismRag.SharedKernel.Tests.Paging;

public class CursorTests
{
    private static readonly byte[] _key = Encoding.UTF8.GetBytes("a signing key that only the server knows");
    private static readonly byte[] _otherKey = Encoding.UTF8.GetBytes("another key entirely");

    [Fact]
    public void Decode__of_an_encoded_payload__round_trips()
    {
        var token = Cursor.Encode("created_at=2026-11-24T10:00:00Z;id=ds_1", _key);

        Cursor.DecodeString(token, _key).Value.Should().Be("created_at=2026-11-24T10:00:00Z;id=ds_1");
        Cursor.Decode(Cursor.Encode([1, 2, 3], _key), _key).Value.Should().Equal(1, 2, 3);
        Cursor.Decode(Cursor.Encode([], _key), _key).Value.Should().BeEmpty();
    }

    [Fact]
    public void Encode__produces_an_opaque_url_safe_token()
    {
        var token = Cursor.Encode("id=ds_1", _key);

        token.Should().MatchRegex("^[A-Za-z0-9_-]+$");
        token.Should().NotContain("ds_1");
    }

    [Fact]
    public void Decode__of_a_tampered_token__is_rejected()
    {
        var token = Cursor.Encode("id=ds_1", _key);
        var tampered = Flip(token, 3);

        Cursor.Decode(tampered, _key).Error.Code.Should().Be("cursor.invalid");
        Cursor.Decode(Flip(token, token.Length - 1), _key).Error.Code.Should().Be("cursor.invalid");
    }

    [Fact]
    public void Decode__with_another_key__is_rejected()
    {
        var token = Cursor.Encode("id=ds_1", _key);

        Cursor.Decode(token, _otherKey).Error.Code.Should().Be("cursor.invalid");
    }

    [Fact]
    public void Decode__of_a_genuine_token_of_an_unknown_version__is_rejected_as_unsupported()
    {
        var token = Cursor.Encode("id=ds_1"u8, _key, version: 2);

        var result = Cursor.Decode(token, _key);

        result.Error.Code.Should().Be("cursor.unsupported_version");
        result.Error.Kind.Should().Be(ErrorKind.Validation);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not base64url!")]
    [InlineData("AQ")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAA")]
    public void Decode__of_a_malformed_token__is_rejected(string? token)
    {
        Cursor.Decode(token, _key).Error.Code.Should().Be("cursor.invalid");
        Cursor.DecodeString(token, _key).IsFailure.Should().BeTrue();
    }

    [Fact]
    public void Encode__without_a_key_or_a_payload__throws()
    {
        FluentActions.Invoking(() => Cursor.Encode("id=1", [])).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => Cursor.Encode((string)null!, _key)).Should().Throw<ArgumentNullException>();
    }

    private static string Flip(string token, int index)
    {
        var characters = token.ToCharArray();
        characters[index] = characters[index] == 'A' ? 'B' : 'A';
        return new string(characters);
    }
}
