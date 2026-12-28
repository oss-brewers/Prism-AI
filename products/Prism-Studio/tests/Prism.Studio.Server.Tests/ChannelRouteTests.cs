using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Apps;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Artefacts;
using Prism.Studio.Planes;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>T9.6 through the routes: the platforms the plugins bring; a channel of an app of kind channel made by an administrator, its secret
/// settings taken out of its settings into the secret store and never shown; builders read channels and only administrators change them; a name is
/// unique; the platform stays; each change is audited; a platform's webhook of a channel that is not enabled is 404, outside the session, and its
/// body is read up to 1 MB; and a deleted channel leaves no secret.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ChannelRouteTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<Guid> ChannelAppAsync(ServerRig rig)
    {
        var app = App.Create(Guid.CreateVersion7(), ServerRig.Acme, Guid.CreateVersion7(), Guid.CreateVersion7(), DesignKind.Agent, "support-bot", "Support bot", AppKind.Channel,
            Guid.CreateVersion7(), DateTimeOffset.UtcNow).Value!;
        app.PublishEntry(new AppEntry(ArtefactKind.Agent, "support--plain", "v1"), DateTimeOffset.UtcNow);
        await rig.App.Services.GetRequiredService<IAppStore>().AddAsync(app, Ct);
        return app.Id;
    }

    [Fact]
    public async Task A_channel__is_made_read_changed_and_deleted__its_secret_settings_never_shown__and_each_change_audited()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var app = await ChannelAppAsync(rig);
        var body = new { name = "Support on Telegram", platform = "telegram", app, settings = new { botToken = "4242:" + "secret-token", apiBaseUrl = "https://telegram.example" } };

        var (platforms, platformList) = await rig.SendAsync(HttpMethod.Get, "channel-platforms");
        var (refused, _) = await rig.SendAsync(HttpMethod.Post, "channels", ServerRig.Builder, body);
        var (created, channel) = await rig.SendAsync(HttpMethod.Post, "channels", ServerRig.Admin, body);
        var (duplicate, _) = await rig.SendAsync(HttpMethod.Post, "channels", ServerRig.Admin, body);
        var (notChannel, _) = await rig.SendAsync(HttpMethod.Post, "channels", ServerRig.Admin, body with { name = "Other", app = await rig.AppIdAsync("plain") });
        var id = channel.GetProperty("id").GetString();
        var (listed, list) = await rig.SendAsync(HttpMethod.Get, "channels", ServerRig.Builder);
        var (hidden, _) = await rig.SendAsync(HttpMethod.Get, "channels", ServerRig.Viewer);
        var (moved, _) = await rig.SendAsync(HttpMethod.Put, $"channels/{id}", ServerRig.Admin, new { name = "Support", platform = "slack", app });
        var (changed, renamed) = await rig.SendAsync(HttpMethod.Put, $"channels/{id}", ServerRig.Admin, new { name = "Support", app, groupMode = "all", settings = new { apiBaseUrl = "https://telegram.example" } });
        var hook = await rig.Client.PostAsync($"/api/v1/hooks/channels/{id}", new StringContent("{}"), Ct);
        var large = await rig.Client.PostAsync($"/api/v1/hooks/channels/{id}", new StringContent(new string('x', (1024 * 1024) + 1)), Ct);
        var (deleted, _) = await rig.SendAsync(HttpMethod.Delete, $"channels/{id}", ServerRig.Admin);

        platforms.StatusCode.Should().Be(HttpStatusCode.OK);
        platformList.EnumerateArray().Select(p => p.GetProperty("id").GetString()).Should().Contain(["telegram", "telegram-polling"]);
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        channel.GetProperty("settings").TryGetProperty("botToken", out _).Should().BeFalse("a secret setting is kept in the secret store");
        channel.GetProperty("secretSettings").EnumerateArray().Select(s => s.GetString()).Should().Equal("botToken");
        channel.GetProperty("enabled").GetBoolean().Should().BeFalse();
        channel.GetProperty("webhookPath").GetString().Should().Be($"/api/v1/hooks/channels/{id}");
        channel.ToString().Should().NotContain("secret-token");
        duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict);
        notChannel.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (listed.StatusCode, hidden.StatusCode).Should().Be((HttpStatusCode.OK, HttpStatusCode.Forbidden));
        list.GetProperty("items").EnumerateArray().Should().ContainSingle();
        moved.StatusCode.Should().Be(HttpStatusCode.BadRequest, "a channel keeps its platform");
        changed.StatusCode.Should().Be(HttpStatusCode.OK);
        (renamed.GetProperty("name").GetString(), renamed.GetProperty("groupMode").GetString()).Should().Be(("Support", "all"));
        renamed.GetProperty("secretSettings").EnumerateArray().Select(s => s.GetString()).Should().Equal(["botToken"], "a secret setting left out stays as it was kept");
        hook.StatusCode.Should().Be(HttpStatusCode.NotFound, "a channel that is not enabled answers no platform");
        large.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge, "a platform's body is read up to 1 MB and no further");
        deleted.StatusCode.Should().Be(HttpStatusCode.NoContent);
        await using (var connection = new Npgsql.NpgsqlConnection(rig.Owner))
        {
            await connection.OpenAsync(Ct);
            await using var count = new Npgsql.NpgsqlCommand(
                "SELECT (SELECT count(*) FROM prism_studio.secrets WHERE name LIKE 'channel-%') + (SELECT count(*) FROM prism_studio.secret_values WHERE name LIKE 'channel-%')", connection);
            ((long)(await count.ExecuteScalarAsync(Ct))!).Should().Be(0, "a deleted channel leaves no secret");
        }

        var audit = await rig.Agents.QueryAuditAsync(new Principal(ServerRig.Acme, "user:ada", PrincipalKind.User).WithPermissions(["audit.read"]), new AuditQuery { Limit = 500 }, Ct);
        audit.Records.Select(r => r.Entry.Action).Where(a => a.StartsWith("studio.channel.", StringComparison.Ordinal))
            .Should().Equal("studio.channel.created", "studio.channel.changed", "studio.channel.deleted");
        System.Text.Json.JsonSerializer.Serialize(audit).Should().NotContain("secret-token");
    }
}
