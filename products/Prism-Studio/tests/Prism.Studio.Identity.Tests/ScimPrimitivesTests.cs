using System.Text.Json.Nodes;
using Prism.Studio.Identity.Application;
using Prism.Studio.Kernel;

namespace Prism.Studio.Identity.Tests;

using Error = Prism.Studio.Kernel.Error;
using ValidationError = Prism.Studio.Kernel.ValidationError;

/// <summary>
/// The pieces of SCIM 2.0 (FR-ID-007) that need no database: platform errors as SCIM errors, the comparisons of a
/// filter on the values of an attribute, the filters refused, and the values read as leniently as identity providers
/// write them.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ScimPrimitivesTests
{
    [Fact]
    public void Error_from__maps_each_kind_of_platform_error_to_its_status_and_type()
    {
        var notFound = ScimError.From(Error.NotFound("x.missing", "Gone."));
        var conflict = ScimError.From(Error.Conflict("x.taken", "Taken."));
        var validation = ScimError.From(new ValidationError([new("name", "Too long."), new("email", "Not an address.")], "x.invalid"));
        var bareValidation = ScimError.From(Error.Validation("x.invalid", "Wrong."));
        var other = ScimError.From(Error.Forbidden("x.forbidden", "No."));

        notFound.Should().Be(new ScimError(404, null, "Gone."));
        conflict.Should().Be(new ScimError(409, null, "Taken."));
        validation.Should().Be(new ScimError(400, "invalidValue", "Too long. Not an address."));
        bareValidation.Should().Be(new ScimError(400, "invalidValue", "Wrong."));
        other.Should().Be(new ScimError(400, null, "No."));
        ScimError.Mutability("Read-only.").ToJson()["scimType"]!.GetValue<string>().Should().Be("mutability");
    }

    [Theory]
    [InlineData("ne", "Ada", false)]
    [InlineData("ne", "Grace", true)]
    [InlineData("co", "DA", true)]
    [InlineData("co", "zz", false)]
    [InlineData("sw", "ad", true)]
    [InlineData("sw", "da", false)]
    [InlineData("ew", "DA", true)]
    [InlineData("ew", "ad", false)]
    [InlineData("gt", "Ada", false)]
    public void Comparison__of_a_string__matches_without_regard_to_case(string op, string value, bool expected) =>
        new ScimComparison("displayname", op, value).Matches(["Ada", null, ""]).Should().Be(expected);

    [Fact]
    public void Comparison__of_Booleans_and_mixed_types__compares_only_like_with_like()
    {
        new ScimComparison("active", "eq", false).Matches([false]).Should().BeTrue();
        new ScimComparison("active", "eq", true).Matches([false]).Should().BeFalse();
        new ScimComparison("active", "eq", true).Matches(["true"]).Should().BeFalse("a string is not a Boolean");
        new ScimComparison("active", "co", true).Matches([true]).Should().BeFalse("only strings contain");
        new ScimComparison("username", "sw", "a").Matches([true]).Should().BeFalse();
        new ScimComparison("username", "ew", "a").Matches([true]).Should().BeFalse();
        new ScimComparison("externalid", "pr", null).Matches(["", null]).Should().BeFalse();
        new ScimComparison("externalid", "ne", null).Matches([]).Should().BeTrue("no value equals anything");
    }

    [Theory]
    [InlineData("userName eq \"a\" and")]
    [InlineData("(userName eq \"a\")")]
    [InlineData("members[value eq \"a\"")]
    [InlineData("members[value eq]")]
    [InlineData("members[value eq \"a\" and display eq \"b\"]")]
    [InlineData("emails[type eq \"work\"]value eq \"a\"")]
    [InlineData("userName eq maybe")]
    [InlineData("userName")]
    public void Filter__refuses_what_is_not_the_supported_subset(string filter) =>
        ScimFilter.Parse(filter).Error.Code.Should().Be("scim.invalid_filter");

    [Fact]
    public void Filter__reads_null_true_and_escaped_quotes__and_no_filter_is_no_comparison()
    {
        var parsed = ScimFilter.Parse("externalId eq null and active eq TRUE and displayName eq \"Ada \\\"the\\\" Countess\"");

        parsed.Value.Should().Equal(
            new ScimComparison("externalid", "eq", null),
            new ScimComparison("active", "eq", true),
            new ScimComparison("displayname", "eq", "Ada \"the\" Countess"));
        ScimFilter.Parse("   ").Value.Should().BeEmpty();
        ScimFilter.Parse(null).Value.Should().BeEmpty();
    }

    [Fact]
    public void Json__reads_numbers_and_Booleans_as_text__Boolean_strings_as_Booleans__and_nothing_from_objects()
    {
        var body = (JsonObject)JsonNode.Parse("""{ "n": 42, "t": true, "f": false, "s": "False", "x": "perhaps", "o": {}, "a": [], "z": null }""")!;

        ScimJson.Text(body["n"]).Should().Be("42");
        ScimJson.Text(body["t"]).Should().Be("true");
        ScimJson.Text(body["f"]).Should().Be("false");
        ScimJson.Text(body["o"]).Should().BeNull();
        ScimJson.Text(body["z"]).Should().BeNull();
        ScimJson.Boolean(body["t"]).Should().BeTrue();
        ScimJson.Boolean(body["s"]).Should().BeFalse();
        ScimJson.Boolean(body["x"]).Should().BeNull();
        ScimJson.Boolean(body["n"]).Should().BeNull();
        ScimJson.Boolean(body["a"]).Should().BeNull();
        ScimJson.Member(body, "N").Should().NotBeNull("members are found in any case");
        ScimJson.Member(body, "missing").Should().BeNull();
    }

    [Theory]
    [InlineData("""{ "Operations": [ "replace" ] }""")]
    [InlineData("""{ "Operations": [ { "op": "move", "path": "active" } ] }""")]
    [InlineData("""{ "Operations": [ { "path": "active" } ] }""")]
    [InlineData("""{ "Operations": { "op": "replace" } }""")]
    public void Operations__each_needs_an_op_of_add_replace_or_remove__in_an_array(string body) =>
        ScimJson.Operations((JsonObject)JsonNode.Parse(body)!).Error.Code.Should().Be("scim.invalid_syntax");

    [Fact]
    public void Page__starts_at_one__and_holds_between_none_and_the_maximum()
    {
        ScimPage.Of(-5, 1000).Should().Be(new ScimPage(1, ScimPage.MaximumCount));
        ScimPage.Of(null, -1).Should().Be(new ScimPage(1, 0));
        ScimPage.Of(null, null).Should().Be(new ScimPage(1, ScimPage.DefaultCount));
    }
}
