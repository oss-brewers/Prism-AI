using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Gateway.Testing;
using static Prism.Agents.Server.Tests.ServerRig;

namespace Prism.Agents.Server.Tests;

/// <summary>WP-8.4, <c>ServerEndpointsTests</c> (design 11, section 9; DX-4): each route's success shape; each error as problem details with its
/// code, whether a retry can succeed and the trace identifier; the event stream as server-sent events, resumable from a sequence; a start with an
/// idempotency key; the limits; the health routes; and the OpenAPI document, which matches the committed one.</summary>
[Trait("Category", "Component")]
public sealed class ServerEndpointsTests
{
    // New responses for each test: the framework marks a tool call it has handled, so a response is never shared.
    private static ScriptedResponse[] Refund => [ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded.")];

    private static ScriptedResponse[] Question => [ScriptedSteps.ToolCall("ask_user", new { question = "Which order do you mean?" }, "q1"), ScriptedSteps.Answer("Thanks.")];

    [Fact]
    public async Task A_start_answers_202_with_the_runs_location_and_the_run_its_result_and_a_list_are_read()
    {
        await using var rig = await StartAsync();
        using var client = rig.Client(permissions: All);

        using var started = await client.PostAsJsonAsync($"{Prefix}/agents/support/runs", new { input = "Where is my order 42?", metadata = new { channel = "web" } }, Ct);
        var body = await started.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var run = RunId.Parse(body.GetProperty("run").GetString()!);
        await rig.WaitForAsync(run, RunStatus.Completed);

        started.StatusCode.Should().Be(HttpStatusCode.Accepted);
        started.Headers.Location!.ToString().Should().Be($"{Prefix}/runs/{run}");
        body.GetProperty("session").GetString().Should().NotBeNullOrEmpty();
        var record = await client.GetFromJsonAsync<JsonElement>($"{Prefix}/runs/{run}", Ct);
        record.GetProperty("id").GetString().Should().Be(run.Value);
        record.GetProperty("agentName").GetString().Should().Be("support");
        var result = await client.GetFromJsonAsync<JsonElement>($"{Prefix}/runs/{run}/result", Ct);
        result.GetProperty("status").GetString().Should().Be("completed");
        result.GetRawText().Should().Contain("Your order shipped on Monday.");
        var page = await client.GetFromJsonAsync<JsonElement>($"{Prefix}/runs?agent=support&status=completed&limit=10", Ct);
        page.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("id").GetString()).Should().Contain(run.Value);
    }

    [Fact]
    public async Task A_start_with_an_idempotency_key_returns_the_first_run_when_it_is_retried()
    {
        await using var rig = await StartAsync();
        using var client = rig.Client(permissions: All);

        async Task<string> StartOnceAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{Prefix}/agents/support/runs") { Content = JsonContent.Create(new { input = "Where is my order 42?" }) };
            request.Headers.Add("Idempotency-Key", "order-42-question");
            using var response = await client.SendAsync(request, Ct);
            response.StatusCode.Should().Be(HttpStatusCode.Accepted);
            return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("run").GetString()!;
        }

        var first = await StartOnceAsync();
        var retried = await StartOnceAsync();

        retried.Should().Be(first);
        (await rig.Services.GetRequiredService<IRunStore>().ListAsync(Acme, new RunQuery(), Ct)).Items.Should().ContainSingle();
    }

    [Fact]
    public async Task A_start_that_accepts_an_event_stream_is_answered_with_the_runs_events()
    {
        await using var rig = await StartAsync();
        using var client = rig.Client(permissions: All);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Prefix}/agents/support/runs") { Content = JsonContent.Create(new { input = "Where is my order 42?" }) };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct);
        var frames = await FramesAsync(response, until: "run.completed");

        response.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
        response.Headers.Location.Should().NotBeNull();
        frames.Select(f => f.Event).Should().StartWith("run.started").And.EndWith("run.completed");
        frames.Where(f => f.Id is not null).Select(f => long.Parse(f.Id!)).Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
        JsonElement.Parse(frames.Last().Data).GetProperty("type").GetString().Should().Be("run.completed");
    }

    [Fact]
    public async Task The_event_stream_resumes_after_the_sequence_of_Last_Event_ID()
    {
        await using var rig = await StartAsync();
        using var client = rig.Client(permissions: All);
        var run = await rig.StartRunAsync(client: client);
        await rig.WaitForAsync(run, RunStatus.Completed);

        var all = await EventsAsync(client, run);
        var middle = all.Where(f => f.Id is not null).ElementAt(1).Id!;
        var resumed = await EventsAsync(client, run, lastEventId: middle);
        var byQuery = await EventsAsync(client, run, query: $"?after={middle}");

        all.Should().HaveCountGreaterThan(2);
        resumed.Select(f => f.Id).Should().Equal(all.SkipWhile(f => f.Id != middle).Skip(1).Select(f => f.Id), "the stream goes on after the event the client had");
        byQuery.Select(f => f.Id).Should().Equal(resumed.Select(f => f.Id));
    }

    [Fact]
    public async Task An_open_stream_writes_a_comment_line_at_the_keep_alive_interval_and_a_client_that_leaves_does_not_cancel_the_run()
    {
        await using var rig = await StartAsync(Refund);
        using var client = rig.Client(permissions: All);
        var run = await rig.StartRunAsync(client: client);
        await rig.WaitForAsync(run, RunStatus.WaitingForApproval);

        using (var response = await client.GetAsync($"{Prefix}/runs/{run}/events", HttpCompletionOption.ResponseHeadersRead, Ct))
        {
            await using var stream = await response.Content.ReadAsStreamAsync(Ct);
            using var reader = new StreamReader(stream);
            await ReadUntilAsync(reader, "event: approval.requested");
            rig.Time.Advance(TimeSpan.FromSeconds(15));
            (await ReadUntilAsync(reader, ": keep-alive")).Should().Be(": keep-alive");
        }

        (await rig.WaitForAsync(run, RunStatus.WaitingForApproval)).Status.Should().Be(RunStatus.WaitingForApproval, "a client that disconnects detaches");
    }

    [Fact]
    public async Task An_approval_is_read_in_full_an_edit_is_proposed_and_the_decision_runs_the_call()
    {
        await using var rig = await StartAsync(Refund);
        var run = await rig.StartRunAsync();
        var request = (await rig.WaitForAsync(run, RunStatus.WaitingForApproval)).Pending.Single().RequestId;
        using var lead = rig.Client("user:lead", permissions: [Permissions.ApprovalsDecide, Permissions.RunsReadContent, Permissions.RunsRead]);

        var spec = await lead.GetFromJsonAsync<JsonElement>($"{Prefix}/runs/{run}/approvals/{Uri.EscapeDataString(request)}", Ct);
        using var proposed = await lead.PutAsJsonAsync($"{Prefix}/runs/{run}/approvals/{Uri.EscapeDataString(request)}", new { number = "43" }, Ct);
        using var decided = await lead.PostAsJsonAsync($"{Prefix}/runs/{run}/approvals/{Uri.EscapeDataString(request)}", new { decision = "approve", reason = "Checked." }, Ct);
        await rig.WaitForAsync(run, RunStatus.Completed);

        spec.GetProperty("tool").GetString().Should().Be("refund_order");
        spec.GetRawText().Should().Contain("42", "the approver with runs.read_content reads the arguments");
        proposed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await proposed.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("argumentsSha256").GetString().Should().HaveLength(64);
        decided.StatusCode.Should().Be(HttpStatusCode.NoContent);
        rig.Refund.Calls.Should().ContainSingle().Which.Arguments["number"]!.ToString().Should().Be("42");
    }

    [Fact]
    public async Task A_rejection_with_a_reason_is_decided_and_a_second_decision_is_a_conflict()
    {
        await using var rig = await StartAsync(Refund);
        var run = await rig.StartRunAsync();
        var request = Uri.EscapeDataString((await rig.WaitForAsync(run, RunStatus.WaitingForApproval)).Pending.Single().RequestId);
        using var lead = rig.Client("user:lead", permissions: [Permissions.ApprovalsDecide]);

        using var rejected = await lead.PostAsJsonAsync($"{Prefix}/runs/{run}/approvals/{request}", new { decision = "reject", reason = "Not for this customer." }, Ct);
        await rig.WaitForAsync(run, RunStatus.Completed);
        using var again = await lead.PostAsJsonAsync($"{Prefix}/runs/{run}/approvals/{request}", new { decision = "approve" }, Ct);
        using var invalid = await lead.PostAsJsonAsync($"{Prefix}/runs/{run}/approvals/{request}", new { decision = "maybe" }, Ct);

        rejected.StatusCode.Should().Be(HttpStatusCode.NoContent);
        rig.Refund.Calls.Should().BeEmpty();
        await ShouldBeProblemAsync(again, HttpStatusCode.Conflict, AgentErrorCodes.RunAlreadyEnded);
        await ShouldBeProblemAsync(invalid, HttpStatusCode.BadRequest, AgentErrorCodes.RequestInvalid);
    }

    [Fact]
    public async Task A_question_is_answered_and_the_run_goes_on()
    {
        await using var rig = await StartAsync(Question);
        var run = await rig.StartRunAsync();
        var request = Uri.EscapeDataString((await rig.WaitForAsync(run, RunStatus.WaitingForInput)).Pending.Single().RequestId);
        using var client = rig.Client("user:bea", permissions: [Permissions.RunsAnswer]);

        using var missing = await client.PostAsJsonAsync($"{Prefix}/runs/{run}/inputs/{request}", new { reply = "42" }, Ct);
        using var answered = await client.PostAsJsonAsync($"{Prefix}/runs/{run}/inputs/{request}", new { answer = "Order 42." }, Ct);

        await ShouldBeProblemAsync(missing, HttpStatusCode.BadRequest, AgentErrorCodes.RequestInvalid);
        answered.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await rig.WaitForAsync(run, RunStatus.Completed)).Status.Should().Be(RunStatus.Completed);
    }

    [Fact]
    public async Task A_run_is_suspended_resumed_and_cancelled_and_a_control_of_a_run_that_ended_is_a_conflict()
    {
        await using var rig = await StartAsync(Refund);
        using var client = rig.Client(permissions: All);
        var run = await rig.StartRunAsync(client: client);
        await rig.WaitForAsync(run, RunStatus.WaitingForApproval);

        using var suspended = await client.PostAsJsonAsync($"{Prefix}/runs/{run}/suspend", new { reason = "Maintenance." }, Ct);
        using var resumed = await client.PostAsync($"{Prefix}/runs/{run}/resume", null, Ct);
        using var cancelled = await client.PostAsJsonAsync($"{Prefix}/runs/{run}/cancel", new { reason = "The customer withdrew." }, Ct);
        await rig.WaitForAsync(run, RunStatus.Cancelled);
        using var again = await client.PostAsync($"{Prefix}/runs/{run}/cancel", null, Ct);

        suspended.StatusCode.Should().Be(HttpStatusCode.Accepted, await suspended.Content.ReadAsStringAsync(Ct));
        resumed.StatusCode.Should().Be(HttpStatusCode.Accepted, await resumed.Content.ReadAsStringAsync(Ct));
        cancelled.StatusCode.Should().Be(HttpStatusCode.Accepted);
        await ShouldBeProblemAsync(again, HttpStatusCode.Conflict, AgentErrorCodes.RunAlreadyEnded);
    }

    [Fact]
    public async Task A_file_of_the_run_is_streamed_with_its_media_type_and_a_file_it_does_not_have_is_not_found()
    {
        await using var rig = await StartAsync();
        var run = await rig.CreateRunAsync(Acme);
        var other = await rig.CreateRunAsync(Acme);
        var files = rig.Services.GetRequiredService<IFileStore>();
        var report = await files.WriteAsync(Acme, new NewFile { Name = "report.csv", MediaType = "text/csv", Run = run.Id, CreatedAt = rig.Time.GetUtcNow() },
            new MemoryStream(Encoding.UTF8.GetBytes("order,status\n42,shipped\n")), Ct);
        var theirs = await files.WriteAsync(Acme, new NewFile { Name = "other.csv", MediaType = "text/csv", Run = other.Id, CreatedAt = rig.Time.GetUtcNow() },
            new MemoryStream(Encoding.UTF8.GetBytes("x")), Ct);
        using var client = rig.Client(permissions: [Permissions.RunsReadContent]);

        using var file = await client.GetAsync($"{Prefix}/runs/{run.Id}/files/{report.Id}", Ct);
        using var notTheRuns = await client.GetAsync($"{Prefix}/runs/{run.Id}/files/{theirs.Id}", Ct);

        file.StatusCode.Should().Be(HttpStatusCode.OK);
        file.Content.Headers.ContentType!.MediaType.Should().Be("text/csv");
        file.Content.Headers.ContentDisposition!.FileNameStar.Should().Be("report.csv");
        (await file.Content.ReadAsStringAsync(Ct)).Should().Be("order,status\n42,shipped\n");
        await ShouldBeProblemAsync(notTheRuns, HttpStatusCode.NotFound, AgentErrorCodes.FileNotFound);
    }

    [Fact]
    public async Task The_tenants_settings_and_quotas_are_read_and_written_over_the_version_read()
    {
        await using var rig = await StartAsync();
        using var client = rig.Client(permissions: All);

        var read = await client.GetFromJsonAsync<JsonElement>($"{Prefix}/tenant/settings", Ct);
        var version = read.GetProperty("version").GetInt32();
        using var written = await client.PutAsJsonAsync($"{Prefix}/tenant/settings", new { version, settings = new { } }, Ct);
        using var stale = await client.PutAsJsonAsync($"{Prefix}/tenant/settings", new { version, settings = new { } }, Ct);
        using var policy = await client.PutAsJsonAsync($"{Prefix}/tenant/approval-policy", new { rules = Array.Empty<object>() }, Ct);
        using var quotas = await client.PutAsJsonAsync($"{Prefix}/tenant/quotas", new { items = new[] { new { kind = "concurrentRuns", limit = 5 } } }, Ct);
        var limits = await client.GetFromJsonAsync<JsonElement>($"{Prefix}/tenant/quotas", Ct);

        written.StatusCode.Should().Be(HttpStatusCode.OK, await written.Content.ReadAsStringAsync(Ct));
        (await written.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("version").GetInt32().Should().Be(version + 1);
        await ShouldBeProblemAsync(stale, HttpStatusCode.PreconditionFailed, AgentErrorCodes.SettingsVersionConflict);
        policy.StatusCode.Should().Be(HttpStatusCode.OK, await policy.Content.ReadAsStringAsync(Ct));
        quotas.StatusCode.Should().Be(HttpStatusCode.NoContent, await quotas.Content.ReadAsStringAsync(Ct));
        limits.GetProperty("items").EnumerateArray().Should().ContainSingle(l => l.GetProperty("limit").GetInt64() == 5);
    }

    [Fact]
    public async Task A_run_and_a_users_data_are_deleted_and_an_operator_manages_tenants_across_the_deployment()
    {
        await using var rig = await StartAsync();
        using var client = rig.Client(permissions: [.. All, "runs.read_all_tenants@$system", "tenants.manage@newco", "tenants.export@globex"]);
        var started = await rig.StartRunAsync(client: client);
        await rig.WaitForAsync(started, RunStatus.Completed);
        var run = (await rig.Services.GetRequiredService<IRunStore>().GetAsync(Acme, started, Ct))!;

        using var deleted = await client.DeleteAsync($"{Prefix}/runs/{run.Id}", Ct);
        using var user = await client.DeleteAsync($"{Prefix}/users/user:bea/data", Ct);
        using var memory = await client.DeleteAsync($"{Prefix}/users/user:bea/memory", Ct);
        using var session = await client.DeleteAsync($"{Prefix}/sessions/{run.Session}", Ct);
        using var created = await client.PostAsJsonAsync($"{Prefix}/admin/tenants/newco", new { displayName = "New Co" }, Ct);
        using var suspended = await client.PostAsJsonAsync($"{Prefix}/admin/tenants/newco/suspend", new { reason = "Unpaid." }, Ct);
        using var resumed = await client.PostAsync($"{Prefix}/admin/tenants/newco/resume", null, Ct);
        using var deletion = await client.PostAsync($"{Prefix}/admin/tenants/newco/deletion", null, Ct);
        var operation = (await deletion.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("operation").GetString();
        var progress = await client.GetFromJsonAsync<JsonElement>($"{Prefix}/admin/tenants/newco/operations/{operation}", Ct);
        using var withdrawn = await client.DeleteAsync($"{Prefix}/admin/tenants/newco/deletion", Ct);
        var tenants = await client.GetFromJsonAsync<JsonElement>($"{Prefix}/admin/tenants", Ct);
        var runs = await client.GetFromJsonAsync<JsonElement>($"{Prefix}/admin/runs?tenant=globex", Ct);
        using var export = await client.GetAsync($"{Prefix}/admin/tenants/globex/export", Ct);

        deleted.StatusCode.Should().Be(HttpStatusCode.NoContent, await deleted.Content.ReadAsStringAsync(Ct));
        (user.StatusCode, memory.StatusCode, session.StatusCode).Should().Be((HttpStatusCode.Accepted, HttpStatusCode.Accepted, HttpStatusCode.Accepted));
        created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync(Ct));
        (suspended.StatusCode, resumed.StatusCode, deletion.StatusCode, withdrawn.StatusCode).Should()
            .Be((HttpStatusCode.Accepted, HttpStatusCode.Accepted, HttpStatusCode.Accepted, HttpStatusCode.NoContent));
        progress.GetProperty("id").GetString().Should().Be(operation);
        tenants.GetProperty("items").EnumerateArray().Select(t => t.GetProperty("id").GetString()).Should().Contain(["acme", "globex", "newco"]);
        runs.GetProperty("items").EnumerateArray().Should().BeEmpty();
        export.StatusCode.Should().Be(HttpStatusCode.OK, await export.Content.ReadAsStringAsync(Ct));
        export.Content.Headers.ContentType!.MediaType.Should().Be("application/zip");
    }

    [Fact]
    public async Task The_approval_queue_needs_a_run_host_that_keeps_one()
    {
        await using var rig = await StartAsync();

        using var refused = await rig.Client(permissions: [Permissions.RunsRead]).GetAsync($"{Prefix}/approvals", Ct);
        using var unsupported = await rig.Client(permissions: [Permissions.ApprovalsDecide]).GetAsync($"{Prefix}/approvals", Ct);

        await ShouldBeProblemAsync(refused, HttpStatusCode.Forbidden, AgentErrorCodes.AuthForbidden);
        await ShouldBeProblemAsync(unsupported, HttpStatusCode.NotImplemented, AgentErrorCodes.HostNotSupported);
    }

    [Fact]
    public async Task Each_error_is_problem_details_with_its_code_whether_a_retry_can_succeed_and_the_trace_identifier()
    {
        await using var rig = await StartAsync(server: o => o.MaxRequestBodyBytes = 64);
        using var client = rig.Client(permissions: All);

        using var unknownAgent = await client.PostAsJsonAsync($"{Prefix}/agents/nobody/runs", new { input = "Hi." }, Ct);
        using var noInput = await client.PostAsJsonAsync($"{Prefix}/agents/support/runs", new { text = "Hi." }, Ct);
        using var notJson = await client.PostAsync($"{Prefix}/agents/support/runs", new StringContent("{not json", Encoding.UTF8, "application/json"), Ct);
        using var tooLarge = await client.PostAsJsonAsync($"{Prefix}/agents/support/runs", new { input = new string('x', 200) }, Ct);
        using var unknownRun = await client.GetAsync($"{Prefix}/runs/{RunId.New(TimeProvider.System)}", Ct);
        using var badRun = await client.GetAsync($"{Prefix}/runs/not.a.run", Ct);
        using var badLimit = await client.GetAsync($"{Prefix}/runs?limit=1000", Ct);
        using var forbidden = await rig.Client(permissions: [Permissions.RunsRead]).PostAsJsonAsync($"{Prefix}/agents/support/runs", new { input = "Hi." }, Ct);
        using var noResult = await client.GetAsync($"{Prefix}/runs/{(await rig.CreateRunAsync(Acme)).Id}/result", Ct);

        var problem = await ShouldBeProblemAsync(unknownAgent, HttpStatusCode.NotFound, AgentErrorCodes.AgentUnknown);
        problem.GetProperty("retryable").GetBoolean().Should().BeFalse();
        problem.GetProperty("traceId").GetString().Should().NotBeNullOrEmpty();
        await ShouldBeProblemAsync(noInput, HttpStatusCode.BadRequest, AgentErrorCodes.RequestInvalid);
        await ShouldBeProblemAsync(notJson, HttpStatusCode.BadRequest, AgentErrorCodes.RequestInvalid);
        await ShouldBeProblemAsync(tooLarge, HttpStatusCode.RequestEntityTooLarge, AgentErrorCodes.RequestTooLarge);
        await ShouldBeProblemAsync(unknownRun, HttpStatusCode.NotFound, AgentErrorCodes.RunNotFound);
        await ShouldBeProblemAsync(badRun, HttpStatusCode.BadRequest, AgentErrorCodes.RequestInvalid);
        await ShouldBeProblemAsync(badLimit, HttpStatusCode.BadRequest, AgentErrorCodes.RequestInvalid);
        (await ShouldBeProblemAsync(forbidden, HttpStatusCode.Forbidden, AgentErrorCodes.AuthForbidden)).GetProperty("detail").GetString().Should().Contain(Permissions.RunsStart);
        await ShouldBeProblemAsync(noResult, HttpStatusCode.Conflict, AgentErrorCodes.RunNotEnded);
    }

    [Fact]
    public async Task A_caller_holds_no_more_streams_than_the_limit_and_one_more_may_be_retried()
    {
        await using var rig = await StartAsync(Refund, server: o => o.MaxStreamsPerCaller = 1);
        using var client = rig.Client(permissions: All);
        var run = await rig.StartRunAsync(client: client);
        await rig.WaitForAsync(run, RunStatus.WaitingForApproval);

        using var first = await client.GetAsync($"{Prefix}/runs/{run}/events", HttpCompletionOption.ResponseHeadersRead, Ct);
        using var second = await client.GetAsync($"{Prefix}/runs/{run}/events", HttpCompletionOption.ResponseHeadersRead, Ct);
        using var otherCaller = await rig.Client("user:bea", permissions: All).GetAsync($"{Prefix}/runs/{run}/events", HttpCompletionOption.ResponseHeadersRead, Ct);

        first.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ShouldBeProblemAsync(second, HttpStatusCode.TooManyRequests, AgentErrorCodes.RequestStreamLimit)).GetProperty("retryable").GetBoolean().Should().BeTrue();
        second.Headers.RetryAfter.Should().NotBeNull();
        otherCaller.StatusCode.Should().Be(HttpStatusCode.OK, "the limit is per caller");
    }

    [Fact]
    public async Task The_health_routes_answer_every_caller_with_the_live_and_ready_checks()
    {
        await using var rig = await StartAsync(requireAuthorization: true);
        using var anonymous = rig.App.GetTestClient();

        using var live = await anonymous.GetAsync(PrismAgentsEndpoints.LivePath, Ct);
        using var ready = await anonymous.GetAsync(PrismAgentsEndpoints.ReadyPath, Ct);
        using var runs = await anonymous.GetAsync($"{Prefix}/runs", Ct);

        live.StatusCode.Should().Be(HttpStatusCode.OK);
        (await live.Content.ReadAsStringAsync(Ct)).Should().Be("Healthy");
        ready.StatusCode.Should().Be(HttpStatusCode.OK);
        runs.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the host's own authorisation applies to the routes it chained it on");
    }

    [Fact]
    public async Task The_routes_are_not_mapped_on_an_application_with_no_authentication_outside_development()
    {
        var production = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        production.WebHost.UseTestServer();
        production.Services.AddPrismAgents();
        await using var app = production.Build();
        var development = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        development.WebHost.UseTestServer();
        development.Services.AddPrismAgents();
        await using var dev = development.Build();

        var map = () => app.MapPrismAgents("/agents-api");
        var mapWorkflow = () => app.MapPrismAgentsWorkflowApi("/workflow-api");
        var limits = () => dev.MapPrismAgents("/x", o => o.MaxStreamsPerCaller = 0);

        map.Should().Throw<InvalidOperationException>().WithMessage("*no authentication*");
        mapWorkflow.Should().Throw<InvalidOperationException>();
        dev.MapPrismAgents("/agents-api").Should().NotBeNull("development may run without a scheme");
        limits.Should().Throw<ArgumentOutOfRangeException>().WithParameterName(nameof(PrismAgentsServerOptions.MaxStreamsPerCaller));
    }

    [Fact]
    public async Task The_openapi_document_matches_the_committed_one()
    {
        await using var rig = await StartAsync(services: s => s.AddOpenApi(o =>
        {
            o.OpenApiVersion = Microsoft.OpenApi.OpenApiSpecVersion.OpenApi3_1;
            o.AddDocumentTransformer((document, _, _) =>
            {
                document.Info.Title = "Prism-Agents";
                document.Info.Version = "1.0";
                document.Info.Description = "The routes of Prism.Agents.Server (design 11, section 9), mapped under /agents-api.";
                return Task.CompletedTask;
            });
        }), map: app => app.MapOpenApi());
        var document = JsonNode.Parse(await rig.App.GetTestClient().GetStringAsync("/openapi/v1.json", Ct))!.AsObject();
        document.Remove("servers");
        var actual = document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }).ReplaceLineEndings("\n") + "\n";

        document["paths"]!.AsObject().Select(p => p.Key).Should().Contain([$"{Prefix}/agents/{{agent}}/runs", $"{Prefix}/runs/{{runId}}/events", $"{Prefix}/admin/tenants"]);
        var path = Committed();
        if (Environment.GetEnvironmentVariable("PRISM_UPDATE_SNAPSHOTS") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, actual, Ct);
        }

        File.Exists(path).Should().BeTrue("the document is committed; run once with PRISM_UPDATE_SNAPSHOTS=1 to write it");
        actual.Should().Be((await File.ReadAllTextAsync(path, Ct)).ReplaceLineEndings("\n"), "a change to a route changes the published document; review it and update the snapshot");
    }

    internal static async Task<JsonElement> ShouldBeProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(status, text);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json", text);
        var problem = JsonElement.Parse(text);
        problem.GetProperty("code").GetString().Should().Be(code, text);
        problem.GetProperty("status").GetInt32().Should().Be((int)status);
        problem.TryGetProperty("retryable", out _).Should().BeTrue();
        problem.TryGetProperty("traceId", out _).Should().BeTrue();
        return problem;
    }

    internal static async Task<List<Frame>> EventsAsync(HttpClient client, RunId run, string? lastEventId = null, string query = "")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{Prefix}/runs/{run}/events{query}");
        if (lastEventId is not null)
        {
            request.Headers.Add("Last-Event-ID", lastEventId);
        }

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await FramesAsync(response, until: null);
    }

    private static async Task<List<Frame>> FramesAsync(HttpResponseMessage response, string? until)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var reader = new StreamReader(stream);
        var frames = new List<Frame>();
        string? id = null, name = null, data = null;
        while (await reader.ReadLineAsync(timeout.Token) is { } line)
        {
            if (line.Length == 0)
            {
                if (name is not null)
                {
                    frames.Add(new Frame(id, name, data ?? string.Empty));
                    if (name == until)
                    {
                        break;
                    }
                }

                (id, name, data) = (null, null, null);
            }
            else if (line.StartsWith("id: ", StringComparison.Ordinal))
            {
                id = line[4..];
            }
            else if (line.StartsWith("event: ", StringComparison.Ordinal))
            {
                name = line[7..];
            }
            else if (line.StartsWith("data: ", StringComparison.Ordinal))
            {
                data = line[6..];
            }
        }

        return frames;
    }

    private static async Task<string> ReadUntilAsync(StreamReader reader, string expected)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (await reader.ReadLineAsync(timeout.Token) is { } line)
        {
            if (line == expected)
            {
                return line;
            }
        }

        throw new EndOfStreamException($"The stream ended before '{expected}'.");
    }

    private static string Committed([CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "docs", "reference", "server-openapi.json"));

    internal sealed record Frame(string? Id, string Event, string Data);
}
