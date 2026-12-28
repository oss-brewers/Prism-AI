using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Hosting;
using PrismRag.Abstractions.Search;
using PrismRag.Knowledge.Application;
using PrismRag.Knowledge.Domain;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Knowledge.Tests;

/// <summary>
/// Source principals to access principals (FR-CON-011; L05, section 6; L09, section 4; C6.3): users and groups through the
/// tenant's principal directory, supplied or the default that takes them as the identity provider names them; anyone and
/// the tenant's own domains opening a document, another domain granting nobody; a principal no one answers to keeping the
/// document restricted and counted as unmapped; and the field its index records carry.
/// </summary>
[Trait("Category", "Unit")]
public sealed class DocumentAclTests
{
    private static readonly string _ada = TestSubjects.New();
    private const string Engineering = "Engineering Team";

    private static DirectoryMatches Found() => new(
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["ada@example.org"] = _ada },
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["engineering@example.org"] = Engineering });

    [Fact]
    public void Users_and_groups_the_platform_knows__map_to_its_principals__and_the_rest_are_counted_as_unmapped()
    {
        var acl = DocumentAcl.Map(["user:Ada@Example.org", "group:engineering@example.org", "user:grace@example.org", "group:unknown", "role:reader"], Found());

        acl.Should().NotBeNull();
        acl!.Principals.Should().Equal(DocumentAccess.Group(Engineering), DocumentAccess.User(_ada));
        acl.Unmapped.Should().Be(3);
        acl.Source.Should().Equal("group:engineering@example.org", "group:unknown", "role:reader", "user:ada@example.org", "user:grace@example.org");
        acl.IndexField.Should().Equal(DocumentAccess.Restricted, DocumentAccess.Group(Engineering), DocumentAccess.User(_ada));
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
    public void Anyone__opens_the_document_to_every_reader_of_the_dataset(string open) =>
        DocumentAcl.Map(["user:ada@example.org", open], Found()).Should().BeNull();

    [Theory]
    [InlineData("domain:example.org")]
    [InlineData("Domain:Example.org")]
    public void An_own_domain__opens_the_document_to_every_reader_of_the_dataset(string open) =>
        DocumentAcl.Map(["user:ada@example.org", open], Found(), ["Example.ORG"]).Should().BeNull();

    [Fact]
    public void A_domain_that_is_not_the_tenant_s_own__grants_nobody__and_is_counted_as_unmapped()
    {
        var acl = DocumentAcl.Map(["user:ada@example.org", "domain:elsewhere.example"], Found(), ["example.org"]);

        acl!.Principals.Should().Equal(DocumentAccess.User(_ada));
        acl.Unmapped.Should().Be(1);
        DocumentAcl.Map(["domain:example.org"], Found())!.IndexField.Should().Equal([DocumentAccess.Restricted], "a tenant with no own domain opens nothing to a domain");
    }

    [Fact]
    public async Task The_default_directory__takes_users_and_groups_as_the_identity_provider_names_them()
    {
        var found = await PrincipalResolution.ResolveAsync(new PassThrough(), TenantId.New(), ["ada@example.org"], ["Engineering Team"], TestContext.Current.CancellationToken);
        var acl = DocumentAcl.Map(["user:ada@example.org", "group:Engineering Team"], found);

        acl!.Principals.Should().Equal(DocumentAccess.Group("Engineering Team"), DocumentAccess.User("ada@example.org"));
        acl.Unmapped.Should().Be(0);
        new KnowledgePrincipalProbe("ada@example.org", ["Engineering Team"]).Principals.Should().Contain(acl.Principals, "a caller whose token names that subject and group matches the list");
    }

    [Fact]
    public async Task A_supplied_directory__maps_addresses_to_subjects_and_names_to_groups__and_what_it_does_not_know_grants_nobody()
    {
        var directory = new Mapping(new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["user:ada@example.org"] = [$"user:{_ada}"],
            ["group:engineering@example.org"] = ["group:eng-7f3a"],
            ["group:wrong-kind"] = ["user:not-a-group"],
        });

        var found = await PrincipalResolution.ResolveAsync(directory, TenantId.New(), ["ada@example.org", "grace@example.org"], ["engineering@example.org", "wrong-kind"], TestContext.Current.CancellationToken);
        var acl = DocumentAcl.Map(["user:ada@example.org", "user:grace@example.org", "group:engineering@example.org", "group:wrong-kind"], found);

        acl!.Principals.Should().Equal(DocumentAccess.Group("eng-7f3a"), DocumentAccess.User(_ada));
        acl.Unmapped.Should().Be(2);
    }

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

    // The default's behaviour: what the source gives is what the identity provider names.
    private sealed class PassThrough : IPrincipalDirectory
    {
        public ValueTask<IReadOnlyList<string>> ResolveAsync(TenantId tenant, IReadOnlyCollection<string> sourcePrincipals, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<string>>([.. sourcePrincipals]);
    }

    private sealed class Mapping(IReadOnlyDictionary<string, string[]> map) : IPrincipalDirectory
    {
        public ValueTask<IReadOnlyList<string>> ResolveAsync(TenantId tenant, IReadOnlyCollection<string> sourcePrincipals, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<string>>([.. sourcePrincipals.SelectMany(principal => map.GetValueOrDefault(principal) ?? [])]);
    }

    private sealed record KnowledgePrincipalProbe(string Subject, IReadOnlyList<string> Groups)
    {
        public IReadOnlyList<string> Principals => new PrismRag.Abstractions.Access.KnowledgePrincipal(TenantId.New(), Subject, PrismRag.Abstractions.Access.PrincipalKind.User) { Groups = Groups }.AccessPrincipals;
    }
}
