using CsCheck;
using Prism.Studio.Artefacts;

namespace Prism.Studio.Abstractions.Tests;

/// <summary>T1.3: names fit what Prism-Agents and Prism AI Workflow allow, and no ordinary name is taken for a pinned one (L04, section 2).</summary>
public sealed class ArtefactNamesTests
{
    [Fact]
    public void A_design_artefact_is_named_by_its_solution_and_design() =>
        ArtefactNames.For("support", "intake").Should().Be("support--intake");

    [Fact]
    public void The_longest_names_fit()
    {
        var solution = "s" + new string('a', 23);
        var design = "d" + new string('b', 35);
        ArtefactNames.For(solution, design).Should().HaveLength(62);
        ArtefactNames.Inline(solution, design, "member-1").Should().HaveLength(63);
        ArtefactNames.Pinned(ArtefactNames.For(solution, design), new string('f', 64)).Should().HaveLength(64);
    }

    [Fact]
    public void An_inline_name_takes_eight_digits_of_the_hash_of_the_node()
    {
        var name = ArtefactNames.Inline("support", "intake", "triage");
        name.Should().MatchRegex("^support--intake-[0-9a-f]{8}$");
        name.Should().Be(ArtefactNames.Inline("support", "intake", "triage"));
        name.Should().NotBe(ArtefactNames.Inline("support", "intake", "triage2"));
    }

    [Fact]
    public void A_pinned_name_holds_twelve_digits_of_the_target_version()
    {
        var name = ArtefactNames.Pinned("support--billing", "0123456789abcdef");
        name.Should().Be("support--billing-p0123456789ab");
        ArtefactNames.IsPinned(name).Should().BeTrue();
        FluentActions.Invoking(() => ArtefactNames.Pinned("x", "short")).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => ArtefactNames.Pinned("x", "0123456789ABCDEF")).Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData("support--intake", false)]
    [InlineData("support--intake-0a1b2c3d", false)]
    [InlineData("x-p0123456789ab", true)]
    [InlineData(null, false)]
    public void Pinned_names_are_recognised(string? name, bool pinned) => ArtefactNames.IsPinned(name).Should().Be(pinned);

    [Theory]
    [InlineData("intake", true)]
    [InlineData("intake-2", true)]
    [InlineData("Intake", false)]
    [InlineData("in--take", false)]
    [InlineData("1take", false)]
    [InlineData("take-p0123456789ab", false)]
    [InlineData("p0123456789ab", false)]
    [InlineData("take-p0123", true)]
    public void A_slug_is_checked(string slug, bool valid) => ArtefactNames.IsValidSlug(slug, 36).Should().Be(valid);

    [Fact]
    public void An_invalid_or_too_long_slug_is_refused()
    {
        FluentActions.Invoking(() => ArtefactNames.For("support", "x-p0123456789ab")).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => ArtefactNames.For(new string('a', 25), "x")).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => ArtefactNames.Inline("a", "b", " ")).Should().Throw<ArgumentException>();
    }

    private static readonly Gen<string> Slug = Gen.String[Gen.Char['a', 'z'], 1, 4].Array[1, 4].Select(parts => string.Join('-', parts));

    [Fact]
    public void No_name_made_by_For_or_Inline_is_taken_for_a_pinned_one() =>
        Gen.Select(Slug.Where(s => s.Length <= 24), Slug.Where(s => s.Length <= 36), Gen.String[Gen.Char['a', 'z'], 1, 10]).Sample((solution, design, node) =>
        {
            if (!ArtefactNames.IsValidSlug(solution, 24) || !ArtefactNames.IsValidSlug(design, 36))
            {
                return;
            }

            var plain = ArtefactNames.For(solution, design);
            var inline = ArtefactNames.Inline(solution, design, node);
            ArtefactNames.IsPinned(plain).Should().BeFalse();
            ArtefactNames.IsPinned(inline).Should().BeFalse();
            ArtefactNames.IsValidName(plain).Should().BeTrue();
            ArtefactNames.IsValidName(inline).Should().BeTrue();
            ArtefactNames.IsValidName(ArtefactNames.Pinned(plain, new string('0', 64))).Should().BeTrue();
        });
}
