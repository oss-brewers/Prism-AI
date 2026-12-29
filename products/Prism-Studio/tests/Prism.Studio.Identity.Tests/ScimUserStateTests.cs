using System.Text.Json.Nodes;
using Prism.Studio.Identity.Application;

namespace Prism.Studio.Identity.Tests;

/// <summary>
/// The attributes of a SCIM user that the platform keeps (FR-ID-007), read from a request and changed by a PATCH:
/// the name to show, the address chosen among several, the attribute paths with the schema's prefix, and the values a
/// patch leaves as they were.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ScimUserStateTests
{
    [Theory]
    [InlineData("Ada Lovelace", "Augusta", "King", "Ada Lovelace")]
    [InlineData(null, "Augusta", "King", "Augusta King")]
    [InlineData("", null, "King", "King")]
    [InlineData(null, null, null, null)]
    public void Name__is_the_display_name__else_the_given_and_family_names(string? display, string? given, string? family, string? expected) =>
        new ScimUserState { DisplayName = display, GivenName = given, FamilyName = family }.Name.Should().Be(expected);

    [Fact]
    public void From__takes_the_formatted_name_without_a_display_name__and_the_primary_address()
    {
        var state = ScimUserState.From(Json("""
            {
              "UserName": "ada",
              "externalId": "okta-1",
              "active": "true",
              "name": { "formatted": "Ada Lovelace", "givenName": "Ada", "familyName": "Lovelace" },
              "emails": [{ "value": "work@example.com", "type": "work" }, { "value": "primary@example.com", "primary": true }]
            }
            """));

        state.UserName.Should().Be("ada");
        state.ExternalId.Should().Be("okta-1");
        state.Active.Should().BeTrue();
        state.DisplayName.Should().Be("Ada Lovelace");
        (state.GivenName, state.FamilyName).Should().Be(("Ada", "Lovelace"));
        state.Email.Should().Be("primary@example.com");
    }

    [Theory]
    [InlineData("""{ "emails": [{ "value": "home@example.com", "type": "home" }, { "value": "work@example.com", "type": "WORK" }] }""", "work@example.com")]
    [InlineData("""{ "emails": [{ "value": "first@example.com" }, { "value": "second@example.com" }] }""", "first@example.com")]
    [InlineData("""{ "emails": [] }""", null)]
    [InlineData("""{ "emails": ["bare@example.com"] }""", null)]
    [InlineData("""{ "emails": "solo@example.com" }""", null)]
    [InlineData("""{ "emails": [{ "type": "work" }] }""", null)]
    public void From__chooses_the_work_address__else_the_first__and_reads_nothing_from_what_is_not_a_list_of_objects(string body, string? expected) =>
        ScimUserState.From(Json(body)).Email.Should().Be(expected);

    [Fact]
    public void From__keeps_the_display_name_over_the_formatted_name() =>
        ScimUserState.From(Json("""{ "displayName": "Shown", "name": { "formatted": "Formatted" } }""")).DisplayName.Should().Be("Shown");

    [Fact]
    public void Apply__an_operation_without_a_path__needs_an_object_of_attributes()
    {
        var state = new ScimUserState { DisplayName = "Kept" };

        var applied = state.Apply([new ScimPatchOperation("replace", null, JsonValue.Create("Not an object"))]);

        applied.IsFailure.Should().BeTrue();
        applied.Error.Code.Should().Be("scim.invalid_value");
        state.DisplayName.Should().Be("Kept");
    }

    [Fact]
    public void Apply__a_removal_without_a_path__clears_the_attributes_it_names()
    {
        var state = new ScimUserState { DisplayName = "Shown", ExternalId = "okta-1", GivenName = "Ada" };

        var applied = state.Apply([new ScimPatchOperation("remove", null, new JsonObject { ["displayName"] = "ignored", ["externalId"] = "ignored" })]);

        applied.IsSuccess.Should().BeTrue();
        state.DisplayName.Should().BeNull();
        state.ExternalId.Should().BeNull();
        state.GivenName.Should().Be("Ada");
    }

    [Fact]
    public void Apply__reads_paths_with_the_schema_s_prefix__and_every_part_of_the_name()
    {
        var state = new ScimUserState { UserName = "ada", DisplayName = "Ada" };

        state.Apply(
        [
            new ScimPatchOperation("replace", ScimSchemas.User + ":userName", JsonValue.Create("ada.lovelace")),
            new ScimPatchOperation("replace", "name.givenName", JsonValue.Create("Augusta")),
            new ScimPatchOperation("replace", "name.familyName", JsonValue.Create("King")),
            new ScimPatchOperation("replace", "name.formatted", JsonValue.Create("Augusta Ada King")),
        ]).IsSuccess.Should().BeTrue();

        state.UserName.Should().Be("ada.lovelace");
        state.DisplayName.Should().Be("Augusta Ada King");
        (state.GivenName, state.FamilyName).Should().Be(("Augusta", "King"));
    }

    [Fact]
    public void Apply__values_that_say_nothing__leave_the_userName_the_formatted_name_the_activity_and_the_address()
    {
        var state = new ScimUserState { UserName = "ada", DisplayName = "Ada", Active = true, Email = "ada@example.com" };

        state.Apply(
        [
            new ScimPatchOperation("remove", "userName", null),
            new ScimPatchOperation("replace", "name.formatted", new JsonObject()),
            new ScimPatchOperation("replace", "active", JsonValue.Create("perhaps")),
            new ScimPatchOperation("replace", "emails", JsonValue.Create("not-a-list")),
            new ScimPatchOperation("replace", "emails[type eq \"work\"].value", new JsonArray()),
            new ScimPatchOperation("replace", "emails[type eq \"work\"].type", JsonValue.Create("home")),
            new ScimPatchOperation("add", "title", JsonValue.Create("Countess")),
        ]).IsSuccess.Should().BeTrue();

        state.UserName.Should().Be("ada");
        state.DisplayName.Should().Be("Ada");
        state.Active.Should().BeTrue();
        state.Email.Should().Be("ada@example.com");
    }

    [Fact]
    public void Apply__a_name_object__changes_the_parts_it_gives__and_keeps_the_others()
    {
        var state = new ScimUserState { DisplayName = "Ada", GivenName = "Ada", FamilyName = "Byron" };

        state.Apply([new ScimPatchOperation("replace", "name", new JsonObject { ["familyName"] = "Lovelace" })]).IsSuccess.Should().BeTrue();

        state.DisplayName.Should().Be("Ada");
        (state.GivenName, state.FamilyName).Should().Be(("Ada", "Lovelace"));
    }

    [Fact]
    public void Apply__a_name_that_is_not_an_object__is_ignored()
    {
        var state = new ScimUserState { DisplayName = "Ada" };

        state.Apply([new ScimPatchOperation("replace", "name", JsonValue.Create("Ada Lovelace"))]).IsSuccess.Should().BeTrue();

        state.DisplayName.Should().Be("Ada");
    }

    [Fact]
    public void Apply__sets_the_address_from_a_list_or_a_value_path__and_clears_the_external_id()
    {
        var state = new ScimUserState { Email = "old@example.com", ExternalId = "okta-1", DisplayName = "Ada" };

        state.Apply(
        [
            new ScimPatchOperation("replace", "emails", new JsonArray(new JsonObject { ["value"] = "list@example.com" })),
            new ScimPatchOperation("remove", "externalId", null),
            new ScimPatchOperation("remove", "displayName", null),
        ]).IsSuccess.Should().BeTrue();
        var listed = state.Email;
        state.Apply([new ScimPatchOperation("replace", "emails.value", JsonValue.Create("value@example.com"))]).IsSuccess.Should().BeTrue();

        listed.Should().Be("list@example.com");
        state.Email.Should().Be("value@example.com");
        state.ExternalId.Should().BeNull();
        state.DisplayName.Should().BeNull();
    }

    private static JsonObject Json(string text) => (JsonObject)JsonNode.Parse(text)!;
}
