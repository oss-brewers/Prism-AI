using Prism.Studio.Extensions;
using Prism.Studio.Plugins.Channels;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Channels.Tests;

/// <summary>T9.6, who a sender is (L07, sections 8 and 10): a platform user is a visitor of the app, whose run carries the app's own principal and no
/// person, so none of a member's documents; where the channel links the platform's directory, the member with the sender's address runs as
/// themselves, with their role's permissions; a sender the directory gives no member's address for stays a visitor.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ChannelIdentityTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid Dana = Guid.Parse("0195f0a0-0000-7000-8000-0000000000d1");

    private static async Task<RunId> MessageAsync(ChannelRig rig, Channel channel, string user, string conversation)
    {
        var fixture = new SlackFixture();
        var reply = await rig.Receiver.ReceiveAsync(channel.Id, fixture.Event(conversation, "What is my leave balance?", addressed: true, SlackFixture.SigningSecret, user: user), Ct);
        reply.StatusCode.Should().Be(200);
        await rig.DrainAsync();
        return new RunId((await rig.ScalarAsync($"SELECT run_id FROM prism_studio.run_links ORDER BY started_at DESC LIMIT 1"))!);
    }

    private static Task MemberAsync(ChannelRig rig, Guid user, string email) => rig.ExecuteAsync($"""
        INSERT INTO prism_studio.users (id, email, display_name, status, email_confirmed, locale, time_zone, theme, failed_sign_ins, created_at, mfa_state)
        VALUES ('{user}', '{email}', 'Dana', 'Active', true, 'en-GB', 'Europe/London', 'system', 0, now(), '{"{}"}');
        INSERT INTO prism_studio.workspace_members (workspace_id, user_id, role, joined_at) VALUES ('acme', '{user}', 'viewer', now());
        """);

    [Fact]
    public async Task A_visitor__runs_as_the_app__with_no_person__so_with_no_access_to_a_member_s_documents()
    {
        await using var rig = await ChannelRig.CreateAsync(postgres);
        await MemberAsync(rig, Dana, "u1@example.com");
        var channel = await rig.ChannelAsync(await rig.ChannelAppAsync("help"), SlackChannel.Id);

        var run = await MessageAsync(rig, channel, "U1", "D1");

        rig.Agents.StartOf(ChannelRig.Acme, run)!.User.Should().BeNull("a visitor's run retrieves with the app's own scope");
        (await rig.ScalarAsync("SELECT started_by FROM prism_studio.run_links")).Should().StartWith("app:");
        (await rig.ScalarAsync("SELECT visitor_id FROM prism_studio.sessions")).Should().Be($"visitor:channel:{channel.Id:N}:D1");
        (await rig.ScalarAsync("SELECT user_id FROM prism_studio.sessions")).Should().BeEmpty();
    }

    [Fact]
    public async Task A_linked_member__runs_as_themselves__and_a_sender_without_a_member_s_address_stays_a_visitor()
    {
        await using var rig = await ChannelRig.CreateAsync(postgres);
        await MemberAsync(rig, Dana, "u1@example.com");
        var channel = await rig.ChannelAsync(await rig.ChannelAppAsync("help"), SlackChannel.Id, identity: ChannelModes.Directory);

        var member = await MessageAsync(rig, channel, "U1", "D1");
        var stranger = await MessageAsync(rig, channel, "U9", "D9");

        rig.Agents.StartOf(ChannelRig.Acme, member)!.User.Should().Be($"user:{Dana:D}");
        rig.Agents.StartOf(ChannelRig.Acme, stranger)!.User.Should().BeNull();
        (await rig.CountAsync($"SELECT count(*) FROM prism_studio.run_links WHERE started_by = 'user:{Dana:D}'")).Should().Be(1);
        rig.Platforms.Received("slack").Should().HaveCount(2).And.OnlyContain(r => r.Text == "It shipped on Monday.");
    }
}
