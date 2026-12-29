using System.Text.Json;
using Prism.Studio.Apps;
using Prism.Studio.Kernel;
using Prism.Studio.Operate.Inbox;
using Prism.Studio.Planes;
using Prism.Studio.Testing;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Operate.Tests;

/// <summary>T3.5: the first inbox over Prism-Agents' pending items (L09, section 3.4).</summary>
public sealed class InboxTests
{
    private static readonly WorkspaceId Acme = new("acme");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Principal Member(WorkspaceRole role = WorkspaceRole.Builder, string subject = "user:ana", params string[] groups) =>
        new Principal(Acme, subject, PrincipalKind.User) { Groups = groups }.WithPermissions(PermissionMap.For(role));

    private static async Task<(FakeAgentPlane Agents, RunId Run)> WaitingAsync(FakeAgent agent)
    {
        var agents = new FakeAgentPlane().AddAgent(agent);
        var run = new RunId("run_1");
        await agents.StartRunAsync(Member(), new AgentRunStart(agent.Name, agent.Version, run), Ct);
        return (agents, run);
    }

    private static async Task<T> AsAsync<T>(Principal principal, Func<InboxService, Task<T>> act, FakeAgentPlane agents)
    {
        using (WorkspaceContext.Begin(principal, WorkspaceRole.Builder))
        {
            return await act(new InboxService(agents, new WorkspaceContext()));
        }
    }

    [Fact]
    public async Task A_pending_tool_approval_appears_for_an_approver_is_decided_once_and_resumes_the_run()
    {
        var (agents, run) = await WaitingAsync(new FakeAgent("support--refunds", "v1") { ApprovalAssignees = ["group:finance"], Output = "Refunded." });
        var dana = Member(subject: "user:dana", groups: "finance");

        var page = (await AsAsync(dana, s => s.ListAsync(50, Ct), agents)).Value;
        var item = page.Items.Should().ContainSingle().Subject;
        item.Kind.Should().Be("toolApproval");
        item.CanDecide.Should().BeTrue();
        item.RunId.Should().Be(run.Value);
        item.Id.Should().StartWith("ag:");
        (await AsAsync(Member(), s => s.ListAsync(50, Ct), agents)).Value.Items.Single().CanDecide.Should().BeFalse("ana is not in finance");

        var decided = await AsAsync(dana, s => s.DecideAsync(item.Id, new DecisionBody { Decision = "approve", Comment = "Fine." }, Ct), agents);
        decided.Value.CanDecide.Should().BeFalse();
        (await agents.GetRunAsync(dana, run, Ct))!.Status.Should().Be("Completed");
        (await agents.GetRunAsync(dana, run, Ct))!.Output.Should().Be("Refunded.");

        var again = await AsAsync(dana, s => s.DecideAsync(item.Id, new DecisionBody { Decision = "reject" }, Ct), agents);
        again.Error!.Code.Should().Be(StudioErrors.InboxAlreadyDecided);
        (await AsAsync(dana, s => s.ListAsync(50, Ct), agents)).Value.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task An_approval_assigned_to_a_role_is_decided_by_a_member_with_that_role_whose_directory_groups_do_not_name_it()
    {
        // The runtime names a role as the group its members carry (role:builder as group:role:builder); a member's groups from the directory never
        // do, and the scope of their request adds it by their role.
        var (agents, run) = await WaitingAsync(new FakeAgent("support--refunds", "v1") { ApprovalAssignees = ["group:role:builder"], Output = "Refunded." });
        var dana = new Principal(Acme, "user:dana", PrincipalKind.User);
        var sam = new Principal(Acme, "user:sam", PrincipalKind.User);

        var item = (await AsRoleAsync(dana, WorkspaceRole.Builder, s => s.ListAsync(50, Ct), agents)).Value.Items.Should().ContainSingle().Subject;
        item.CanDecide.Should().BeTrue("dana is a builder");
        (await AsRoleAsync(sam, WorkspaceRole.Viewer, s => s.ListAsync(50, Ct), agents)).Value.Items.Single().CanDecide.Should().BeFalse("sam is a viewer");
        (await AsRoleAsync(sam, WorkspaceRole.Viewer, s => s.DecideAsync(item.Id, new DecisionBody { Decision = "approve" }, Ct), agents)).Error!.Code
            .Should().Be(StudioErrors.InboxNotAssigned);

        // The component decides by the caller's groups too: the decision reaches it as dana's, with the role's group.
        (await AsRoleAsync(dana, WorkspaceRole.Builder, s => s.DecideAsync(item.Id, new DecisionBody { Decision = "approve" }, Ct), agents)).IsSuccess.Should().BeTrue();
        (await agents.GetRunAsync(Member(subject: "user:dana"), run, Ct))!.Status.Should().Be("Completed");
    }

    private static async Task<T> AsRoleAsync<T>(Principal principal, WorkspaceRole role, Func<InboxService, Task<T>> act, FakeAgentPlane agents)
    {
        using (WorkspaceContext.Begin(principal, role))
        {
            return await act(new InboxService(agents, new WorkspaceContext()));
        }
    }

    [Fact]
    public async Task Someone_not_assigned_and_a_key_are_refused_and_a_bad_identifier_is_not_found()
    {
        var (agents, run) = await WaitingAsync(new FakeAgent("support--refunds", "v1") { ApprovalAssignees = ["group:finance"] });
        var id = InboxIds.For(InboxIds.Agents, run, $"{run.Value}/0/call-1");
        (await AsAsync(Member(), s => s.DecideAsync(id, new DecisionBody { Decision = "approve" }, Ct), agents)).Error!.Code.Should().Be(StudioErrors.InboxNotAssigned);
        (await AsAsync(Member(), s => s.AnswerAsync(id, new InboxAnswerBody { Values = JsonElement.Parse("1") }, Ct), agents)).Error!.Code.Should().Be("studio.validation");

        var key = new Principal(Acme, "key:dev-1", PrincipalKind.Service);
        (await AsAsync(key, s => s.ListAsync(50, Ct), agents)).Error!.Code.Should().Be(StudioErrors.AuthForbidden);
        (await AsAsync(Member(), s => s.DecideAsync("ag:not-base64!", new DecisionBody { Decision = "approve" }, Ct), agents)).Error!.Code.Should().Be(StudioErrors.NotFound);
        (await AsAsync(Member(), s => s.DecideAsync("wf:" + id[3..], new DecisionBody { Decision = "approve" }, Ct), agents)).Error!.Code.Should().Be(StudioErrors.NotFound);
        (await AsAsync(Member(), s => s.DecideAsync(InboxIds.For(InboxIds.Agents, new RunId("run_none"), "x"), new DecisionBody { Decision = "approve" }, Ct), agents))
            .Error!.Code.Should().Be(StudioErrors.NotFound);
        (await AsAsync(Member(), s => s.DecideAsync(id, new DecisionBody { Decision = "maybe" }, Ct), agents)).Error!.Fields.Single().Field.Should().Be("decision");
        (await AsAsync(Member(), s => s.DecideAsync(id, new DecisionBody { Decision = "approve_with_modification" }, Ct), agents)).Error!.Fields.Single().Field.Should().Be("modified");
        (await AsAsync(Member(), s => s.DecideAsync(id, null, Ct), agents)).IsFailure.Should().BeTrue();
    }

    [Fact]
    public async Task A_question_is_answered_once_and_an_approval_with_modification_is_forwarded()
    {
        var (agents, run) = await WaitingAsync(new FakeAgent("support--triage", "v1") { Question = "Which order?" });
        var item = (await AsAsync(Member(WorkspaceRole.Viewer), s => s.ListAsync(10, Ct), agents)).Value.Items.Single();
        item.Kind.Should().Be("question");
        item.Request!.Value.GetProperty("question").GetString().Should().Be("Which order?");
        (await AsAsync(Member(WorkspaceRole.Viewer), s => s.DecideAsync(item.Id, new DecisionBody { Decision = "approve" }, Ct), agents)).Error!.Code.Should().Be("studio.validation");
        (await AsAsync(Member(WorkspaceRole.Viewer), s => s.AnswerAsync(item.Id, null, Ct), agents)).Error!.Fields.Single().Field.Should().Be("values");
        (await AsAsync(Member(WorkspaceRole.Viewer), s => s.AnswerAsync(item.Id, new InboxAnswerBody { Values = JsonElement.Parse("\"A-1009\"") }, Ct), agents)).IsSuccess.Should().BeTrue();
        (await AsAsync(Member(), s => s.AnswerAsync(item.Id, new InboxAnswerBody { Values = JsonElement.Parse("\"A-1009\"") }, Ct), agents)).Error!.Code.Should().Be(StudioErrors.InboxAlreadyDecided);

        var (open, other) = await WaitingAsync(new FakeAgent("support--refunds", "v1") { ApprovalAssignees = [] });
        var approval = (await AsAsync(Member(), s => s.ListAsync(10, Ct), open)).Value.Items.Single();
        (await AsAsync(Member(), s => s.DecideAsync(approval.Id, new DecisionBody { Decision = "approve_with_modification", Modified = JsonElement.Parse("""{"amount":10}""") }, Ct), open))
            .IsSuccess.Should().BeTrue();
        (await open.GetRunAsync(Member(), other, Ct))!.Status.Should().Be("Completed");
    }

    [Fact]
    public void Who_may_decide_follows_the_permission_and_the_assignees()
    {
        var item = new PendingItem("r/0/c", PendingKind.ToolApproval, new RunId("run_1"), "prism-agents") { Assignees = ["group:finance", "user:sam", InboxService.DecidersGroup] };
        InboxService.MayDecide(Member(subject: "sam"), item).Should().BeTrue();
        InboxService.MayDecide(Member(subject: "user:ana"), item).Should().BeTrue("every member who may decide is in the deciders' group");
        InboxService.MayDecide(Member(subject: "user:ana") with { Permissions = new HashSet<string>() }, item).Should().BeFalse();
        InboxService.MayDecide(Member(subject: "user:ana"), item with { Assignees = ["finance"] }).Should().BeFalse();
        InboxService.MayDecide(Member(subject: "user:ana", groups: "finance"), item with { Assignees = ["finance"] }).Should().BeTrue();
    }

    [Fact]
    public void An_inbox_identifier_round_trips_and_rejects_what_is_not_one()
    {
        var id = InboxIds.For(InboxIds.Agents, new RunId("run_9"), "run_9/2/call+/x");
        InboxIds.TryRead(id, out var queue, out var run, out var request).Should().BeTrue();
        (queue, run.Value, request).Should().Be(("ag", "run_9", "run_9/2/call+/x"));
        id.Should().NotContain("/").And.NotContain("+").And.NotContain("=");
        foreach (var bad in new[] { null, "", "ag", ":abc", "ag:" + new string('A', 2000), "ag:" + Convert.ToBase64String("no-newline"u8.ToArray()), "ag:" + Convert.ToBase64String("\nx"u8.ToArray()) })
        {
            InboxIds.TryRead(bad, out _, out _, out _).Should().BeFalse();
        }
    }
}

/// <summary>T7.4: the approval steps of flows in the inbox (<c>wf:</c>), through the run plane: seen by the workspace, decidable by their assignees
/// only, decided once.</summary>
public sealed class InboxWorkflowTests
{
    private static readonly WorkspaceId Acme = new("acme");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Principal Member(string subject, params string[] groups) =>
        new Principal(Acme, subject, PrincipalKind.User) { Groups = groups }.WithPermissions(PermissionMap.For(WorkspaceRole.Builder));

    private static async Task<T> AsAsync<T>(Principal principal, FakeRunPlane runs, Func<InboxService, Task<T>> act)
    {
        using (WorkspaceContext.Begin(principal, WorkspaceRole.Builder))
        {
            return await act(new InboxService(new FakeAgentPlane(), new WorkspaceContext(), runs: runs));
        }
    }

    [Fact]
    public async Task An_approval_step_appears_for_its_assignees_only_is_decided_once_and_a_second_decision_is_refused()
    {
        var runs = new FakeRunPlane().AddWorkflow(new FakeWorkflow("support--approve", "1.0.0") { ApprovalAssignees = ["group:finance"] });
        var dana = Member("dana", "finance");
        var ana = Member("ana");
        await runs.StartAsync(dana, new FlowRunStart("support--approve", "1.0.0", new RunId("run_wf_1")), Ct);

        var item = (await AsAsync(dana, runs, s => s.ListAsync(50, Ct))).Value!.Items.Should().ContainSingle().Subject;
        item.Kind.Should().Be("stepApproval");
        item.Id.Should().StartWith(InboxIds.Workflow + ":");
        item.RunId.Should().Be("run_wf_1");
        item.CanDecide.Should().BeTrue();
        item.Assignees.Should().Equal("group:finance");
        (await AsAsync(ana, runs, s => s.ListAsync(50, Ct))).Value!.Items.Single().CanDecide.Should().BeFalse("ana is not in finance");

        (await AsAsync(ana, runs, s => s.DecideAsync(item.Id, new DecisionBody { Decision = "approve" }, Ct))).Error!.Code.Should().Be(StudioErrors.InboxNotAssigned);
        var decided = await AsAsync(dana, runs, s => s.DecideAsync(item.Id, new DecisionBody { Decision = "approve", Comment = "Fine." }, Ct));
        decided.Value!.CanDecide.Should().BeFalse();

        (await AsAsync(dana, runs, s => s.DecideAsync(item.Id, new DecisionBody { Decision = "reject" }, Ct))).Error!.Code.Should().Be(StudioErrors.InboxAlreadyDecided);
        (await AsAsync(dana, runs, s => s.ListAsync(50, Ct))).Value!.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Without_a_run_plane_or_with_a_bad_identifier_a_step_is_not_found_and_a_modification_is_forwarded()
    {
        var runs = new FakeRunPlane().AddWorkflow(new FakeWorkflow("support--approve", "1.0.0") { ApprovalAssignees = ["dana"] });
        var dana = Member("dana");
        await runs.StartAsync(dana, new FlowRunStart("support--approve", "1.0.0", new RunId("run_wf_2")), Ct);
        var item = (await AsAsync(dana, runs, s => s.ListAsync(50, Ct))).Value!.Items.Single();

        using (WorkspaceContext.Begin(dana, WorkspaceRole.Builder))
        {
            (await new InboxService(new FakeAgentPlane(), new WorkspaceContext()).DecideAsync(item.Id, new DecisionBody { Decision = "approve" }, Ct))
                .Error!.Code.Should().Be(StudioErrors.NotFound);
        }

        (await AsAsync(dana, runs, s => s.DecideAsync("wf:not-base64!", new DecisionBody { Decision = "approve" }, Ct))).Error!.Code.Should().Be(StudioErrors.NotFound);
        (await AsAsync(dana, runs, s => s.DecideAsync(item.Id, new DecisionBody { Decision = "approve_with_modification", Modified = JsonElement.Parse("""{"details":"x"}""") }, Ct)))
            .IsSuccess.Should().BeTrue("the plane takes the modified proposal");
    }
}
