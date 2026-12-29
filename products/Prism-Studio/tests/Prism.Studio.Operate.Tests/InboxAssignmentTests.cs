using Prism.Studio.Apps;
using Prism.Studio.Kernel;
using Prism.Studio.Operate.Inbox;
using Prism.Studio.Planes;
using static Prism.Studio.Operate.Tests.InboxRig;

namespace Prism.Studio.Operate.Tests;

/// <summary>T11.2: a table of items and people, and who may decide each.</summary>
public sealed class InboxAssignmentTests
{
    private static readonly RunId Run = new("run_1");

    private static PendingItem Approval(params string[] assignees) => new("r/0/c", PendingKind.ToolApproval, Run, "prism-agents") { Assignees = assignees };

    private static readonly Principal Dana = Member("user:dana", WorkspaceRole.Builder, "finance");
    private static readonly Principal Sam = Member("user:sam", WorkspaceRole.Viewer);
    private static readonly Principal Lee = Member("user:lee", WorkspaceRole.Admin, "role:admin");
    private static readonly Principal Key = new Principal(Acme, "key:dev", PrincipalKind.Service).WithPermissions([]);

    public static TheoryData<string, string[], string, bool> Table => new()
    {
        { "names no one: every member who holds the permission", [], "dana", true },
        { "names no one: a viewer holds approvals.decide too", [], "sam", true },
        { "names no one: one without the permission", [], "key", false },
        { "names a person", ["user:sam"], "sam", true },
        { "names a person without the kind", ["sam"], "sam", true },
        { "names a person: another", ["user:sam"], "dana", false },
        { "names a group", ["group:finance"], "dana", true },
        { "names a group: one not in it", ["group:finance"], "sam", false },
        { "names a role", ["group:role:admin"], "lee", true },
        { "names a role: another role", ["group:role:admin"], "dana", false },
        { "names a role as a policy writes it", ["role:admin"], "lee", true },
        { "names a role by its older name", ["role:editor"], "builder", true },
        { "names a role by its older name: another role", ["group:role:editor"], "lee", false },
        { "names the deciders' group", [InboxAssignments.DecidersGroup], "sam", true },
    };

    [Theory]
    [MemberData(nameof(Table))]
    public void Who_may_decide_an_item(string because, string[] assignees, string who, bool may)
    {
        var principal = who switch { "dana" => Dana, "sam" => Sam, "lee" => Lee, "builder" => Member("user:bo", WorkspaceRole.Builder, "role:builder"), _ => Key };
        InboxAssignments.MayDecide(principal, Approval(assignees)).Should().Be(may, because);
    }

    [Fact]
    public void A_requester_does_not_approve_their_own_request_even_when_named()
    {
        var item = Approval("group:finance") with { SeparateFrom = "user:dana" };
        InboxAssignments.MayDecide(Dana, item).Should().BeFalse();
        InboxAssignments.MayDecide(Member("user:ann", groups: "finance"), item).Should().BeTrue();
        InboxAssignments.MayDecide(Dana, item, new InboxRunFacts(Run, RunComponent.Agents, "r") { Mode = RunMode.Test, StartedBy = "user:dana" })
            .Should().BeFalse("not even in the requester's own test");
    }

    [Fact]
    public void A_question_asks_for_runs_answer_and_who_else_may_decide_leaves_out_the_caller()
    {
        var question = Approval() with { Kind = PendingKind.Question };
        InboxAssignments.PermissionFor(question).Should().Be("runs.answer");
        InboxAssignments.MayDecide(Sam with { Permissions = new HashSet<string> { "approvals.decide" } }, question).Should().BeFalse();
        InboxAssignments.Others(Approval("user:dana", "group:finance", "user:sam"), Dana).Should().Equal("group:finance", "user:sam");
        InboxAssignments.SameSubject("user:x", "x").Should().BeTrue();
        InboxAssignments.SameSubject("user:x", "user:y").Should().BeFalse();
    }
}
