using Prism.Studio.Kernel;

namespace Prism.Studio.Workspaces.Tests;

/// <summary>L08, section 1.2: what a key's scope holds. The permissions it names, the default when it names none, and the cap of the person who
/// made it or whom it acts for.</summary>
public sealed class KeyScopeTests
{
    [Fact]
    public void A_scope_without_permissions_uses_apps_and_reads_their_runs()
    {
        KeyScopes.Named([]).Should().BeEquivalentTo([Permission.UseApps, Permission.ReadRuns, Permission.ReadRunContent]);
        KeyScopes.Effective([], capped: false, role: null).Should().BeEquivalentTo(KeyScopes.Default);
    }

    [Fact]
    public void A_scope_holds_the_permissions_it_names_whatever_their_case_and_nothing_for_a_name_that_is_none()
    {
        KeyScopes.Named(["readRuns", "UseApps", "READ"]).Should().BeEquivalentTo([Permission.ReadRuns, Permission.UseApps, Permission.Read]);
        KeyScopes.Named(["flyToTheMoon", "3", "-1", ""]).Should().BeEmpty("a scope that names only what is no permission holds nothing, not the default");
        KeyScopes.TryParse("3", out _).Should().BeFalse("a permission is named, never numbered");
        KeyScopes.NameOf(Permission.ReadRunContent).Should().Be("readRunContent");
        foreach (var name in KeyScopes.Names)
        {
            KeyScopes.TryParse(name, out var parsed).Should().BeTrue(name);
            KeyScopes.NameOf(parsed).Should().Be(name);
        }
    }

    [Theory]
    [InlineData(WorkspaceRole.Owner, new[] { Permission.UseApps, Permission.ReadRuns, Permission.ReadRunContent })]
    [InlineData(WorkspaceRole.Builder, new[] { Permission.UseApps, Permission.ReadRuns, Permission.ReadRunContent })]
    [InlineData(WorkspaceRole.Viewer, new[] { Permission.UseApps })]
    public void A_key_holds_no_more_than_the_role_of_the_person_who_caps_it(WorkspaceRole role, Permission[] held) =>
        KeyScopes.Effective([], capped: true, role).Should().BeEquivalentTo(held);

    [Fact]
    public void A_key_whose_person_is_no_longer_a_member_holds_nothing()
    {
        KeyScopes.Effective([], capped: true, role: null).Should().BeEmpty();
        KeyScopes.Effective(["useApps"], capped: true, role: null).Should().BeEmpty();
        KeyScopes.Effective(["manageKeys", "useApps"], capped: true, WorkspaceRole.Builder).Should().BeEquivalentTo([Permission.UseApps]);
        KeyScopes.Effective(["manageKeys"], capped: false, role: null).Should().BeEquivalentTo([Permission.ManageKeys], "no route opens it to a key all the same");
    }

    [Fact]
    public void The_context_of_a_key_carries_its_scope_and_the_default_for_a_key_opened_without_one()
    {
        var context = new WorkspaceContext();
        IWorkspaceContext view = context;
        var key = new Principal(new WorkspaceId("acme"), "key:abcdefabcdef", PrincipalKind.Service);
        using (WorkspaceContext.Begin(key, role: null, [], new HashSet<Permission> { Permission.ReadRuns }))
        {
            view.KeyPermissions.Should().BeEquivalentTo([Permission.ReadRuns]);
        }

        using (WorkspaceContext.Begin(key, role: null, []))
        {
            view.KeyPermissions.Should().BeEquivalentTo(KeyScopes.Default);
        }

        using (WorkspaceContext.Begin(new Principal(new WorkspaceId("acme"), "user:1", PrincipalKind.User), WorkspaceRole.Owner))
        {
            view.KeyPermissions.Should().BeEmpty("a member holds a role, not a key's scope");
        }

        view.KeyPermissions.Should().BeEmpty();
    }
}

/// <summary>L10, section 8: how the search of a workspace ranks an object against the text.</summary>
public sealed class WorkspaceSearchRankTests
{
    private static int? Rank(string text, string name, string? slug = null, string? description = null) => new WorkspaceSearch(text, new HashSet<string>(), 10).Rank(name, slug, description);

    [Fact]
    public void Exact_then_prefix_then_a_word_s_prefix_then_within_then_mentioned()
    {
        Rank("orders", "Orders", "orders").Should().Be(WorkspaceSearch.Exact);
        Rank("ORDERS", "Something else", "orders").Should().Be(WorkspaceSearch.Exact, "the slug is the text, whatever the case");
        Rank("ord", "Orders intake", "orders-intake").Should().Be(WorkspaceSearch.Prefix);
        Rank("intake", "Orders intake", "orders-intake").Should().Be(WorkspaceSearch.WordPrefix);
        Rank("take", "Orders intake", "orders-intake").Should().Be(WorkspaceSearch.Contains);
        Rank("wrong", "Returns", "returns", "Takes back orders that went wrong.").Should().Be(WorkspaceSearch.Mentions);
        Rank("returns wrong", "Returns", "returns", "Takes back orders that went wrong.").Should().Be(WorkspaceSearch.Mentions, "every word is somewhere in it");
        Rank("returns missing", "Returns", "returns", "Takes back orders that went wrong.").Should().BeNull("one word is nowhere in it");
        Rank("billing", "Orders", "orders").Should().BeNull();
        Rank("   ", "Orders", "orders").Should().BeNull();
    }

    [Fact]
    public void A_search_wants_every_kind_unless_it_names_some()
    {
        new WorkspaceSearch("x", new HashSet<string>(), 10).Wants(SearchKinds.Run).Should().BeTrue();
        var some = new WorkspaceSearch("x", new HashSet<string> { SearchKinds.Design }, 10);
        some.Wants(SearchKinds.Design).Should().BeTrue();
        some.Wants(SearchKinds.App).Should().BeFalse();
        SearchKinds.All.Should().Equal("solution", "design", "app", "tool", "mcp_server", "skill", "prompt", "run");
    }
}
