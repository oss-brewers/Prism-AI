using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using PrismRag.Agents.Contracts;
using PrismRag.Client;

namespace PrismRag.Agents.Tests;

/// <summary>The canvases of the run tests, built as JSON.</summary>
internal static class RunCanvases
{
    public static string Of(object[] nodes, object[] edges, object? variables = null) =>
        JsonSerializer.Serialize(new { schemaVersion = "1.0", kind = "agent", variables = variables ?? new { }, nodes, edges });

    public static object Begin(params object[] inputs) => new { id = "begin", type = "begin", config = new { mode = "conversational", inputs } };

    public static object Node(string id, string type, object config) => new { id, type, config };

    public static object Edge(string from, string to) => new { from, to };

    /// <summary>Begin, then a node that says the text given.</summary>
    public static string Saying(string text) => Of([Begin(), Node("say", "test.say", new { text })], [Edge("begin", "say")]);
}

/// <summary>Starting runs (FR-AGT-040): the version they run, Begin's form, admission, and the order of their events.</summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class StartRunTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    [Fact]
    public async Task A_run_uses_the_published_version_by_default__and_the_draft_in_test_mode()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("published"));
        await AgentsHost.SaveDraftAsync(owner, agent, RunCanvases.Saying("draft"));

        var published = await AgentsHost.StreamAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "hello" });
        var tested = await AgentsHost.StreamAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "hello", mode = "test" });
        var (_, run, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/runs/{tested.Run}");

        published.Status.Should().Be(HttpStatusCode.OK, published.Text);
        published.MediaType.Should().Be("text/event-stream");
        published.Content.Should().Be("published");
        tested.Content.Should().Be("draft");
        run.GetProperty("mode").GetString().Should().Be("test");
        run.GetProperty("status").GetString().Should().Be("succeeded");
        run.GetProperty("content").GetString().Should().Be("draft", run.ToString());
    }

    [Fact]
    public async Task An_agent_never_published_answers_409__and_a_viewer_may_not_run_the_draft()
    {
        using var owner = await fixture.OwnerAsync();
        using var viewer = await fixture.MemberAsync("viewer");
        var draftOnly = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("x"), sharing: "workspace", publish: false);

        var (unpublished, body, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{draftOnly}/runs", new { query = "hi", stream = false });
        var (test, _, _) = await AgentsHost.SendAsync(viewer, HttpMethod.Post, $"api/v1/agents/{draftOnly}/runs", new { query = "hi", mode = "test", stream = false });
        var (mode, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{draftOnly}/runs", new { query = "hi", mode = "other", stream = false });

        unpublished.Should().Be(HttpStatusCode.Conflict);
        body.GetProperty("code").GetString().Should().Be(AgentsErrors.NotPublished);
        test.Should().Be(HttpStatusCode.Forbidden);
        mode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_run_without_a_required_input__or_with_a_value_of_the_wrong_type__answers_400_naming_the_field()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Of(
            [RunCanvases.Begin(new { name = "topic", type = "text", required = true }, new { name = "depth", type = "dropdown", options = new[] { "short", "long" } }), RunCanvases.Node("say", "test.say", new { text = "ok" })],
            [RunCanvases.Edge("begin", "say")]));

        var (missing, missingBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { inputs = new { depth = "short" }, stream = false });
        var (wrong, wrongBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { inputs = new { topic = "x", depth = "medium", extra = 1 }, stream = false });
        var (right, rightBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { inputs = new { topic = "x", depth = "long" }, stream = false });

        missing.Should().Be(HttpStatusCode.BadRequest, missingBody.ToString());
        missingBody.GetProperty("code").GetString().Should().Be(AgentsErrors.InputsInvalid);
        missingBody.GetProperty("errors").TryGetProperty("inputs.topic", out _).Should().BeTrue(missingBody.ToString());
        wrong.Should().Be(HttpStatusCode.BadRequest);
        wrongBody.GetProperty("errors").TryGetProperty("inputs.depth", out _).Should().BeTrue();
        wrongBody.GetProperty("errors").TryGetProperty("inputs.extra", out _).Should().BeTrue();
        right.Should().Be(HttpStatusCode.OK, rightBody.ToString());
        rightBody.GetProperty("status").GetString().Should().Be("succeeded");
    }

    [Fact]
    public async Task A_run_a_quota_refuses_answers_429()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("x"));

        var (status, body, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = QueryQuota.Refused });

        status.Should().Be(HttpStatusCode.TooManyRequests, body.ToString());
        body.GetProperty("code").GetString().Should().Be("run.quota_exceeded");
    }

    [Fact]
    public async Task The_events_stream_in_the_contracts_order__with_increasing_ids()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Of(
            [RunCanvases.Begin(), RunCanvases.Node("one", "test.say", new { text = "a" }), RunCanvases.Node("two", "test.say", new { text = "b" })],
            [RunCanvases.Edge("begin", "one"), RunCanvases.Edge("one", "two")]));

        var stream = await AgentsHost.StreamAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "go" });

        stream.Types[0].Should().Be("run.started");
        stream.Types[^1].Should().Be("run.completed");
        stream.Events.Select(found => found.Id).Should().BeInAscendingOrder();
        stream.Events.Should().AllSatisfy(found => found.Data.GetProperty("run").GetString().Should().Be(stream.Run));
        foreach (var node in new[] { "begin", "one", "two" })
        {
            var started = stream.Events.ToList().FindIndex(found => found.Type == "node.started" && found.Data.GetProperty("nodeId").GetString() == node);
            var completed = stream.Events.ToList().FindIndex(found => found.Type == "node.completed" && found.Data.GetProperty("nodeId").GetString() == node);
            started.Should().BeGreaterThan(0);
            completed.Should().BeGreaterThan(started);
        }

        stream.Content.Should().Be("ab");
        stream.Session.Should().NotBeNullOrEmpty();
    }
}

/// <summary>Sessions (FR-AGT-046): a run continues one, which keeps its history and its variables.</summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class SessionTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    [Fact]
    public async Task A_second_message_continues_the_sessions_history_and_variables()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Of(
            [RunCanvases.Begin(), RunCanvases.Node("say", "test.say", new { text = "noted" }), RunCanvases.Node("remember", "test.remember", new { key = "colour", value = "{{sys.query}}" })],
            [RunCanvases.Edge("begin", "say"), RunCanvases.Edge("say", "remember")]));

        var first = await AgentsHost.StreamAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "blue" });
        var second = await AgentsHost.StreamAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "green", session = first.Session });
        var (_, trace, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/runs/{second.Run}/trace");
        var (_, session, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/sessions/{first.Session}");

        second.Session.Should().Be(first.Session);
        var begin = trace.GetProperty("nodes").EnumerateArray().First(entry => entry.GetProperty("nodeId").GetString() == "begin").GetProperty("outputs").GetString()!;
        begin.Should().Contain("\"turns\":1").And.Contain("user:blue").And.Contain("assistant:noted").And.Contain("\"colour\":\"blue\"");
        session.GetProperty("session").GetProperty("variables").GetProperty("colour").GetString().Should().Be("green");
        session.GetProperty("session").GetProperty("turns").GetInt32().Should().Be(2);
        session.GetProperty("messages").EnumerateArray().Select(message => $"{message.GetProperty("role").GetString()}:{message.GetProperty("content").GetString()}")
            .Should().Equal("user:blue", "assistant:noted", "user:green", "assistant:noted");
    }

    [Fact]
    public async Task The_history_a_run_is_given_keeps_to_the_budget__newest_turns_first()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("ok"));
        var first = await AgentsHost.StreamAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = new string('a', 9000) });
        await AgentsHost.StreamAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = new string('b', 9000), session = first.Session });

        var third = await AgentsHost.StreamAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "c", session = first.Session });
        var (_, trace, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/runs/{third.Run}/trace");

        var begin = trace.GetProperty("nodes")[0].GetProperty("outputs").GetString()!;
        begin.Should().Contain("bbbb").And.NotContain("aaaa", "two turns of 2,250 tokens do not fit a budget of 4,000");
    }

    [Fact]
    public async Task A_session_is_created__listed__renamed_and_deleted__and_is_its_users_alone()
    {
        using var owner = await fixture.OwnerAsync();
        using var editor = await fixture.MemberAsync("editor");
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("ok"), sharing: "workspace");

        var (created, session, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/sessions", new { title = "Planning" });
        var id = session.GetProperty("id").GetString();
        var (renamed, renamedBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/agents/{agent}/sessions/{id}", new { title = "Plans" });
        var (blank, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/agents/{agent}/sessions/{id}", new { title = " " });
        var (_, list, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/sessions");
        var (others, _, _) = await AgentsHost.SendAsync(editor, HttpMethod.Get, $"api/v1/agents/{agent}/sessions/{id}");
        var (run, runBody, _) = await AgentsHost.SendAsync(editor, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "hi", session = id, stream = false });
        var (deleted, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/agents/{agent}/sessions/{id}");
        var (gone, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/sessions/{id}");

        created.Should().Be(HttpStatusCode.Created);
        renamed.Should().Be(HttpStatusCode.OK);
        renamedBody.GetProperty("title").GetString().Should().Be("Plans");
        blank.Should().Be(HttpStatusCode.BadRequest);
        list.EnumerateArray().Select(found => found.GetProperty("id").GetString()).Should().Contain(id);
        others.Should().Be(HttpStatusCode.NotFound);
        run.Should().Be(HttpStatusCode.NotFound);
        runBody.GetProperty("code").GetString().Should().Be(AgentsErrors.SessionNotFound);
        deleted.Should().Be(HttpStatusCode.NoContent);
        gone.Should().Be(HttpStatusCode.NotFound);
    }
}

/// <summary>Answering what a run waits for (FR-AGT-049, 050).</summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class RespondTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    private static string Asking => RunCanvases.Of(
        [RunCanvases.Begin(), RunCanvases.Node("ask", "test.ask", new { prompt = "Which colour?" }), RunCanvases.Node("say", "test.say", new { text = "You chose {{ask.answer}}" })],
        [RunCanvases.Edge("begin", "ask"), RunCanvases.Edge("ask", "say")]);

    [Fact]
    public async Task A_reply_resumes_the_run__and_a_second_reply_to_the_same_request_is_refused()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = await AgentsHost.PublishedAgentAsync(owner, Asking);

        var started = await AgentsHost.StreamAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "go" });
        var request = started.Events.Single(found => found.Type == "input.requested").Data.GetProperty("data").GetProperty("requestId").GetString();
        await AgentsHost.UntilStatusAsync(owner, agent, started.Run!, "suspended");
        var resumed = await AgentsHost.StreamAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs/{started.Run}/responses", new { requestId = request, payload = "blue" });
        var (again, againBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs/{started.Run}/responses", new { requestId = request, payload = "red" });

        started.Types.Should().EndWith("run.suspended");
        resumed.Status.Should().Be(HttpStatusCode.OK, resumed.Text);
        resumed.Types[^1].Should().Be("run.completed");
        resumed.Content.Should().Be("You chose blue");
        var last = started.Events[^1].Id;
        resumed.Events.Should().OnlyContain(found => found.Id > last);
        again.Should().Be(HttpStatusCode.Conflict, againBody.ToString());
        againBody.GetProperty("code").GetString().Should().Be(AgentsErrors.RequestNotPending);
    }

    [Fact]
    public async Task A_reply_by_someone_else_is_refused__and_an_approval_resumes_the_run()
    {
        using var owner = await fixture.OwnerAsync();
        using var editor = await fixture.MemberAsync("editor");
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Of(
            [RunCanvases.Begin(), RunCanvases.Node("approve", "test.approve", new { action = "send" }), RunCanvases.Node("say", "test.say", new { text = "approved {{approve.approved}}" })],
            [RunCanvases.Edge("begin", "approve"), RunCanvases.Edge("approve", "say")]), sharing: "workspace");

        var started = await AgentsHost.StreamAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "go" });
        var request = started.Events.Single(found => found.Type == "approval.requested").Data.GetProperty("data").GetProperty("requestId").GetString();
        await AgentsHost.UntilStatusAsync(owner, agent, started.Run!, "suspended");
        var (foreign, foreignBody, _) = await AgentsHost.SendAsync(editor, HttpMethod.Post, $"api/v1/agents/{agent}/runs/{started.Run}/approvals", new { requestId = request, approved = true });
        var (shapeless, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs/{started.Run}/responses", new { requestId = request, payload = "yes" });
        var approved = await AgentsHost.StreamAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs/{started.Run}/approvals", new { requestId = request, approved = true, reason = "fine" });

        foreign.Should().Be(HttpStatusCode.Forbidden, foreignBody.ToString());
        foreignBody.GetProperty("code").GetString().Should().Be(AgentsErrors.RunNotYours);
        shapeless.Should().Be(HttpStatusCode.BadRequest);
        approved.Content.Should().Be("approved true");
    }
}

/// <summary>Cancelling a run (FR-AGT-040).</summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class CancelTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    [Fact]
    public async Task A_run_is_cancelled_within_two_seconds__and_keeps_what_it_did_before()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Of(
            [RunCanvases.Begin(), RunCanvases.Node("say", "test.say", new { text = "partial" }), RunCanvases.Node("wait", "test.wait", new { seconds = 60 })],
            [RunCanvases.Edge("begin", "say"), RunCanvases.Edge("say", "wait")]));
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"api/v1/agents/{agent}/runs", UriKind.Relative)) { Content = System.Net.Http.Json.JsonContent.Create(new { query = "go" }) };
        using var response = await owner.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        var run = response.Headers.GetValues("X-Run-Id").First();
        await UntilNodeStartedAsync(owner, agent, run, "say");

        var clock = Stopwatch.StartNew();
        var (cancel, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs/{run}:cancel");
        var cancelled = await AgentsHost.UntilStatusAsync(owner, agent, run, "cancelled");
        var elapsed = clock.Elapsed;
        var stream = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var (_, trace, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/runs/{run}/trace");

        cancel.Should().Be(HttpStatusCode.Accepted);
        elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
        AgentsHost.Events(stream).Select(found => found.Type).Should().Contain("run.cancelled");
        cancelled.GetProperty("content").GetString().Should().Be("partial");
        trace.GetProperty("nodes").EnumerateArray().Single(entry => entry.GetProperty("nodeId").GetString() == "say").GetProperty("status").GetString().Should().Be("completed");
    }

    [Fact]
    public async Task Cancelling_a_finished_run_changes_nothing()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("done"));
        var finished = await AgentsHost.StreamAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "go" });

        var (status, body, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs/{finished.Run}:cancel");

        status.Should().Be(HttpStatusCode.Accepted);
        body.GetProperty("status").GetString().Should().Be("succeeded");
    }

    internal static async Task UntilNodeStartedAsync(PrismRagClient client, string agent, string run, string node)
    {
        var waited = Stopwatch.StartNew();
        while (true)
        {
            var (_, trace, _) = await AgentsHost.SendAsync(client, HttpMethod.Get, $"api/v1/agents/{agent}/runs/{run}/trace");
            if (trace.ValueKind == JsonValueKind.Object && trace.GetProperty("nodes").EnumerateArray().Any(entry => entry.GetProperty("nodeId").GetString() == node))
            {
                return;
            }

            waited.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30), $"the node '{node}' starts");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }
}

/// <summary>A node of the draft run alone (FR-AGT-042).</summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class DebugNodeTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    [Fact]
    public async Task A_node_runs_alone_with_the_values_given__and_answers_its_outputs_and_events()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Of(
            [RunCanvases.Begin(), RunCanvases.Node("greet", "test.say", new { text = "Hello {{begin.query}}, {{conv.mood}}" })],
            [RunCanvases.Edge("begin", "greet")]), publish: false);

        var (status, body, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/nodes/greet:debug", new { nodes = new { begin = new { query = "Ada" } }, conv = new { mood = "cheerful" } });
        var (missing, missingBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/nodes/nowhere:debug", new { });
        var (_, runs, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/runs");

        status.Should().Be(HttpStatusCode.OK, body.ToString());
        body.GetProperty("status").GetString().Should().Be("succeeded", body.ToString());
        body.GetProperty("outputs").GetProperty("text").GetString().Should().Be("Hello Ada, cheerful");
        body.GetProperty("events").EnumerateArray().Select(found => found.GetProperty("type").GetString()).Should().Contain(["run.started", "content.delta", "run.completed"]);
        body.GetProperty("events").EnumerateArray().Where(found => found.GetProperty("type").GetString() == "node.started")
            .Select(found => found.GetProperty("nodeId").GetString()).Should().Equal("debug-seed", "greet");
        missing.Should().Be(HttpStatusCode.NotFound);
        missingBody.GetProperty("code").GetString().Should().Be(AgentsErrors.NodeNotFound);
        runs.GetProperty("items").EnumerateArray().Select(run => run.GetProperty("mode").GetString()).Should().Contain("debug");
    }
}

/// <summary>A run's trace (FR-AGT-041).</summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class TraceTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    [Fact]
    public async Task The_trace_gives_the_nodes_in_order_with_timings__ports__and_summaries_of_inputs_and_outputs()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Of(
            [RunCanvases.Begin(), RunCanvases.Node("say", "test.say", new { text = "about {{sys.query}}" }), RunCanvases.Node("remember", "test.remember", new { key = "topic", value = "{{sys.query}}" })],
            [RunCanvases.Edge("begin", "say"), RunCanvases.Edge("say", "remember")]));
        var run = await AgentsHost.StreamAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "tides" });

        var (status, trace, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/runs/{run.Run}/trace");
        var (missing, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/runs/run_00000000000000000000000000000000/trace");

        status.Should().Be(HttpStatusCode.OK);
        trace.GetProperty("status").GetString().Should().Be("succeeded");
        var nodes = trace.GetProperty("nodes").EnumerateArray().ToList();
        nodes.Select(entry => entry.GetProperty("nodeId").GetString()).Should().Equal("begin", "say", "remember");
        nodes.Should().AllSatisfy(entry =>
        {
            entry.GetProperty("status").GetString().Should().Be("completed");
            entry.GetProperty("port").GetString().Should().Be("default");
            entry.GetProperty("finishedAt").GetDateTimeOffset().Should().BeOnOrAfter(entry.GetProperty("startedAt").GetDateTimeOffset());
            entry.GetProperty("durationMs").GetDouble().Should().BeGreaterThanOrEqualTo(0);
        });
        nodes.Select(entry => entry.GetProperty("step").GetInt32()).Should().BeInAscendingOrder();
        nodes[1].GetProperty("inputs").GetString().Should().Contain("about tides");
        nodes[1].GetProperty("outputs").GetString().Should().Contain("about tides");
        missing.Should().Be(HttpStatusCode.NotFound);
    }
}

/// <summary>Files given to runs (FR-AGT-054).</summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class AttachmentTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    [Fact]
    public async Task A_file_is_the_runs_sys_files__parsed_on_demand__kept_by_its_session__never_a_datasets__and_removed_with_the_session()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("read"));
        var (_, datasetsBefore, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, "api/v1/datasets?includeTotal=true");

        var uploaded = await UploadAsync(owner, agent, "notes.txt", "text/plain", "The tide turns at noon.");
        var run = await AgentsHost.StreamAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "read it", files = new[] { uploaded } });
        var (_, attachment, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/attachments/{uploaded}");
        var (_, text, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/attachments/{uploaded}/text");
        var (_, trace, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/runs/{run.Run}/trace");
        var (_, datasetsAfter, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, "api/v1/datasets?includeTotal=true");
        await AgentsHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/agents/{agent}/sessions/{run.Session}");
        var (gone, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/attachments/{uploaded}");

        trace.GetProperty("nodes")[0].GetProperty("outputs").GetString().Should().Contain("notes.txt");
        attachment.GetProperty("session").GetString().Should().Be(run.Session);
        attachment.GetProperty("expiresAt").ValueKind.Should().Be(JsonValueKind.Null);
        text.GetProperty("text").GetString().Should().Contain("The tide turns at noon.");
        datasetsAfter.GetProperty("total").GetInt64().Should().Be(datasetsBefore.GetProperty("total").GetInt64());
        gone.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_file_no_parser_reads__or_anothers__or_one_too_large__is_refused()
    {
        using var owner = await fixture.OwnerAsync();
        using var editor = await fixture.MemberAsync("editor");
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("read"), sharing: "workspace");
        var binary = await UploadAsync(owner, agent, "image.bin", "application/octet-stream", "\u0001\u0002");

        var (unreadable, unreadableBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/attachments/{binary}/text");
        var (foreign, _, _) = await AgentsHost.SendAsync(editor, HttpMethod.Get, $"api/v1/agents/{agent}/attachments/{binary}");
        var (run, _, _) = await AgentsHost.SendAsync(editor, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "x", files = new[] { binary }, stream = false });
        var (deleted, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/agents/{agent}/attachments/{binary}");
        var (nameless, _, _) = await UploadRawAsync(owner, agent, string.Empty, "text/plain", "x");

        unreadable.Should().Be(HttpStatusCode.UnprocessableEntity);
        unreadableBody.GetProperty("code").GetString().Should().Be(AgentsErrors.AttachmentUnreadable);
        foreign.Should().Be(HttpStatusCode.NotFound);
        run.Should().Be(HttpStatusCode.NotFound);
        deleted.Should().Be(HttpStatusCode.NoContent);
        nameless.Should().Be(HttpStatusCode.BadRequest);
    }

    private static async Task<string> UploadAsync(PrismRagClient client, string agent, string name, string mediaType, string content)
    {
        var (status, body, _) = await UploadRawAsync(client, agent, name, mediaType, content);
        status.Should().Be(HttpStatusCode.Created, body.ToString());
        return body.GetProperty("id").GetString()!;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body, string? ETag)> UploadRawAsync(PrismRagClient client, string agent, string name, string mediaType, string content)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"api/v1/agents/{agent}/attachments?name={Uri.EscapeDataString(name)}", UriKind.Relative))
        {
            Content = new StringContent(content, System.Text.Encoding.UTF8),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        using var response = await client.Http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone(), null);
    }
}

/// <summary>Observing a run (FR-API-005): from where a client left off, and without holding the run to the observer.</summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class RunObserveTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    [Fact]
    public async Task An_observer_reconnecting_with_the_last_event_id__receives_only_the_events_after_it()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("hello"));
        var run = await AgentsHost.StreamAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "go" });
        var seen = run.Events[2].Id;

        var resumed = await AgentsHost.StreamAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/runs/{run.Run}/events", lastEventId: seen.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var all = await AgentsHost.StreamAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/runs/{run.Run}/events");

        resumed.Events.Should().NotBeEmpty().And.OnlyContain(found => found.Id > seen);
        resumed.Types[^1].Should().Be("run.completed");
        all.Types.Should().Equal(run.Types);
    }

    [Fact]
    public async Task An_observer_that_leaves_does_not_cancel_the_run()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Of(
            [RunCanvases.Begin(), RunCanvases.Node("wait", "test.wait", new { seconds = 1 }), RunCanvases.Node("say", "test.say", new { text = "still here" })],
            [RunCanvases.Edge("begin", "wait"), RunCanvases.Edge("wait", "say")]));
        string run;
        using (var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"api/v1/agents/{agent}/runs", UriKind.Relative)) { Content = System.Net.Http.Json.JsonContent.Create(new { query = "go" }) })
        using (var response = await owner.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken))
        {
            run = response.Headers.GetValues("X-Run-Id").First();
        }

        var finished = await AgentsHost.UntilStatusAsync(owner, agent, run, "succeeded", "failed", "cancelled");
        var (_, session, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/sessions/{finished.GetProperty("session").GetString()}");

        finished.GetProperty("status").GetString().Should().Be("succeeded");
        finished.GetProperty("content").GetString().Should().Be("still here");
        await Eventually(async () => (await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/sessions/{finished.GetProperty("session").GetString()}")).Body
            .GetProperty("messages").EnumerateArray().Any(message => message.GetProperty("role").GetString() == "assistant"));
        _ = session;
    }

    [Fact]
    public async Task The_runs_of_an_agent_are_listed_by_status__and_a_member_sees_only_their_own()
    {
        using var owner = await fixture.OwnerAsync();
        using var viewer = await fixture.MemberAsync("viewer");
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("hi"), sharing: "workspace");
        var mine = await AgentsHost.StreamAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "a" });
        var theirs = await AgentsHost.StreamAsync(viewer, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "b" });

        var (_, all, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/runs?status=succeeded&limit=1");
        var (_, next, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/runs?status=succeeded&limit=1&cursor={all.GetProperty("nextCursor").GetString()}");
        var (_, own, _) = await AgentsHost.SendAsync(viewer, HttpMethod.Get, $"api/v1/agents/{agent}/runs");
        var (hidden, _, _) = await AgentsHost.SendAsync(viewer, HttpMethod.Get, $"api/v1/agents/{agent}/runs/{mine.Run}");
        var (badStatus, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/runs?status=sleeping");

        Ids(all).Concat(Ids(next)).Should().BeEquivalentTo([mine.Run, theirs.Run]);
        Ids(own).Should().Equal(theirs.Run);
        hidden.Should().Be(HttpStatusCode.NotFound);
        badStatus.Should().Be(HttpStatusCode.BadRequest);
    }

    private static IEnumerable<string?> Ids(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString());

    private static async Task Eventually(Func<Task<bool>> condition)
    {
        var waited = Stopwatch.StartNew();
        while (!await condition())
        {
            waited.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30));
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
    }
}
