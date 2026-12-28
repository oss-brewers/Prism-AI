using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Search;
using PrismRag.Knowledge.Domain;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Knowledge.Tests;

/// <summary>
/// Source principals to platform principals (FR-CON-011; design document 07, section 3.3): users by address without case,
/// groups by the identity provider's id or name, a principal no one of the platform answers to keeping the document
/// restricted, anyone and a domain opening it, and the field its index records carry.
/// </summary>
[Trait("Category", "Unit")]
public sealed class DocumentAclMappingTests
{
    private static readonly string _ada = TestSubjects.New();
    private static readonly Guid _engineering = IdFactory.System.NewGuid();

    private static DirectoryMatches Found() => new(
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["ada@example.org"] = _ada },
        new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase) { ["engineering@example.org"] = _engineering });

    [Fact]
    public void Users_and_groups_the_platform_knows__map_to_its_principals__and_the_rest_are_counted_as_unmapped()
    {
        var acl = DocumentAcl.Map(["user:Ada@Example.org", "group:engineering@example.org", "user:grace@example.org", "group:unknown", "role:reader"], Found());

        acl.Should().NotBeNull();
        acl!.Principals.Should().Equal(DocumentAccess.Group(_engineering.ToString("D")), DocumentAccess.User(_ada));
        acl.Unmapped.Should().Be(3);
        acl.Source.Should().Equal("group:engineering@example.org", "group:unknown", "role:reader", "user:ada@example.org", "user:grace@example.org");
        acl.IndexField.Should().Equal(DocumentAccess.Restricted, DocumentAccess.Group(_engineering.ToString("D")), DocumentAccess.User(_ada));
    }

    [Fact]
    public void A_list_of_which_nothing_maps__still_restricts_the_document__to_no_one_but_the_marker()
    {
        var acl = DocumentAcl.Map(["user:someone@elsewhere.example"], DirectoryMatches.None);

        acl!.Principals.Should().BeEmpty();
        acl.IndexField.Should().Equal(DocumentAccess.Restricted);
    }

    [Theory]
    [InlineData("anyone")]
    [InlineData("ANYONE")]
    [InlineData("domain:example.org")]
    [InlineData("Domain:Example.org")]
    public void Anyone_or_a_domain__opens_the_document_to_every_reader_of_the_dataset(string open) =>
        DocumentAcl.Map(["user:ada@example.org", open], Found()).Should().BeNull();

    [Fact]
    public void No_principal__leaves_the_document_open()
    {
        DocumentAcl.Map([], Found()).Should().BeNull();
        DocumentAcl.Map(["", "  "], Found()).Should().BeNull();
    }

    [Fact]
    public void The_names_to_look_up__are_the_addresses_of_users_and_the_names_of_groups()
    {
        var (emails, groups) = DocumentAcl.Names(["user:Ada@Example.org", "group: Engineering ", "domain:example.org", "anyone", "user:ada@example.org", "user:"]);

        emails.Should().Equal("ada@example.org");
        groups.Should().Equal("Engineering");
    }

    [Fact]
    public void Two_lists__give_the_same_access__when_their_source_and_principals_agree()
    {
        var first = DocumentAcl.Map(["user:ada@example.org", "group:engineering@example.org"], Found());
        var second = DocumentAcl.Map(["group:engineering@example.org", "user:ADA@example.org"], Found());
        var other = DocumentAcl.Map(["user:ada@example.org"], Found());

        DocumentAcl.SameAccess(first, second).Should().BeTrue();
        DocumentAcl.SameAccess(first, other).Should().BeFalse();
        DocumentAcl.SameAccess(null, null).Should().BeTrue();
        DocumentAcl.SameAccess(first, null).Should().BeFalse();
        DocumentAcl.SameAccess(null, first).Should().BeFalse();
    }

    [Fact]
    public void A_document__changes_its_access_only_when_who_may_read_it_changes()
    {
        var now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        var document = Document.Create(DocumentId.New(), TenantId.New(), DatasetId.New(), Blob.Create(IdFactory.System.NewGuid(), TenantId.New(), new string('a', 64), 1, "text/plain", "t/blob", now), "a.txt", TestSubjects.New(), now).Value;
        var restricted = DocumentAcl.Map(["user:ada@example.org"], Found());
        var sameReaders = DocumentAcl.Map(["user:ada@example.org", "user:grace@example.org"], Found());

        document.SetAccess(null, now).Should().BeFalse("it was open and stays open");
        document.SetAccess(restricted, now).Should().BeTrue();
        document.AccessPrincipals.Should().Equal(DocumentAccess.Restricted, DocumentAccess.User(_ada));
        document.SetAccess(restricted, now).Should().BeFalse("the same list");
        document.SetAccess(sameReaders, now).Should().BeFalse("a source principal that maps to no one changes nothing the index holds");
        document.Access.Should().Be(sameReaders);
        document.SetAccess(null, now).Should().BeTrue();
        document.AccessPrincipals.Should().BeNull();
    }

    [Fact]
    public void Source_principals__are_written_in_their_forms()
    {
        SourcePrincipals.User(" Ada@Example.ORG ").Should().Be("user:ada@example.org");
        SourcePrincipals.Group(" Engineering ").Should().Be("group:Engineering");
        SourcePrincipals.Domain("Example.ORG").Should().Be("domain:example.org");
        FluentActions.Invoking(() => SourcePrincipals.User(" ")).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void A_long_list__is_kept_to_its_maximum()
    {
        var many = Enumerable.Range(0, DocumentAcl.MaximumPrincipals + 10).Select(index => $"user:u{index}@example.org").ToList();

        DocumentAcl.Map(many, DirectoryMatches.None)!.Source.Should().HaveCount(DocumentAcl.MaximumPrincipals);
    }
}
