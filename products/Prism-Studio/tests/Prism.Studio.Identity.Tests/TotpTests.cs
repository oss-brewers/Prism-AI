using System.Text;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Domain;
using PrismRag.SharedKernel;

namespace Prism.Studio.Identity.Tests;

/// <summary>
/// The one-time passwords of authenticator apps (RFC 6238), the recovery codes, and the pieces of SCIM that need no
/// database: the filter subset and the PATCH of a user's attributes (WP-10.1).
/// </summary>
[Trait("Category", "Unit")]
public sealed class TotpTests
{
    // The secret of the test vectors of RFC 6238, appendix B, for HMAC-SHA1.
    private static readonly byte[] _rfcSecret = Encoding.ASCII.GetBytes("12345678901234567890");

    [Theory]
    [InlineData(59L, "94287082")]
    [InlineData(1111111109L, "07081804")]
    [InlineData(1111111111L, "14050471")]
    [InlineData(1234567890L, "89005924")]
    [InlineData(2000000000L, "69279037")]
    [InlineData(20000000000L, "65353130")]
    public void Code__matches_the_test_vectors_of_RFC_6238(long unixSeconds, string expected) =>
        Totp.Code(_rfcSecret, Totp.StepAt(DateTimeOffset.FromUnixTimeSeconds(unixSeconds)), digits: 8).Should().Be(expected);

    [Fact]
    public void Code__of_six_digits__is_the_last_six_of_the_eight()
    {
        var step = Totp.StepAt(DateTimeOffset.FromUnixTimeSeconds(59));

        Totp.Code(_rfcSecret, step).Should().Be("287082");
    }

    [Fact]
    public void Match__accepts_one_step_either_side__and_refuses_two()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var step = Totp.StepAt(now);

        Totp.Match(_rfcSecret, Totp.Code(_rfcSecret, step), now, null).Should().Be(step);
        Totp.Match(_rfcSecret, Totp.Code(_rfcSecret, step - 1), now, null).Should().Be(step - 1);
        Totp.Match(_rfcSecret, Totp.Code(_rfcSecret, step + 1), now, null).Should().Be(step + 1);
        Totp.Match(_rfcSecret, Totp.Code(_rfcSecret, step - 2), now, null).Should().BeNull();
        Totp.Match(_rfcSecret, Totp.Code(_rfcSecret, step + 2), now, null).Should().BeNull();
    }

    [Fact]
    public void Match__refuses_a_step_used_already__and_any_before_it()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var step = Totp.StepAt(now);

        Totp.Match(_rfcSecret, Totp.Code(_rfcSecret, step), now, lastUsedStep: step).Should().BeNull();
        Totp.Match(_rfcSecret, Totp.Code(_rfcSecret, step - 1), now, lastUsedStep: step).Should().BeNull();
        Totp.Match(_rfcSecret, Totp.Code(_rfcSecret, step + 1), now, lastUsedStep: step).Should().Be(step + 1);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("12a456")]
    public void Match__refuses_what_is_not_six_digits(string? code) =>
        Totp.Match(_rfcSecret, code, DateTimeOffset.FromUnixTimeSeconds(1_800_000_000), null).Should().BeNull();

    [Fact]
    public void Match__ignores_spaces_and_hyphens_typed_with_the_code()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var code = Totp.Code(_rfcSecret, Totp.StepAt(now));

        Totp.Match(_rfcSecret, $"{code[..3]} {code[3..]}", now, null).Should().NotBeNull();
        Totp.Match(_rfcSecret, $"{code[..3]}-{code[3..]}", now, null).Should().NotBeNull();
    }

    [Fact]
    public void Base32__round_trips_and_reads_lower_case()
    {
        var secret = Totp.NewSecret();

        var text = OtpBase32.Encode(secret);

        secret.Should().HaveCount(Totp.SecretBytes);
        text.Should().MatchRegex("^[A-Z2-7]{32}$");
        OtpBase32.Decode(text).Should().Equal(secret);
        OtpBase32.Decode(string.Concat(text.Select(char.ToLowerInvariant))).Should().Equal(secret);
        OtpBase32.Decode("not base32!").Should().BeNull();
        OtpBase32.Encode(Encoding.ASCII.GetBytes("foobar")).Should().Be("MZXW6YTBOI", "RFC 4648, section 10, without padding");
    }

    [Fact]
    public void Uri__carries_the_secret_the_account_the_issuer_and_the_parameters()
    {
        var uri = Totp.Uri("Prism-RAG", "priya@example.com", "JBSWY3DPEHPK3PXP");

        uri.Should().Be("otpauth://totp/Prism-RAG:priya%40example.com?secret=JBSWY3DPEHPK3PXP&issuer=Prism-RAG&algorithm=SHA1&digits=6&period=30");
    }

    [Fact]
    public void RecoveryCodes__are_ten_distinct_codes_hashed_as_typed_in_any_case()
    {
        var codes = RecoveryCodes.New();

        codes.Should().HaveCount(RecoveryCodes.Count).And.OnlyHaveUniqueItems().And.AllSatisfy(code => code.Should().MatchRegex("^[a-z2-9]{5}-[a-z2-9]{5}$"));
        RecoveryCodes.Hash(codes[0]).Should().Be(RecoveryCodes.Hash(codes[0].ToUpperInvariant().Replace("-", " ", StringComparison.Ordinal)));
        RecoveryCodes.Hash(codes[0]).Should().NotBe(RecoveryCodes.Hash(codes[1]));
    }

    [Fact]
    public void User__a_recovery_code__works_once()
    {
        var user = User.CreateExternal(PrismRag.SharedKernel.Ids.UserId.New(), "priya@example.com", "Priya", DateTimeOffset.UnixEpoch).Value;
        var codes = RecoveryCodes.New();
        user.IssueRecoveryCodes([.. codes.Select(RecoveryCodes.Hash)], DateTimeOffset.UnixEpoch);

        user.UseRecoveryCode(RecoveryCodes.Hash(codes[3])).Should().BeTrue();
        user.UseRecoveryCode(RecoveryCodes.Hash(codes[3])).Should().BeFalse();
        user.Mfa.RecoveryCodes.Should().HaveCount(RecoveryCodes.Count - 1);
    }

    [Fact]
    public void Workspace__a_personal_one__cannot_require_a_second_factor()
    {
        var personal = Workspace.Create(PrismRag.SharedKernel.Ids.WorkspaceId.New(), "Mine", PrismRag.SharedKernel.Ids.UserId.New(), isPersonal: true, PrismRag.SharedKernel.Ids.IdFactory.System.NewGuid(), DateTimeOffset.UnixEpoch).Value;
        var team = Workspace.Create(PrismRag.SharedKernel.Ids.WorkspaceId.New(), "Team", PrismRag.SharedKernel.Ids.UserId.New(), isPersonal: false, PrismRag.SharedKernel.Ids.IdFactory.System.NewGuid(), DateTimeOffset.UnixEpoch).Value;

        personal.SetRequireMfa(true, DateTimeOffset.UnixEpoch).IsFailure.Should().BeTrue();
        personal.SetRequireMfa(false, DateTimeOffset.UnixEpoch).IsSuccess.Should().BeTrue();
        team.SetRequireMfa(true, DateTimeOffset.UnixEpoch).IsSuccess.Should().BeTrue();
        team.Settings.RequireMfa.Should().BeTrue();
        team.DomainEvents.OfType<WorkspaceMfaPolicyChanged>().Should().ContainSingle();
    }

    [Theory]
    [InlineData("userName eq \"Priya@Example.com\"", "username", "eq", "Priya@Example.com")]
    [InlineData("externalId eq \"abc-1\"", "externalid", "eq", "abc-1")]
    [InlineData("displayName co \"ri\"", "displayname", "co", "ri")]
    [InlineData("members[value eq \"u-1\"]", "members.value", "eq", "u-1")]
    [InlineData("emails[type eq \"work\"].value eq \"p@example.com\"", "emails.value", "eq", "p@example.com")]
    public void ScimFilter__reads_the_subset_identity_providers_send(string filter, string attribute, string op, string value)
    {
        var parsed = ScimFilter.Parse(filter);

        parsed.Value.Should().ContainSingle().Which.Should().Be(new ScimComparison(attribute, op, value));
    }

    [Fact]
    public void ScimFilter__joins_comparisons_with_and__and_reads_Booleans_and_presence()
    {
        var parsed = ScimFilter.Parse("active eq true and userName sw \"pri\" and externalId pr");

        parsed.Value.Should().Equal(new ScimComparison("active", "eq", true), new ScimComparison("username", "sw", "pri"), new ScimComparison("externalid", "pr", null));
        parsed.Value[0].Matches([true]).Should().BeTrue();
        parsed.Value[1].Matches(["Priya@example.com"]).Should().BeTrue();
        parsed.Value[2].Matches([null]).Should().BeFalse();
    }

    [Theory]
    [InlineData("userName eq \"a\" or userName eq \"b\"")]
    [InlineData("not (userName eq \"a\")")]
    [InlineData("userName gt \"a\"")]
    [InlineData("userName eq")]
    [InlineData("userName eq \"unterminated")]
    [InlineData("userName eq bare")]
    public void ScimFilter__refuses_what_it_does_not_support(string filter) =>
        ScimFilter.Parse(filter).IsFailure.Should().BeTrue();

    [Fact]
    public void ScimUserState__applies_patches_as_Entra_ID_and_Okta_send_them()
    {
        var state = new ScimUserState { UserName = "priya@example.com", Email = "priya@example.com", DisplayName = "Priya", Active = true };
        var body = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse("""
            { "schemas": ["urn:ietf:params:scim:api:messages:2.0:PatchOp"], "Operations": [
                { "op": "Replace", "path": "active", "value": "False" },
                { "op": "Add", "path": "displayName", "value": "Priya Patel" },
                { "op": "Replace", "path": "emails[type eq \"work\"].value", "value": "priya.patel@example.com" },
                { "op": "Add", "path": "urn:ietf:params:scim:schemas:extension:enterprise:2.0:User:department", "value": "Research" },
                { "op": "replace", "value": { "externalId": "okta-7" } }
            ] }
            """)!;

        var operations = ScimJson.Operations(body);
        var applied = state.Apply(operations.Value);

        applied.IsSuccess.Should().BeTrue();
        state.Active.Should().BeFalse();
        state.Name.Should().Be("Priya Patel");
        state.Email.Should().Be("priya.patel@example.com");
        state.ExternalId.Should().Be("okta-7");
    }

    [Fact]
    public void Group__maps_roles_in_place_and_refuses_owner()
    {
        var group = new Group(PrismRag.SharedKernel.Ids.IdFactory.System.NewGuid(), "Research", null, DateTimeOffset.UnixEpoch);
        var a = PrismRag.SharedKernel.Ids.WorkspaceId.New();
        var b = PrismRag.SharedKernel.Ids.WorkspaceId.New();
        group.MapRoles([(a, WorkspaceRole.Viewer), (b, WorkspaceRole.Editor)], DateTimeOffset.UnixEpoch);
        var kept = group.Roles.Single(role => role.WorkspaceId == a);

        var touched = group.MapRoles([(a, WorkspaceRole.Admin)], DateTimeOffset.UnixEpoch);

        touched.Value.Should().BeEquivalentTo([a, b]);
        group.Roles.Should().ContainSingle().Which.Should().BeSameAs(kept);
        kept.Role.Should().Be(WorkspaceRole.Admin);
        group.MapRoles([(a, WorkspaceRole.Owner)], DateTimeOffset.UnixEpoch).IsFailure.Should().BeTrue();
    }
}
