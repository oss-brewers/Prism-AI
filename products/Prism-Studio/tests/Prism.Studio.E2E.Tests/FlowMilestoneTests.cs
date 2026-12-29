using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Prism.Studio.TestSupport;

namespace Prism.Studio.E2E.Tests;

/// <summary>T7's exit (design 09, section 5.2), written at T9's phase end once apps are made through the API (T9.3): a flow with an HTTP call, a loop, an
/// agent, a switch and an approval is drawn and published through the API and started from an API app; its host is killed twice while it runs and once
/// while it waits for the approval, which is then decided in the inbox; the flow completes with each of its effects done once.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "E2E")]
public sealed class FlowMilestoneTests(PostgreSqlFixture postgres)
{
    private const string Approver = "user:0195f0a0-0000-7000-8000-0000000000aa";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpClient Client(HostProcess host)
    {
        var client = new HttpClient { BaseAddress = host.Address, Timeout = TimeSpan.FromSeconds(120) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", HandPublishedAgentTests.MemberKey);
        return client;
    }

    private static async Task<JsonElement> SendAsync(HttpClient client, HttpMethod method, string path, object? body, HttpStatusCode expected, HostProcess host)
    {
        using var request = new HttpRequestMessage(method, new Uri("/api/v1/workspaces/acme/" + path, UriKind.Relative));
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using var response = await client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(expected, $"{method} {path}: {text}\n{Tail(host)}");
        return text.Length > 0 && text[0] is '{' or '[' ? JsonElement.Parse(text) : default;
    }

    private static string Tail(HostProcess host) => host.Output[^Math.Min(host.Output.Length, 6000)..];

    // The flow: look the order up, count two rounds, wait, ask an agent, wait again, and when the agent says to cancel, ask a person and cancel it.
    private static object Flow(ScriptedModelServer model) => new
    {
        schemaVersion = "2.0",
        kind = "flow",
        settings = new { limits = new { maxSteps = 200, maxActiveTime = "00:30:00" } },
        variables = new { conversation = new object[] { new { key = "rounds", type = "number", @default = 0 } }, environment = Array.Empty<object>() },
        nodes = new object[]
        {
            new { id = "begin", type = "begin", config = new { mode = "task" } },
            new { id = "lookup", type = "http-request", config = new { method = "GET", url = new Uri(model.Address, "orders/A-1009").ToString(), responseType = "json" } },
            new
            {
                id = "rounds", type = "loop",
                config = new { maxCount = 2 },
                body = new
                {
                    nodes = new object[] { new { id = "count", type = "variable-assigner", config = new { assignments = new object[] { new { variable = "conv.rounds", operation = "add", value = 1 } } } } },
                    edges = Array.Empty<object>(),
                },
            },
            new { id = "settle", type = "delay", config = new { duration = "00:00:06" } },
            new { id = "triage", type = "agent", config = new { instructions = "Say whether the customer asks to cancel their order.", model = "default", prompt = "{{sys.query}}", history = false } },
            new { id = "pause", type = "delay", config = new { duration = "00:00:06" } },
            new
            {
                id = "route", type = "switch",
                config = new { cases = new object[] { new { name = "cancel", rule = new { all = new object[] { new { left = "{{triage.text}}", @operator = "contains", right = "cancel" } } } } } },
            },
            new { id = "ok", type = "approval", config = new { title = "Cancel order A-1009?", details = "{{lookup.body}}", assignees = new[] { Approver } } },
            new { id = "cancel", type = "http-request", config = new { method = "POST", url = new Uri(model.Address, "orders/A-1009/cancel").ToString(), responseType = "json" } },
            new { id = "done", type = "message", config = new { text = "Cancelled after {{conv.rounds}} rounds." } },
            new { id = "kept", type = "message", config = new { text = "Nothing to cancel." } },
            new { id = "refused", type = "message", config = new { text = "The cancellation was refused." } },
        },
        edges = new object[]
        {
            new { from = "begin", to = "lookup" }, new { from = "lookup", to = "rounds" }, new { from = "rounds", to = "settle" }, new { from = "settle", to = "triage" },
            new { from = "triage", to = "pause" }, new { from = "pause", to = "route" },
            new { from = "route", to = "ok", port = "cancel" }, new { from = "route", to = "kept", port = "else" },
            new { from = "ok", to = "cancel", port = "approved" }, new { from = "ok", to = "refused", port = "rejected" }, new { from = "cancel", to = "done" },
        },
        layout = new { },
    };

    [Fact]
    public async Task A_drawn_flow_started_from_an_app_survives_three_kills_and_does_each_effect_once()
    {
        var (owner, connection) = await postgres.CreateMigratedDatabaseAsync();
        await using var model = await ScriptedModelServer.StartAsync();
        await HandPublishedAgentTests.PublishAsync(owner, HandPublishedAgentTests.Plan(model), "first");
        var settings = HandPublishedAgentTests.Settings(connection, model, "all");

        string run;
        await using (var first = HostProcess.Start(settings))
        {
            (await first.WaitForAsync("/health/ready", TimeSpan.FromSeconds(90), Ct)).Should().Be(HttpStatusCode.OK, first.Output);
            await HandPublishedAgentTests.WaitForActiveAsync(first.Address);
            using var client = Client(first);

            // Drawn, validated and published through the API; an API app is made for it and set live.
            await SendAsync(client, HttpMethod.Post, "solutions", new { slug = "support", name = "Support" }, HttpStatusCode.Created, first);
            await SendAsync(client, HttpMethod.Post, "solutions/support/designs", new { slug = "claims", name = "Claims", kind = "flow" }, HttpStatusCode.Created, first);
            const string design = "solutions/support/designs/claims";
            var empty = await SendAsync(client, HttpMethod.Get, $"{design}/draft", null, HttpStatusCode.OK, first);
            var saved = await SendAsync(client, HttpMethod.Put, $"{design}/draft", new { baseHash = empty.GetProperty("documentHash").GetString(), document = Flow(model) }, HttpStatusCode.OK, first);
            var hash = saved.GetProperty("documentHash").GetString()!;
            var checklist = await SendAsync(client, HttpMethod.Post, $"{design}/draft:validate", new { baseHash = hash }, HttpStatusCode.OK, first);
            checklist.GetProperty("counts").GetProperty("error").GetInt32().Should().Be(0, checklist.ToString());
            var published = await SendAsync(client, HttpMethod.Post, $"{design}:publish", new { draftHash = hash, notes = "The exit flow." }, HttpStatusCode.Created, first);
            var version = published.GetProperty("version").GetProperty("number").GetInt32();
            await SendAsync(client, HttpMethod.Post, "apps", new { slug = "claims", name = "Claims", kind = "api", design = "support/claims" }, HttpStatusCode.Created, first);
            await SendAsync(client, HttpMethod.Put, "apps/claims/live", new { version, reason = "First release." }, HttpStatusCode.OK, first);

            model.Then(new ScriptedModelServer.Turn("The customer asks to cancel the order."));
            var started = await SendAsync(client, HttpMethod.Post, "apps/claims/runs", new { input = new { text = "Please cancel order A-1009." } }, HttpStatusCode.Accepted, first);
            run = started.GetProperty("run").GetProperty("id").GetString()!;

            // Killed while it runs: the lookup is done and the first delay has begun.
            (await UntilAsync(() => !model.Lookups.IsEmpty)).Should().BeTrue("the flow looks the order up first\n" + Tail(first));
            await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        }

        await using (var second = HostProcess.Start(settings))
        {
            (await second.WaitForAsync("/health/ready", TimeSpan.FromSeconds(90), Ct)).Should().Be(HttpStatusCode.OK, second.Output);

            // Killed while it runs again: the agent has been asked, and the second delay has begun.
            (await UntilAsync(() => !model.Requests.IsEmpty)).Should().BeTrue("the delay fires after the restart and the agent is asked\n" + Tail(second));
            await Task.Delay(TimeSpan.FromSeconds(2), Ct);
        }

        await using (var third = HostProcess.Start(settings))
        {
            (await third.WaitForAsync("/health/ready", TimeSpan.FromSeconds(90), Ct)).Should().Be(HttpStatusCode.OK, third.Output);
            using var client = Client(third);
            var waiting = await WaitForRunAsync(client, run, s => s is "waiting" or "completed" or "failed");
            waiting.GetProperty("status").GetString().Should().Be("waiting", waiting + Tail(third));
        }

        // Killed while it waits for the person; the approval is decided in the inbox of the next process.
        await using var fourth = HostProcess.Start(settings);
        (await fourth.WaitForAsync("/health/ready", TimeSpan.FromSeconds(90), Ct)).Should().Be(HttpStatusCode.OK, fourth.Output);
        using var member = Client(fourth);
        var (inbox, item) = await InboxItemAsync(member, run, fourth);
        item.GetProperty("kind").GetString().Should().Be("stepApproval", inbox.ToString());
        item.GetProperty("canDecide").GetBoolean().Should().BeTrue(inbox.ToString());
        await SendAsync(member, HttpMethod.Post, $"inbox/{item.GetProperty("id").GetString()}/decision", new { decision = "approve", comment = "As asked." }, HttpStatusCode.OK, fourth);

        var done = await WaitForRunAsync(member, run, s => s is "completed" or "failed");
        done.GetProperty("status").GetString().Should().Be("completed", done + Tail(fourth));
        model.Lookups.Should().ContainSingle("the lookup is done once across three kills");
        model.Cancelled.Should().Equal(["A-1009"], "the cancellation is done once");
        model.Requests.Should().ContainSingle("the agent answers once");
    }

    // The run may still wait for its agent's child run when the host comes back: the approval arrives in the inbox once it reaches the step.
    private static async Task<(JsonElement Inbox, JsonElement Item)> InboxItemAsync(HttpClient client, string run, HostProcess host)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(90);
        JsonElement inbox = default;
        while (DateTimeOffset.UtcNow < deadline)
        {
            inbox = await SendAsync(client, HttpMethod.Get, "inbox", null, HttpStatusCode.OK, host);
            var items = inbox.GetProperty("items").EnumerateArray().Where(i => i.GetProperty("runId").GetString() == run).ToList();
            if (items.Count > 0)
            {
                items.Should().ContainSingle(inbox.ToString());
                return (inbox, items[0]);
            }

            await Task.Delay(500, Ct);
        }

        throw new InvalidOperationException($"No inbox item for the run {run}: {inbox}\n{Tail(host)}");
    }

    private static async Task<bool> UntilAsync(Func<bool> condition)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
        while (!condition())
        {
            if (DateTimeOffset.UtcNow > deadline)
            {
                return false;
            }

            await Task.Delay(100, Ct);
        }

        return true;
    }

    private static async Task<JsonElement> WaitForRunAsync(HttpClient client, string run, Func<string, bool> done)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(90);
        JsonElement body = default;
        while (DateTimeOffset.UtcNow < deadline)
        {
            var response = await client.GetAsync(new Uri($"/api/v1/workspaces/acme/runs/{run}", UriKind.Relative), Ct);
            body = JsonElement.Parse(await response.Content.ReadAsStringAsync(Ct));
            if (response.IsSuccessStatusCode && done(body.GetProperty("status").GetString()!))
            {
                return body;
            }

            await Task.Delay(500, Ct);
        }

        return body;
    }
}
