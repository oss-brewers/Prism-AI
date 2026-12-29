using Prism.Studio.Infrastructure.Security;

namespace Prism.Studio.Infrastructure.Tests;

/// <summary>T2.5: the personal-data patterns forked from Prism-RAG.</summary>
public sealed class PiiPatternsTests
{
    [Theory]
    [InlineData("email", "mail ana.b+x@mail.example.org now", "mail [email] now")]
    [InlineData("phone", "call +1 415 555 0132", "call [phone]")]
    [InlineData("card", "card 4111-1111-1111-1111", "card [card]")]
    [InlineData("card", "id 4111-1111-1111-1112", "id 4111-1111-1111-1112")]
    [InlineData("iban", "pay GB82 WEST 1234 5698 7654 32", "pay [iban]")]
    [InlineData("iban", "pay GB00 WEST 1234 5698 7654 32", "pay GB00 WEST 1234 5698 7654 32")]
    [InlineData("ip", "from 192.168.0.10 and 2001:0db8:0000:0000:0000:ff00:0042:8329", "from [ip] and [ip]")]
    [InlineData("national-id", "ssn 123-45-6789, nino AB123456C", "ssn [national-id], nino [national-id]")]
    [InlineData("credentials", "api_key=abcd1234 and AKIAABCDEFGHIJKLMNOP", "[credentials] and [credentials]")] // secret-scan: fixture
    public void Each_kind_is_masked_where_it_holds(string kind, string text, string masked)
    {
        var (result, found) = PiiPatterns.Mask(text, [kind]);
        result.Should().Be(masked);
        found.Should().HaveCount(result == text ? 0 : 1);
    }

    [Fact]
    public void An_unknown_kind_is_refused_and_the_checks_hold_on_their_own()
    {
        FluentActions.Invoking(() => PiiPatterns.Mask("x", ["shoe-size"])).Should().Throw<ArgumentException>();
        PiiPatterns.PassesLuhn("4111111111111111").Should().BeTrue();
        PiiPatterns.PassesLuhn("411").Should().BeFalse();
        PiiPatterns.IsIban("GB82WEST12345698765432").Should().BeTrue();
        PiiPatterns.IsIban("GB82").Should().BeFalse();
        PiiPatterns.Kinds.Should().Contain("national-id");
    }
}
