using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Apps;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Following;
using Prism.Studio.Apps.Running;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Artefacts;
using Prism.Studio.TestSupport;
using StudioApp = Prism.Studio.Apps.Domain.App;

namespace Prism.Studio.Server.Tests;

/// <summary>T9.1: the chat routes over HTTP (L09, section 3.1; design 08, section 2.4): an attachment uploaded and named by a turn, the turn's
/// stream whose first event names the run and the session, 202 for a caller that accepts JSON, the session list and the transcript, a rating, a
/// rename and a pin, a cancel, a deletion, and each refusal with its code.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ChatRouteTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<StudioApp> ChatAppAsync(ServerRig rig, string slug, string agent, AppAccess access = AppAccess.Members)
    {
        var app = StudioApp.Create(Guid.CreateVersion7(), ServerRig.Acme, Guid.CreateVersion7(), Guid.CreateVersion7(), DesignKind.Agent, slug, slug, AppKind.Chat,
            Guid.CreateVersion7(), DateTimeOffset.UtcNow).Value;
        app.SetAccess(access, DateTimeOffset.UtcNow);
        app.PublishEntry(new AppEntry(ArtefactKind.Agent, agent, "v1"), DateTimeOffset.UtcNow);
        await rig.App.Services.GetRequiredService<IAppStore>().AddAsync(app, Ct);
        return app;
    }

    private static async Task FollowAsync(ServerRig rig, StudioApp app, string run, Guid session)
    {
        var services = rig.App.Services;
        var follower = new RunFollower(services.GetRequiredService<IAppStore>(), services.GetRequiredService<RunComponents>(), services.GetRequiredService<RunTurnWriter>());
        await follower.FollowAsync(new FollowedRun(ServerRig.Acme, new RunId(run), app.Id, session), Ct);
    }

    private static List<(string Type, JsonElement Data)> Events(string stream) =>
        [.. stream.Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Select(frame => frame.Split('\n'))
            .Where(lines => lines.Any(l => l.StartsWith("event: ", StringComparison.Ordinal)))
            .Select(lines => (lines.First(l => l.StartsWith("event: ", StringComparison.Ordinal))[7..], JsonElement.Parse(lines.First(l => l.StartsWith("data: ", StringComparison.Ordinal))[6..])))];

    [Fact]
    public async Task A_conversation_over_http_from_upload_to_deletion()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var app = await ChatAppAsync(rig, "help", "support--plain");

        var upload = rig.Request(HttpMethod.Post, "apps/help/attachments");
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes("Order A-7"));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        form.Add(file, "file", "order.txt");
        upload.Content = form;
        var uploaded = await rig.Client.SendAsync(upload, Ct);
        var attachment = JsonElement.Parse(await uploaded.Content.ReadAsStringAsync(Ct));
        uploaded.StatusCode.Should().Be(HttpStatusCode.Created, attachment.ToString());
        (attachment.GetProperty("name").GetString(), attachment.GetProperty("mediaType").GetString(), attachment.GetProperty("sizeBytes").GetInt64())
            .Should().Be(("order.txt", "text/plain", 9L));
        var blob = attachment.GetProperty("blob").GetString()!;

        var turn = rig.Request(HttpMethod.Post, "apps/help/sessions/new/messages", body: new { text = "Where is it?", attachments = new[] { new { blob, name = "order.txt" } } });
        turn.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        var streamed = await rig.Client.SendAsync(turn, Ct);
        streamed.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
        var events = Events(await streamed.Content.ReadAsStringAsync(Ct));
        events[0].Type.Should().Be("run.started");
        var run = events[0].Data.GetProperty("runId").GetString()!;
        var session = events[0].Data.GetProperty("sessionId").GetGuid();
        events.Select(e => e.Type).Should().Contain("message.completed").And.EndWith("run.completed");
        await FollowAsync(rig, app, run, session);

        var (listed, list) = await rig.SendAsync(HttpMethod.Get, "apps/help/sessions");
        listed.StatusCode.Should().Be(HttpStatusCode.OK, list.ToString());
        var item = list.GetProperty("items").EnumerateArray().Single();
        (item.GetProperty("id").GetGuid(), item.GetProperty("state").GetString(), item.GetProperty("pinned").GetBoolean()).Should().Be((session, "idle", false));

        var (read, transcript) = await rig.SendAsync(HttpMethod.Get, $"apps/help/sessions/{session}/messages");
        read.StatusCode.Should().Be(HttpStatusCode.OK);
        var messages = transcript.GetProperty("items").EnumerateArray().ToList();
        messages.Select(m => (m.GetProperty("role").GetString(), m.GetProperty("text").GetString())).Should().Equal(("user", "Where is it?"), ("assistant", "It shipped."));
        messages[0].GetProperty("attachments")[0].GetProperty("blob").GetString().Should().Be(blob);
        messages[1].GetProperty("runId").GetString().Should().Be(run);
        transcript.TryGetProperty("nextCursor", out _).Should().BeFalse("the last page has no cursor");

        var answer = messages[1].GetProperty("id").GetGuid();
        var (rated, rating) = await rig.SendAsync(HttpMethod.Post, $"apps/help/sessions/{session}/feedback", body: new { messageId = answer, rating = "up", comment = "Spot on" });
        rated.StatusCode.Should().Be(HttpStatusCode.Created, rating.ToString());
        (rating.GetProperty("rating").GetString(), rating.GetProperty("comment").GetString()).Should().Be(("up", "Spot on"));
        (await rig.SendAsync(HttpMethod.Get, $"apps/help/sessions/{session}/messages")).Body.GetProperty("items")[1].GetProperty("feedback").GetProperty("rating").GetString().Should().Be("up");

        var (changed, renamed) = await rig.SendAsync(HttpMethod.Patch, $"apps/help/sessions/{session}", body: new { title = "Order A-7", pinned = true });
        changed.StatusCode.Should().Be(HttpStatusCode.OK, renamed.ToString());
        (renamed.GetProperty("title").GetString(), renamed.GetProperty("pinned").GetBoolean()).Should().Be(("Order A-7", true));

        (await rig.SendAsync(HttpMethod.Post, $"apps/help/sessions/{session}:cancel")).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await rig.SendAsync(HttpMethod.Delete, $"apps/help/sessions/{session}")).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await rig.SendAsync(HttpMethod.Get, $"apps/help/sessions/{session}/messages")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_caller_that_accepts_json_is_answered_202_and_a_question_is_answered_in_the_same_session()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var app = await ChatAppAsync(rig, "asking", "support--triage");
        var first = rig.Request(HttpMethod.Post, "apps/asking/sessions/new/messages", body: new { text = "Where is my order?" });
        first.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        var accepted = await rig.Client.SendAsync(first, Ct);
        accepted.StatusCode.Should().Be(HttpStatusCode.Accepted, await accepted.Content.ReadAsStringAsync(Ct));
        var body = JsonElement.Parse(await accepted.Content.ReadAsStringAsync(Ct));
        var run = body.GetProperty("runId").GetString()!;
        var session = body.GetProperty("sessionId").GetGuid();
        body.GetProperty("events").GetString().Should().Be($"/api/v1/workspaces/acme/runs/{run}/events");
        await FollowAsync(rig, app, run, session);
        var (_, list) = await rig.SendAsync(HttpMethod.Get, "apps/asking/sessions");
        list.GetProperty("items")[0].GetProperty("state").GetString().Should().Be("waiting");

        var answer = rig.Request(HttpMethod.Post, $"apps/asking/sessions/{session}/messages", body: new { text = "A-1009" });
        var events = Events(await (await rig.Client.SendAsync(answer, Ct)).Content.ReadAsStringAsync(Ct));
        events[0].Type.Should().Be("input.received");
        events[0].Data.GetProperty("runId").GetString().Should().Be(run);
        events.Select(e => e.Type).Should().NotContain("run.started", "the answered run's earlier events are not sent again").And.EndWith("run.completed");
        await FollowAsync(rig, app, run, session);
        var (_, transcript) = await rig.SendAsync(HttpMethod.Get, $"apps/asking/sessions/{session}/messages");
        transcript.GetProperty("items").EnumerateArray().Select(m => m.GetProperty("role").GetString()).Should().Equal("user", "notice", "user", "assistant");
    }

    // T13.4: one conversation with an attachment in the app; its session.
    private static async Task<Guid> ConverseAsync(ServerRig rig, StudioApp app)
    {
        var upload = rig.Request(HttpMethod.Post, $"apps/{app.Slug}/attachments");
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes($"Order of {app.Slug}"));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        form.Add(file, "file", "order.txt");
        upload.Content = form;
        var uploaded = await rig.Client.SendAsync(upload, Ct);
        uploaded.StatusCode.Should().Be(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync(Ct));
        var blob = JsonElement.Parse(await uploaded.Content.ReadAsStringAsync(Ct)).GetProperty("blob").GetString()!;
        var turn = rig.Request(HttpMethod.Post, $"apps/{app.Slug}/sessions/new/messages", body: new { text = "Where is it?", attachments = new[] { new { blob, name = "order.txt" } } });
        turn.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        var events = Events(await (await rig.Client.SendAsync(turn, Ct)).Content.ReadAsStringAsync(Ct));
        var session = events[0].Data.GetProperty("sessionId").GetGuid();
        await FollowAsync(rig, app, events[0].Data.GetProperty("runId").GetString()!, session);
        return session;
    }

    private static async Task<object?> ScalarAsync(ServerRig rig, string sql, object id)
    {
        await using var connection = new Npgsql.NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", id);
        return await command.ExecuteScalarAsync(Ct);
    }

    private static async Task<long> CountAsync(ServerRig rig, string sql, object id) =>
        Convert.ToInt64(await ScalarAsync(rig, sql, id), System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task A_deleted_app_takes_its_sessions_messages_and_attachments_with_it_in_one_transaction_and_leaves_another_apps()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var help = await ChatAppAsync(rig, "help", "support--plain");
        var other = await ChatAppAsync(rig, "other", "support--plain");
        var session = await ConverseAsync(rig, help);
        var kept = await ConverseAsync(rig, other);
        var blob = (string)(await ScalarAsync(rig, "SELECT blob_hash FROM prism_studio.attachments WHERE app_id = @id", help.Id))!;
        var otherBlob = (string)(await ScalarAsync(rig, "SELECT blob_hash FROM prism_studio.attachments WHERE app_id = @id", other.Id))!;
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.messages WHERE session_id = @id", session)).Should().Be(2);
        (await CountAsync(rig, "SELECT reference_count FROM prism_studio.blobs WHERE hash = @id", blob)).Should().Be(1);

        (await rig.SendAsync(HttpMethod.Delete, "apps/help", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.sessions WHERE app_id = @id", help.Id)).Should().Be(0);
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.messages WHERE session_id = @id", session)).Should().Be(0, "the messages go with the app, not when the retention reaches them");
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.attachments WHERE app_id = @id", help.Id)).Should().Be(0);
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.blobs WHERE hash = @id", blob)).Should().Be(0, "the attachment released its blob, which no one else counts");

        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.messages WHERE session_id = @id", kept)).Should().Be(2, "another app's conversation stays");
        (await CountAsync(rig, "SELECT reference_count FROM prism_studio.blobs WHERE hash = @id", otherBlob)).Should().Be(1);
        (await rig.SendAsync(HttpMethod.Get, $"apps/other/sessions/{kept}/messages")).Response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Each_refusal_has_its_code()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        await ChatAppAsync(rig, "approving", "support--refunds");
        await ChatAppAsync(rig, "named", "support--plain", AppAccess.Named);

        var (status, problem) = await rig.SendAsync(HttpMethod.Post, "apps/approving/sessions/new/messages", body: new { text = "" });
        (status.StatusCode, problem.GetProperty("code").GetString()).Should().Be((HttpStatusCode.BadRequest, "studio.validation"));
        (status, problem) = await rig.SendAsync(HttpMethod.Post, "apps/plain/sessions/new/messages", body: new { text = "Hi" });
        (status.StatusCode, problem.GetProperty("code").GetString()).Should().Be((HttpStatusCode.NotFound, "studio.not_found"), "plain is an API app, not a chat");
        (status, problem) = await rig.SendAsync(HttpMethod.Post, "apps/named/sessions/new/messages", ServerRig.Viewer, new { text = "Hi" });
        (status.StatusCode, problem.GetProperty("code").GetString()).Should().Be((HttpStatusCode.Forbidden, "studio.auth.forbidden"));
        (status, problem) = await rig.SendAsync(HttpMethod.Post, "apps/approving/sessions/not-a-session/messages", body: new { text = "Hi" });
        status.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (status, problem) = await rig.SendAsync(HttpMethod.Post, "apps/approving/sessions/new/messages", body: new { text = "Hi", attachments = new[] { new { blob = "x", name = "x" } } });
        (status.StatusCode, problem.GetProperty("code").GetString()).Should().Be((HttpStatusCode.BadRequest, "studio.validation"));

        var start = rig.Request(HttpMethod.Post, "apps/approving/sessions/new/messages", body: new { text = "Refund A-7" });
        start.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        var session = JsonElement.Parse(await (await rig.Client.SendAsync(start, Ct)).Content.ReadAsStringAsync(Ct)).GetProperty("sessionId").GetGuid();
        (status, problem) = await rig.SendAsync(HttpMethod.Post, $"apps/approving/sessions/{session}/messages", body: new { text = "Well?" });
        (status.StatusCode, problem.GetProperty("code").GetString()).Should().Be((HttpStatusCode.Conflict, "studio.session.waiting"));
        (status, problem) = await rig.SendAsync(HttpMethod.Delete, $"apps/approving/sessions/{session}");
        (status.StatusCode, problem.GetProperty("code").GetString()).Should().Be((HttpStatusCode.Conflict, "studio.session.busy"));
        (status, problem) = await rig.SendAsync(HttpMethod.Get, $"apps/approving/sessions/{session}/messages", ServerRig.Admin);
        status.StatusCode.Should().Be(HttpStatusCode.NotFound, "a session is its person's alone, whatever the reader's role");
        (status, problem) = await rig.SendAsync(HttpMethod.Post, $"apps/approving/sessions/{session}/feedback", body: new { messageId = Guid.NewGuid(), rating = "up" });
        (status.StatusCode, problem.GetProperty("code").GetString()).Should().Be((HttpStatusCode.NotFound, "studio.not_found"));
        (status, problem) = await rig.SendAsync(HttpMethod.Patch, $"apps/approving/sessions/{session}", body: new { });
        status.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var upload = rig.Request(HttpMethod.Post, "apps/approving/attachments");
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent([1, 2, 3]);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/x-msdownload");
        form.Add(file, "file", "tool.exe");
        upload.Content = form;
        var refused = await rig.Client.SendAsync(upload, Ct);
        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        JsonElement.Parse(await refused.Content.ReadAsStringAsync(Ct)).GetProperty("code").GetString().Should().Be("studio.attachment.refused");
    }
}
