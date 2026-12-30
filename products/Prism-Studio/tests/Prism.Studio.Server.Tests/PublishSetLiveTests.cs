using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Kernel;
using Prism.Studio.Publishing.Publication;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces;
using static Prism.Studio.Server.Tests.PublishRoutesTests;
using static Prism.Studio.Server.Tests.WorkspaceRoutesTests;

namespace Prism.Studio.Server.Tests;

/// <summary>A publication that names apps to set live (<c>setLive</c>; L09, section 2.3): the version and every app's switch are committed in one
/// transaction or nothing is, each switch recorded as any change of a live version is; an app's permission, design and evaluation gates refuse the
/// whole publication; where the workspace asks for a second person, the approval publishes and sets live together. The design of
/// <see cref="LiveApp"/>: the app <c>desk</c> over the design <c>helper</c>.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class PublishSetLiveTests(PostgreSqlFixture postgres)
{
    private const string Inbox = LiveApp.Acme + "/inbox";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<long> VersionsAsync(ServerRig rig) => LiveApp.CountAsync(rig, "SELECT count(*) FROM prism_studio.design_versions");

    private static Task<long> HistoryAsync(ServerRig rig) => LiveApp.CountAsync(rig, "SELECT count(*) FROM prism_studio.app_live_history");

    private static async Task<JsonElement> AppAsync(LiveApp live, string app) => (await live.Ada.SendAsync(HttpMethod.Get, $"{LiveApp.Acme}/apps/{app}")).Body;

    [Fact]
    public async Task A_publication_sets_the_apps_it_names_live_with_the_version_and_records_each_switch()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var live = await LiveApp.CreateAsync(rig, versions: 1, live: 1);
        var (made, portal) = await live.Ada.SendAsync(HttpMethod.Post, $"{LiveApp.Acme}/apps", new { name = "Portal", kind = "api", design = "helper" });
        made.StatusCode.Should().Be(HttpStatusCode.Created, portal.ToString());
        var hash = await SaveAsync(live.Ada, live.Design, Agent("Help customers, take 2."));

        // One app by its slug, the other by its identifier.
        var (published, view) = await live.Ada.SendAsync(HttpMethod.Post, $"{live.Design}:publish",
            new { draftHash = hash, notes = "The second take.", setLive = new[] { "desk", portal.GetProperty("id").GetString() } });

        published.StatusCode.Should().Be(HttpStatusCode.Created, view.ToString());
        view.GetProperty("version").GetProperty("number").GetInt32().Should().Be(2);
        var switched = view.GetProperty("live").EnumerateArray().ToList();
        switched.Select(s => s.GetProperty("app").GetString()).Should().Equal("desk", "portal");
        switched.Should().OnlyContain(s => s.GetProperty("version").GetInt32() == 2);
        switched[0].GetProperty("from").GetInt32().Should().Be(1);
        switched[0].GetProperty("id").GetString().Should().Be((await AppAsync(live, "desk")).GetProperty("id").GetString());
        (switched[1].TryGetProperty("from", out var before) && before.ValueKind != JsonValueKind.Null).Should().BeFalse("the portal was not live");
        (await AppAsync(live, "desk")).GetProperty("liveVersion").GetInt32().Should().Be(2);
        (await AppAsync(live, "portal")).GetProperty("liveVersion").GetInt32().Should().Be(2);

        // Each switch is in the app's history with the version's notes as its reason, in the audit trail and in the outbox, as PUT …/live writes them.
        var (_, history) = await live.Ada.SendAsync(HttpMethod.Get, $"{LiveApp.App}/live/history");
        var last = history.GetProperty("items")[0];
        last.GetProperty("version").GetInt32().Should().Be(2);
        last.GetProperty("from").GetInt32().Should().Be(1);
        last.GetProperty("reason").GetString().Should().Be("The second take.");
        last.GetProperty("by").GetProperty("name").GetString().Should().Be("Ada");
        var audited = await LiveApp.AuditAsync(rig, "studio.app.live_changed");
        audited.Should().HaveCount(3, "the first version made live, and the two switches of the publication");
        audited[^1].GetProperty("details").GetProperty("to").GetString().Should().Be("2");
        audited[^1].GetProperty("details").GetProperty("by").GetString().Should().Be($"user:{live.AdaId:D}");
        (await LiveApp.CountAsync(rig, "SELECT count(*) FROM prism_studio.outbox_messages WHERE type = 'studio.app.live_changed'")).Should().Be(3);

        // The next run of the app takes the version the publication set live.
        rig.Agents.AddAgent(new Prism.Studio.Testing.FakeAgent(LiveApp.Entry, view.GetProperty("entry").GetProperty("version").GetString()!) { Output = "Answer 2." });
        var (run, _) = await live.RunAsync();
        (await live.LinkAsync(run)).Version.Should().Be(2);

        // The draft equals the latest version: nothing is published, and the apps named are set live on it; one that serves it already is unchanged.
        (await live.SetLiveAsync(1)).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        var (again, same) = await live.Ada.SendAsync(HttpMethod.Post, $"{live.Design}:publish", new { draftHash = hash, setLive = new[] { "desk", "portal" } });
        again.StatusCode.Should().Be(HttpStatusCode.OK, same.ToString());
        same.GetProperty("unchanged").GetBoolean().Should().BeTrue();
        same.GetProperty("live").EnumerateArray().Select(s => (s.GetProperty("app").GetString(), s.GetProperty("version").GetInt32(), s.GetProperty("from").GetInt32()))
            .Should().Equal(("desk", 2, 1), ("portal", 2, 2));
        (await AppAsync(live, "desk")).GetProperty("liveVersion").GetInt32().Should().Be(2);
        (await VersionsAsync(rig)).Should().Be(2);
        (await HistoryAsync(rig)).Should().Be(5, "the first version, the publication's two, the roll-back and the desk set live again; the portal's did not change");

        // A publication that names no app answers as it always did.
        var plain = await SaveAsync(live.Ada, live.Design, Agent("Help customers, take 3."));
        var (third, without) = await live.Ada.SendAsync(HttpMethod.Post, $"{live.Design}:publish", new { draftHash = plain });
        third.StatusCode.Should().Be(HttpStatusCode.Created, without.ToString());
        (without.TryGetProperty("live", out var none) && none.ValueKind != JsonValueKind.Null).Should().BeFalse();
        (await AppAsync(live, "desk")).GetProperty("liveVersion").GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task A_repeated_key_answers_the_publication_with_its_switches_and_another_list_of_apps_is_another_request()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var live = await LiveApp.CreateAsync(rig, versions: 1, live: 1);
        var hash = await SaveAsync(live.Ada, live.Design, Agent("Help customers, take 2."));
        var key = new Dictionary<string, string> { ["Idempotency-Key"] = "publish-and-go-live" };

        var (first, view) = await live.Ada.SendAsync(HttpMethod.Post, $"{live.Design}:publish", new { draftHash = hash, setLive = new[] { "desk" } }, key);
        var (second, same) = await live.Ada.SendAsync(HttpMethod.Post, $"{live.Design}:publish", new { draftHash = hash, setLive = new[] { "desk" } }, key);
        var (other, problem) = await live.Ada.SendAsync(HttpMethod.Post, $"{live.Design}:publish", new { draftHash = hash }, key);

        first.StatusCode.Should().Be(HttpStatusCode.Created, view.ToString());
        second.StatusCode.Should().Be(HttpStatusCode.Created, same.ToString());
        same.GetProperty("version").GetProperty("id").GetString().Should().Be(view.GetProperty("version").GetProperty("id").GetString());
        same.GetProperty("live")[0].GetProperty("app").GetString().Should().Be("desk");
        same.GetProperty("live")[0].GetProperty("from").GetInt32().Should().Be(1);
        other.StatusCode.Should().Be(HttpStatusCode.Conflict, problem.ToString());
        problem.GetProperty("code").GetString().Should().Be("studio.idempotency.mismatch");
        (await VersionsAsync(rig)).Should().Be(2);
        (await HistoryAsync(rig)).Should().Be(2, "the switch was made once");
    }

    [Fact]
    public async Task An_app_that_cannot_be_set_live_refuses_the_whole_publication()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var live = await LiveApp.CreateAsync(rig, versions: 1, live: 1);
        (await live.Ada.SendAsync(HttpMethod.Post, $"{LiveApp.Acme}/solutions/support/designs", new { slug = "other", name = "Other", kind = "agent" })).Response.StatusCode
            .Should().Be(HttpStatusCode.Created);
        (await live.Ada.SendAsync(HttpMethod.Post, $"{LiveApp.Acme}/apps", new { name = "Elsewhere", kind = "api", design = "other" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await live.Ada.SendAsync(HttpMethod.Post, $"{LiveApp.Acme}/apps", new { name = "Portal", kind = "api", design = "helper" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        var hash = await SaveAsync(live.Ada, live.Design, Agent("Help customers, take 2."));

        // An app the workspace does not have.
        var (unknown, missing) = await live.Ada.SendAsync(HttpMethod.Post, $"{live.Design}:publish", new { draftHash = hash, setLive = new[] { "portal", "nobody" } });
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound, missing.ToString());
        missing.GetProperty("details").GetProperty("app").GetString().Should().Be("nobody");

        // An app of another design.
        var (foreign, problem) = await live.Ada.SendAsync(HttpMethod.Post, $"{live.Design}:publish", new { draftHash = hash, setLive = new[] { "desk", "elsewhere" } });
        foreign.StatusCode.Should().Be(HttpStatusCode.BadRequest, problem.ToString());
        problem.GetProperty("errors")[0].GetProperty("field").GetString().Should().Be("setLive");
        problem.GetProperty("errors")[0].GetProperty("code").GetString().Should().Be("other_design");

        // A list that is not one of apps.
        (await live.Ada.SendAsync(HttpMethod.Post, $"{live.Design}:publish", new { draftHash = hash, setLive = new[] { "desk", "" } })).Response.StatusCode
            .Should().Be(HttpStatusCode.BadRequest);

        // A person who may not set the app's live version.
        var (vic, vicId) = await SignUpAsync(rig, "Vic");
        await MemberAsync(rig, vicId, "viewer");
        (await vic.SendAsync(HttpMethod.Post, $"{live.Design}:publish", new { draftHash = hash, setLive = new[] { "desk" } })).Response.StatusCode
            .Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.Forbidden);

        // An app whose live version an evaluation set gates: no run of the set has passed against a version made only now. The other app named
        // stays where it was, and nothing is published.
        var set = Guid.CreateVersion7();
        await LiveApp.ExecuteAsync(rig, $"UPDATE prism_studio.apps SET evaluation_gates = ARRAY['{set}']::uuid[] WHERE slug = 'desk'");
        var (gated, refusal) = await live.Ada.SendAsync(HttpMethod.Post, $"{live.Design}:publish", new { draftHash = hash, setLive = new[] { "portal", "desk" } });
        gated.StatusCode.Should().Be(HttpStatusCode.Conflict, refusal.ToString());
        refusal.GetProperty("code").GetString().Should().Be("studio.app.gate_failed");
        refusal.GetProperty("details").GetProperty("app").GetString().Should().Be("desk");
        refusal.GetProperty("details").GetProperty("set").GetString().Should().Be(set.ToString("D"));
        refusal.GetProperty("details").GetProperty("version").GetString().Should().Be("2");
        refusal.GetProperty("details").GetProperty("result").GetString().Should().Be("missing");

        (await VersionsAsync(rig)).Should().Be(1, "no refusal publishes anything");
        (await HistoryAsync(rig)).Should().Be(1);
        (await AppAsync(live, "desk")).GetProperty("liveVersion").GetInt32().Should().Be(1);
        (await LiveApp.CountAsync(rig, "SELECT count(*) FROM prism_studio.apps WHERE slug = 'portal' AND live_version IS NULL")).Should().Be(1, "the portal is not live");

        // Without the gated app, the publication and the other app's switch go through.
        var (published, view) = await live.Ada.SendAsync(HttpMethod.Post, $"{live.Design}:publish", new { draftHash = hash, setLive = new[] { "portal" } });
        published.StatusCode.Should().Be(HttpStatusCode.Created, view.ToString());
        (await AppAsync(live, "portal")).GetProperty("liveVersion").GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task A_failure_after_the_switches_and_before_the_commit_leaves_neither_the_version_nor_a_switch()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var live = await LiveApp.CreateAsync(rig, versions: 1, live: 1);
        (await live.Ada.SendAsync(HttpMethod.Post, $"{LiveApp.Acme}/apps", new { name = "Portal", kind = "api", design = "helper" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        var hash = await SaveAsync(live.Ada, live.Design, Agent("Help customers, take 2."));

        var act = async () =>
        {
            using var scope = rig.App.Services.CreateScope();
            using (WorkspaceContext.Begin(new Principal(ServerRig.Acme, "user:" + live.AdaId.ToString("D"), PrincipalKind.User), WorkspaceRole.Builder))
            {
                var publisher = scope.ServiceProvider.GetRequiredService<Publisher>();
                publisher.Fault = at => at == "live" ? throw new InvalidOperationException($"Injected at {at}.") : ValueTask.CompletedTask;
                return await publisher.PublishAsync("support", "helper", new PublishBody { DraftHash = hash, SetLive = ["desk", "portal"] }, null, Ct);
            }
        };

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("Injected*");
        (await VersionsAsync(rig)).Should().Be(1);
        (await LiveApp.CountAsync(rig, "SELECT coalesce(latest_version, 0) FROM prism_studio.designs WHERE slug = 'helper'")).Should().Be(1);
        (await HistoryAsync(rig)).Should().Be(1);
        (await LiveApp.AuditAsync(rig, "studio.app.live_changed")).Should().ContainSingle();
        (await LiveApp.CountAsync(rig, "SELECT count(*) FROM prism_studio.outbox_messages WHERE type IN ('studio.app.live_changed', 'studio.design.published')")).Should().Be(2,
            "the first version and its switch, and nothing of the publication that failed");
        (await AppAsync(live, "desk")).GetProperty("liveVersion").GetInt32().Should().Be(1);
        (await LiveApp.CountAsync(rig, "SELECT count(*) FROM prism_studio.apps WHERE slug = 'portal' AND live_version IS NULL")).Should().Be(1);
    }

    [Fact]
    public async Task With_a_second_approver_the_approval_publishes_and_sets_live_together_for_the_publisher()
    {
        await using var rig = await ServerRig.CreateAsync(postgres, policy: null);
        var live = await LiveApp.CreateAsync(rig, versions: 1, live: 1);
        var (bea, beaId) = await SignUpAsync(rig, "Bea");
        await MemberAsync(rig, beaId, "admin");
        (await rig.SendAsync(HttpMethod.Put, "policy", ServerRig.Admin, new { publishing = new { secondApprover = true } })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        var hash = await SaveAsync(live.Ada, live.Design, Agent("Help customers, take 2."));

        // An app that is not this design's is refused when it is asked, not when it is approved.
        (await live.Ada.SendAsync(HttpMethod.Post, $"{live.Design}:publish", new { draftHash = hash, setLive = new[] { "nobody" } })).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var (asked, change) = await live.Ada.SendAsync(HttpMethod.Post, $"{live.Design}:publish", new { draftHash = hash, notes = "The second take.", setLive = new[] { "desk" } });
        asked.StatusCode.Should().Be(HttpStatusCode.Accepted, change.ToString());
        change.GetProperty("request").GetProperty("setLive").EnumerateArray().Select(a => a.GetString()).Should().Equal("desk");
        var id = $"st:{change.GetProperty("id").GetString()}";
        (await VersionsAsync(rig)).Should().Be(1, "a publication that waits publishes nothing and sets nothing live");
        (await AppAsync(live, "desk")).GetProperty("liveVersion").GetInt32().Should().Be(1);
        var (_, theirs) = await bea.SendAsync(HttpMethod.Get, Inbox);
        theirs.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == id).GetProperty("request").GetProperty("setLive")[0].GetString().Should().Be("desk");

        var (approved, decided) = await bea.SendAsync(HttpMethod.Post, $"{Inbox}/{id}/decision", new { decision = "approve" });

        approved.StatusCode.Should().Be(HttpStatusCode.OK, decided.ToString());
        (await VersionsAsync(rig)).Should().Be(2);
        (await AppAsync(live, "desk")).GetProperty("liveVersion").GetInt32().Should().Be(2);
        var (_, history) = await live.Ada.SendAsync(HttpMethod.Get, $"{LiveApp.App}/live/history");
        var last = history.GetProperty("items")[0];
        last.GetProperty("version").GetInt32().Should().Be(2);
        last.GetProperty("by").GetProperty("name").GetString().Should().Be("Ada");
        last.GetProperty("approvedBy").GetProperty("name").GetString().Should().Be("Bea");
        var audit = (await LiveApp.AuditAsync(rig, "studio.app.live_changed")).Last().GetProperty("details");
        audit.GetProperty("by").GetString().Should().Be($"user:{live.AdaId:D}");
        audit.GetProperty("approver").GetString().Should().Be($"user:{beaId:D}");
    }
}
