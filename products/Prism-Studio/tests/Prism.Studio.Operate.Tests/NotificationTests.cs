using Prism.Studio.Apps;
using Prism.Studio.Kernel;
using Prism.Studio.Operate.Inbox;
using Prism.Studio.Workspaces;
using static Prism.Studio.Operate.Tests.InboxRig;

namespace Prism.Studio.Operate.Tests;

/// <summary>T11.2: a notification for each person an item is for; one email each, none for a person who turned it off, and none that holds the
/// request's content.</summary>
public sealed class NotificationTests
{
    private static readonly Guid Dana = Guid.Parse("0196f000-0000-7000-8000-00000000000d");
    private static readonly Guid Ann = Guid.Parse("0196f000-0000-7000-8000-00000000000a");

    private static InboxArrival Refund(string id = "ag:item-1") =>
        new(Acme, id, "toolApproval", new RunId("run_1")) { Assignees = ["group:finance"], Title = "refund_order" };

    [Fact]
    public async Task One_email_for_an_item_and_a_person_none_for_one_who_turned_it_off_and_none_with_the_requests_content()
    {
        var rig = new InboxRig();
        rig.People.ByAssignee["group:finance"] = [Dana, Ann];
        await rig.Store.SetEmailAsync(Acme, Ann, false, rig.Time.GetUtcNow(), Ct);
        var mail = new Mail();

        await rig.Signals.AddedAsync(Refund(), Ct);
        await rig.Signals.AddedAsync(Refund(), Ct);
        (await rig.Mailer(mail).RunOnceAsync(Ct)).Should().Be(1);

        rig.Store.Rows.Select(r => r.Person).Should().BeEquivalentTo([Dana, Ann], "a row for each person, once");
        var sent = mail.Sent.Should().ContainSingle().Subject;
        sent.User.Should().Be(Dana);
        sent.Workspace.Should().Be("Acme support");
        sent.Title.Should().Be("A tool approval: refund_order");
        sent.Path.Should().Be("w/acme/inbox?item=ag%3Aitem-1");
        sent.Title.Should().NotContain("amount").And.NotContain("A-1009");
    }

    [Fact]
    public async Task No_email_for_an_item_decided_before_it_is_sent_and_the_list_counts_what_is_unread_and_waiting()
    {
        var rig = new InboxRig();
        rig.People.ByAssignee["group:finance"] = [Dana];
        var mail = new Mail();
        await rig.Signals.AddedAsync(Refund("ag:item-1"), Ct);
        await rig.Signals.AddedAsync(Refund("ag:item-2") with { Run = new RunId("run_2") }, Ct);
        await rig.Signals.RemovedAsync(Acme, new RunId("run_1"), "ag:item-1", Ct);
        (await rig.Mailer(mail).RunOnceAsync(Ct)).Should().Be(2);
        mail.Sent.Should().ContainSingle().Which.Path.Should().EndWith("ag%3Aitem-2");

        using (WorkspaceContext.Begin(Member($"user:{Dana}"), WorkspaceRole.Builder))
        {
            var service = new NotificationService(rig.Store, new WorkspaceContext(), rig.Time);
            var page = (await service.ListAsync(50, Ct)).Value;
            page.Items.Should().HaveCount(2);
            page.Unread.Should().Be(1, "the decided item no longer counts");
            (await service.ReadAsync(new NotificationsReadBody(), Ct)).Value.Unread.Should().Be(0);
            (await service.SetSettingsAsync(new NotificationSettingsBody { Email = false }, Ct)).Value.Email.Should().BeFalse();
            (await service.SettingsAsync(Ct)).Value.Email.Should().BeFalse();
            (await service.SetSettingsAsync(new NotificationSettingsBody(), Ct)).Error!.Fields.Single().Field.Should().Be("email");
            (await service.ReadAsync(new NotificationsReadBody { Ids = [.. Enumerable.Range(0, 201).Select(_ => Guid.NewGuid())] }, Ct)).IsFailure.Should().BeTrue();
        }

        using (WorkspaceContext.Begin(new Principal(Acme, "key:dev", PrincipalKind.Service), WorkspaceRole.Builder))
        {
            (await new NotificationService(rig.Store, new WorkspaceContext(), rig.Time).ListAsync(50, Ct)).Error!.Code.Should().Be(StudioErrors.AuthForbidden);
        }
    }

    [Fact]
    public void Assignees_name_people_groups_roles_or_everyone_who_holds_the_permission()
    {
        var (people, groups, roles) = PostgreSqlInboxRecipients.Split([$"user:{Dana}", Ann.ToString(), "group:finance", "group:role:admin"], "approvals.decide");
        people.Should().Equal(Dana, Ann);
        groups.Should().Equal("finance");
        roles.Should().Equal("admin");

        var (_, _, everyone) = PostgreSqlInboxRecipients.Split([], "approvals.decide");
        everyone.Should().BeEquivalentTo(["viewer", "builder", "admin", "owner"]);
        PostgreSqlInboxRecipients.Split(["group:" + InboxAssignments.DecidersGroup], "runs.answer").Roles.Should().NotBeEmpty();
    }

    [Fact]
    public void A_notifications_title_says_what_waits_and_never_more_than_two_hundred_characters()
    {
        InboxSignals.Title(Refund() with { Title = null, Kind = "question" }).Should().Be("A question");
        InboxSignals.Title(Refund() with { Kind = "stepApproval", Title = "refund-ok" }).Should().Be("An approval step: refund-ok");
        InboxSignals.Title(Refund() with { Title = new string('x', 500) }).Should().HaveLength(200);
    }
}
