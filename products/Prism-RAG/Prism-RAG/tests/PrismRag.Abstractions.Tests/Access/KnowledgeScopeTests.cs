using PrismRag.Abstractions.Access;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Tests.Access;

/// <summary>The ambient caller of in-process work (C1.1).</summary>
public sealed class KnowledgeScopeTests
{
    private static readonly WorkspaceId _tenant = WorkspaceId.New();

    [Fact]
    public void No_scope__has_no_principal__and_requiring_one_throws()
    {
        Assert.Null(KnowledgeScope.Current);
        Assert.Throws<InvalidOperationException>(KnowledgeScope.Require);
    }

    [Fact]
    public void Scopes_nest__the_innermost_wins__and_closing_restores_the_outer()
    {
        var outer = new KnowledgePrincipal(_tenant, "alice", PrincipalKind.User);
        var inner = new KnowledgePrincipal(_tenant, "key:1", PrincipalKind.Key);

        using (KnowledgeScope.Begin(outer))
        {
            using (KnowledgeScope.Begin(inner))
            {
                Assert.Same(inner, KnowledgeScope.Current);
            }

            Assert.Same(outer, KnowledgeScope.Current);
        }

        Assert.Null(KnowledgeScope.Current);
    }

    [Fact]
    public void A_system_scope__names_its_reason__and_its_principal_is_the_system()
    {
        using (KnowledgeScope.BeginSystem(_tenant, "erase"))
        {
            Assert.Equal("erase", KnowledgeScope.SystemReason);
            Assert.Equal(PrincipalKind.System, KnowledgeScope.Require().Kind);
            Assert.Equal(_tenant, KnowledgeScope.Require().Tenant);
        }

        Assert.Null(KnowledgeScope.SystemReason);
    }

    [Fact]
    public async Task A_scope__flows_into_awaited_work__and_does_not_leak_out_of_it()
    {
        var principal = new KnowledgePrincipal(_tenant, "bob", PrincipalKind.User);
        await Task.Run(() =>
        {
            using (KnowledgeScope.Begin(principal))
            {
                Assert.Same(principal, KnowledgeScope.Current);
            }
        }, TestContext.Current.CancellationToken);

        Assert.Null(KnowledgeScope.Current);
    }

    [Fact]
    public void The_access_principals__are_the_subject_and_the_groups()
    {
        var principal = new KnowledgePrincipal(_tenant, "alice", PrincipalKind.User) { Groups = ["finance", "eu"] };

        Assert.Equal(["user:alice", "group:finance", "group:eu"], principal.AccessPrincipals);
    }
}
