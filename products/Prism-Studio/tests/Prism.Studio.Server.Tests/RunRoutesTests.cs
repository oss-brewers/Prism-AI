using System.Net;
using System.Text.Json;
using Prism.Studio.Apps.Streams;
using Prism.Studio.Planes;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>T3.5: each run route, each problem code, and <c>wait</c> (L09, sections 3 and 6).</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class RunRoutesTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Start(string text = "Where is my order?", string? wait = null, bool stream = false, Guid? session = null) =>
        new { input = new { text, fields = new { orderId = "A-1009" } }, wait, stream, session };

    private static void Problem(JsonElement body, HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status, body.ToString());
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        body.GetProperty("code").GetString().Should().Be(code);
        body.GetProperty("type").GetString().Should().EndWith(code);
        body.TryGetProperty("retryable", out _).Should().BeTrue();
    }

    [Fact]
    public async Task Wait_returns_a_finished_run_inline_and_202_otherwise()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (done, run) = await rig.SendAsync(HttpMethod.Post, "apps/plain/runs", body: Start(wait: "PT5S"));
        done.StatusCode.Should().Be(HttpStatusCode.OK, run.ToString());
        run.GetProperty("run").GetProperty("status").GetString().Should().Be("completed");
        run.GetProperty("output").GetProperty("text").GetString().Should().Be("It shipped.");
        run.GetProperty("run").GetProperty("app").GetProperty("slug").GetString().Should().Be("plain");
        run.GetProperty("run").GetProperty("startedBy").GetProperty("id").GetString().Should().Be("user:ana");
        run.GetProperty("events").GetString().Should().EndWith("/events");

        var (waiting, body) = await rig.SendAsync(HttpMethod.Post, "apps/triage/runs", body: Start(wait: "PT0.3S"));
        waiting.StatusCode.Should().Be(HttpStatusCode.Accepted);
        waiting.Headers.Location!.ToString().Should().StartWith("/api/v1/workspaces/acme/runs/run_");
        body.GetProperty("run").GetProperty("status").GetString().Should().Be("waiting");
        body.TryGetProperty("output", out _).Should().BeFalse("a missing value is left out");

        var (accepted, started) = await rig.SendAsync(HttpMethod.Post, "apps/plain/runs", body: Start());
        accepted.StatusCode.Should().Be(HttpStatusCode.Accepted);
        started.GetProperty("run").GetProperty("id").GetString().Should().StartWith("run_");
    }

    [Fact]
    public async Task A_run_is_read_with_what_it_waits_for_answered_once_and_its_events_resumed()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (_, started) = await rig.SendAsync(HttpMethod.Post, "apps/triage/runs", body: Start());
        var id = started.GetProperty("run").GetProperty("id").GetString()!;

        var (ok, run) = await rig.SendAsync(HttpMethod.Get, $"runs/{id}");
        ok.StatusCode.Should().Be(HttpStatusCode.OK);
        var waiting = run.GetProperty("waitingFor")[0];
        waiting.GetProperty("kind").GetString().Should().Be("question");
        waiting.GetProperty("id").GetString().Should().StartWith("ag:");
        var request = waiting.GetProperty("requestId").GetString()!;

        (await rig.SendAsync(HttpMethod.Get, $"runs/{id}", ServerRig.Viewer)).Response.StatusCode.Should().Be(HttpStatusCode.NotFound, "a viewer sees only the runs they started");
        var (noValues, invalid) = await rig.SendAsync(HttpMethod.Post, $"runs/{id}/inputs/{Uri.EscapeDataString(request)}", body: new { });
        Problem(invalid, noValues, HttpStatusCode.BadRequest, "studio.validation");
        var (answered, after) = await rig.SendAsync(HttpMethod.Post, $"runs/{id}/inputs/{Uri.EscapeDataString(request)}", body: new { values = "A-1009" });
        answered.StatusCode.Should().Be(HttpStatusCode.OK, after.ToString());
        after.GetProperty("status").GetString().Should().Be("completed");
        var (again, twice) = await rig.SendAsync(HttpMethod.Post, $"runs/{id}/inputs/{Uri.EscapeDataString(request)}", body: new { values = "A-1009" });
        Problem(twice, again, HttpStatusCode.Conflict, "studio.inbox.already_decided");

        var events = await rig.Client.SendAsync(rig.Request(HttpMethod.Get, $"runs/{id}/events"), HttpCompletionOption.ResponseHeadersRead, Ct);
        events.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
        var text = await events.Content.ReadAsStringAsync(Ct);
        text.Should().Contain("event: run.started").And.Contain("event: input.requested").And.Contain("event: run.completed");
        var firstId = text.Split('\n').First(l => l.StartsWith("id: ", StringComparison.Ordinal))[4..];

        var resumed = rig.Request(HttpMethod.Get, $"runs/{id}/events");
        resumed.Headers.Add("Last-Event-ID", firstId);
        var rest = await (await rig.Client.SendAsync(resumed, Ct)).Content.ReadAsStringAsync(Ct);
        rest.Should().NotContain("event: run.started").And.Contain("event: run.completed");
        (await (await rig.Client.SendAsync(rig.Request(HttpMethod.Get, $"runs/{id}/events?lastEventId={firstId}"), Ct)).Content.ReadAsStringAsync(Ct))
            .Should().NotContain("event: run.started");
    }

    [Fact]
    public async Task A_start_can_answer_with_its_stream_and_a_key_repeats_nothing()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var streamed = await rig.Client.SendAsync(rig.Request(HttpMethod.Post, "apps/plain/runs", body: Start(stream: true)), Ct);
        streamed.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
        (await streamed.Content.ReadAsStringAsync(Ct)).Should().Contain("event: run.started").And.Contain("It shipped.").And.Contain("event: run.completed");

        var first = rig.Request(HttpMethod.Post, "apps/keyed/runs", ServerRig.Key, Start());
        first.Headers.Add("Idempotency-Key", "order-1009");
        var second = rig.Request(HttpMethod.Post, "apps/keyed/runs", ServerRig.Key, Start());
        second.Headers.Add("Idempotency-Key", "order-1009");
        var a = JsonElement.Parse(await (await rig.Client.SendAsync(first, Ct)).Content.ReadAsStringAsync(Ct));
        var b = JsonElement.Parse(await (await rig.Client.SendAsync(second, Ct)).Content.ReadAsStringAsync(Ct));
        b.GetProperty("run").GetProperty("id").GetString().Should().Be(a.GetProperty("run").GetProperty("id").GetString());
        a.GetProperty("run").GetProperty("startedBy").GetProperty("kind").GetString().Should().Be("app");

        var tooLong = rig.Request(HttpMethod.Post, "apps/keyed/runs", ServerRig.Key, Start());
        tooLong.Headers.Add("Idempotency-Key", new string('k', 201));
        (await rig.Client.SendAsync(tooLong, Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var id = a.GetProperty("run").GetProperty("id").GetString()!;
        (await rig.SendAsync(HttpMethod.Get, $"runs/{id}", ServerRig.Key)).Response.StatusCode.Should().Be(HttpStatusCode.OK, "a key reads the runs of the apps it may use");
        (await rig.SendAsync(HttpMethod.Get, $"runs/{id}", ServerRig.Viewer)).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await rig.SendAsync(HttpMethod.Get, $"runs/{id}", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.OK, "an app's access says who may use it, not who may read its runs");
    }

    [Fact]
    public async Task Cancel_suspend_and_resume_need_their_permissions()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var id = (await rig.SendAsync(HttpMethod.Post, "apps/triage/runs", body: Start())).Body.GetProperty("run").GetProperty("id").GetString()!;
        var (refused, problem) = await rig.SendAsync(HttpMethod.Post, $"runs/{id}/suspend", body: new { reason = "lunch" });
        Problem(problem, refused, HttpStatusCode.Forbidden, "studio.auth.forbidden");
        problem.GetProperty("details").GetProperty("permission").GetString().Should().Be("runs.suspend");
        (await rig.SendAsync(HttpMethod.Post, $"runs/{id}/suspend", ServerRig.Admin, new { reason = "lunch" })).Body.GetProperty("status").GetString().Should().Be("suspended");
        (await rig.SendAsync(HttpMethod.Post, $"runs/{id}/resume", ServerRig.Admin, new { })).Body.GetProperty("status").GetString().Should().Be("running");
        (await rig.SendAsync(HttpMethod.Post, $"runs/{id}/cancel", body: new { reason = "changed my mind" })).Body.GetProperty("status").GetString().Should().Be("cancelled");

        var mine = (await rig.SendAsync(HttpMethod.Post, "apps/triage/runs", ServerRig.Viewer, Start())).Body.GetProperty("run").GetProperty("id").GetString()!;
        var (stopped, own) = await rig.SendAsync(HttpMethod.Post, $"runs/{mine}/cancel", ServerRig.Viewer, new { });
        stopped.StatusCode.Should().Be(HttpStatusCode.OK, own.ToString());
        own.GetProperty("status").GetString().Should().Be("cancelled", "the starter may stop their own run");
    }

    [Fact]
    public async Task Each_problem_has_its_code_and_a_components_code_passes_through()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (r, b) = await rig.SendAsync(HttpMethod.Post, "apps/plain/runs", key: null, body: Start());
        Problem(b, r, HttpStatusCode.Unauthorized, "studio.auth.required");
        (r, b) = await rig.SendAsync(HttpMethod.Post, "apps/plain/runs", key: "not-a-key-of-this-deployment", body: Start());
        Problem(b, r, HttpStatusCode.Unauthorized, "studio.auth.required");
        (r, b) = await rig.SendAsync(HttpMethod.Post, "apps/plain/runs", key: ServerRig.OtherKey, body: Start());
        Problem(b, r, HttpStatusCode.NotFound, "studio.not_found");
        (r, b) = await rig.SendAsync(HttpMethod.Post, "apps/nothing/runs", body: Start());
        Problem(b, r, HttpStatusCode.NotFound, "studio.not_found");
        (r, b) = await rig.SendAsync(HttpMethod.Get, "runs/run_unknown");
        Problem(b, r, HttpStatusCode.NotFound, "studio.not_found");
        (r, b) = await rig.SendAsync(HttpMethod.Get, "runs/" + new string('r', 129));
        Problem(b, r, HttpStatusCode.NotFound, "studio.not_found");
        (r, b) = await rig.SendAsync(HttpMethod.Post, "apps/plain/runs", key: ServerRig.Key, body: Start());
        Problem(b, r, HttpStatusCode.Forbidden, "studio.auth.forbidden");
        (r, b) = await rig.SendAsync(HttpMethod.Post, "apps/plain/runs", body: new { input = new { text = "" } });
        Problem(b, r, HttpStatusCode.BadRequest, "studio.validation");
        b.GetProperty("errors")[0].GetProperty("field").GetString().Should().Be("input.text");
        (r, b) = await rig.SendAsync(HttpMethod.Post, "apps/plain/runs", body: new { input = new { text = "x", fields = 3 } });
        Problem(b, r, HttpStatusCode.BadRequest, "studio.validation");
        foreach (var wait in new[] { "soon", "PT3M", "-PT1S" })
        {
            (r, b) = await rig.SendAsync(HttpMethod.Post, "apps/plain/runs", body: Start(wait: wait));
            Problem(b, r, HttpStatusCode.BadRequest, "studio.validation");
        }

        var busy = (await rig.SendAsync(HttpMethod.Post, "apps/triage/runs", body: Start())).Body.GetProperty("run").GetProperty("sessionId").GetGuid();
        (r, b) = await rig.SendAsync(HttpMethod.Post, "apps/triage/runs", body: Start(session: busy));
        Problem(b, r, HttpStatusCode.Conflict, "studio.session.busy");

        rig.Agents.Failure = new PlaneException(StudioErrors.Create(StudioErrors.PlaneUnavailable, "Prism-Agents does not answer.") with { Retryable = true });
        (r, b) = await rig.SendAsync(HttpMethod.Post, "apps/plain/runs", body: Start());
        Problem(b, r, HttpStatusCode.ServiceUnavailable, "studio.plane.unavailable");
        b.GetProperty("retryable").GetBoolean().Should().BeTrue();
        rig.Agents.Failure = new PlaneException(new Error("quota.exceeded", "The workspace's quota is spent.", ErrorKind.Limit) { Details = new Dictionary<string, string> { ["retryAfter"] = "30" } });
        (r, b) = await rig.SendAsync(HttpMethod.Get, "runs/" + (await rig.LinkedRunAsync()));
        Problem(b, r, HttpStatusCode.TooManyRequests, "quota.exceeded");
        r.Headers.RetryAfter!.Delta.Should().Be(TimeSpan.FromSeconds(30));
        rig.Agents.Failure = new InvalidOperationException("secret detail");
        (r, b) = await rig.SendAsync(HttpMethod.Get, "runs/" + (await rig.LinkedRunAsync()));
        Problem(b, r, HttpStatusCode.InternalServerError, "studio.internal");
        b.ToString().Should().NotContain("secret detail");
        rig.Agents.Failure = null;

        await rig.WorkspaceAsync("suspended");
        (r, b) = await rig.SendAsync(HttpMethod.Post, "apps/plain/runs", body: Start());
        Problem(b, r, HttpStatusCode.Conflict, "studio.workspace.not_active");
    }

    [Fact]
    public async Task A_user_over_the_stream_limit_is_refused()
    {
        await using var rig = await ServerRig.CreateAsync(postgres, new StreamLimits(perUser: 0));
        var (r, b) = await rig.SendAsync(HttpMethod.Post, "apps/plain/runs", body: Start(stream: true));
        Problem(b, r, HttpStatusCode.TooManyRequests, "studio.rate_limited");
    }

    [Fact]
    public async Task The_inbox_is_reached_over_http()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var id = (await rig.SendAsync(HttpMethod.Post, "apps/refunds/runs", body: Start())).Body.GetProperty("run").GetProperty("id").GetString()!;
        var (listed, page) = await rig.SendAsync(HttpMethod.Get, "inbox", ServerRig.Finance);
        listed.StatusCode.Should().Be(HttpStatusCode.OK, page.ToString());
        var item = page.GetProperty("items")[0];
        item.GetProperty("canDecide").GetBoolean().Should().BeTrue();
        var inbox = item.GetProperty("id").GetString()!;
        var (r, b) = await rig.SendAsync(HttpMethod.Post, $"inbox/{inbox}/decision", ServerRig.Builder, new { decision = "approve" });
        Problem(b, r, HttpStatusCode.Forbidden, "studio.inbox.not_assigned");
        (await rig.SendAsync(HttpMethod.Post, $"inbox/{inbox}/decision", ServerRig.Finance, new { decision = "approve", comment = "Fine." })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (r, b) = await rig.SendAsync(HttpMethod.Post, $"inbox/{inbox}/decision", ServerRig.Finance, new { decision = "approve" });
        Problem(b, r, HttpStatusCode.Conflict, "studio.inbox.already_decided");
        (await rig.SendAsync(HttpMethod.Get, $"runs/{id}")).Body.GetProperty("status").GetString().Should().Be("completed");
        (r, b) = await rig.SendAsync(HttpMethod.Get, "inbox", ServerRig.Key);
        Problem(b, r, HttpStatusCode.Forbidden, "studio.auth.forbidden");
        (r, b) = await rig.SendAsync(HttpMethod.Post, "inbox/ag:x/answer", ServerRig.Finance, new { values = 1 });
        Problem(b, r, HttpStatusCode.NotFound, "studio.not_found");
    }
}
