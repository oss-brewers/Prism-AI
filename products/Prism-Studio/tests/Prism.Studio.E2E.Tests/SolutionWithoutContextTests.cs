using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Prism.Studio.TestSupport;

namespace Prism.Studio.E2E.Tests;

/// <summary>T9's exit, milestone "A solution without a context layer" (design 09, section 5.2; the owner's decision S2): on a deployment where
/// Prism-RAG is not installed, an agent and a flow with a team are drawn, released together and used in two chat apps; the flow's approval is
/// decided in the inbox, and the flow completes. Nothing of Prism-RAG is in the host's folder, and the deployment offers no context plane.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "E2E")]
public sealed class SolutionWithoutContextTests(PostgreSqlFixture postgres)
{
    private const string Approver = "user:0195f0a0-0000-7000-8000-0000000000aa";
    private const string Support = "solutions/support";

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
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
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

    private static object Agent(string instructions) => new
    {
        schemaVersion = "2.0",
        kind = "agent",
        nodes = new object[] { new { id = "agent", type = "agent", config = new { instructions, model = "default" } } },
        edges = Array.Empty<object>(),
        layout = new { },
    };

    private static object Team() => new
    {
        schemaVersion = "2.0",
        kind = "team",
        settings = new { pattern = "sequential" },
        variables = new { conversation = Array.Empty<object>(), environment = Array.Empty<object>() },
        nodes = new object[]
        {
            new { id = "draft", type = "member", name = "Drafter", config = new { design = "drafter" } },
            new { id = "review", type = "member", name = "Reviewer", config = new { design = "reviewer" } },
        },
        edges = new object[] { new { from = "draft", to = "review" } },
        layout = new { },
    };

    // A conversational flow: the team writes a reply, a person approves it, and the flow says it was sent.
    private static object Flow() => new
    {
        schemaVersion = "2.0",
        kind = "flow",
        settings = new { limits = new { maxSteps = 50, maxActiveTime = "00:10:00" } },
        variables = new { conversation = Array.Empty<object>(), environment = Array.Empty<object>() },
        nodes = new object[]
        {
            new { id = "begin", type = "begin", config = new { mode = "conversational" } },
            new { id = "writers", type = "team", config = new { design = "writers", question = "{{sys.query}}" } },
            new { id = "ok", type = "approval", config = new { title = "Send this reply?", details = "{{writers.text}}", assignees = new[] { Approver } } },
            new { id = "sent", type = "message", config = new { text = "Sent: {{writers.text}}" } },
            new { id = "held", type = "message", config = new { text = "The reply was held back." } },
        },
        edges = new object[]
        {
            new { from = "begin", to = "writers" }, new { from = "writers", to = "ok" },
            new { from = "ok", to = "sent", port = "approved" }, new { from = "ok", to = "held", port = "rejected" },
        },
        layout = new { },
    };

    [Fact]
    public async Task An_agent_and_a_flow_with_a_team_are_designed_published_and_used_in_chat_apps_with_an_approval_in_the_inbox_without_prism_rag()
    {
        // Prism-RAG is not installed: neither the context packages nor any of Prism-RAG's assemblies are in the host's folder.
        Directory.EnumerateFiles(HostProcess.HostDirectory, "*.dll").Select(Path.GetFileNameWithoutExtension)
            .Where(name => name is "Prism.Studio.Planes.Context" or "Prism.Studio.Nodes.Context"
                || name!.StartsWith("PrismRag", StringComparison.Ordinal) || name.StartsWith("PrismAI.RAG", StringComparison.Ordinal) || name.StartsWith("Prism.Rag", StringComparison.Ordinal))
            .Should().BeEmpty();

        var (owner, connection) = await postgres.CreateMigratedDatabaseAsync();
        await using var model = await ScriptedModelServer.StartAsync();
        await HandPublishedAgentTests.PublishAsync(owner, HandPublishedAgentTests.Plan(model), "first");
        await using var host = HostProcess.Start(HandPublishedAgentTests.Settings(connection, model, "all"));
        (await host.WaitForAsync("/health/ready", TimeSpan.FromSeconds(90), Ct)).Should().Be(HttpStatusCode.OK, host.Output);
        await HandPublishedAgentTests.WaitForActiveAsync(host.Address);
        using var client = Client(host);

        var capabilities = await SendAsync(client, HttpMethod.Get, "catalog/capabilities", null, HttpStatusCode.OK, host);
        capabilities.GetProperty("context").GetBoolean().Should().BeFalse("the deployment has no context plane");

        // Designed: three agents, a team of two of them, and a flow that uses the team; each saved and validated.
        await SendAsync(client, HttpMethod.Post, "solutions", new { slug = "support", name = "Support" }, HttpStatusCode.Created, host);
        var documents = new (string Slug, string Kind, object Document)[]
        {
            ("helpdesk", "agent", Agent("Answer the customer's question briefly.")),
            ("drafter", "agent", Agent("Draft a reply to the customer.")),
            ("reviewer", "agent", Agent("Improve the draft reply and return it.")),
            ("writers", "team", Team()),
            ("replies", "flow", Flow()),
        };
        var hashes = new Dictionary<string, string>();
        foreach (var (slug, kind, document) in documents)
        {
            await SendAsync(client, HttpMethod.Post, $"{Support}/designs", new { slug, name = slug, kind }, HttpStatusCode.Created, host);
            var empty = await SendAsync(client, HttpMethod.Get, $"{Support}/designs/{slug}/draft", null, HttpStatusCode.OK, host);
            var saved = await SendAsync(client, HttpMethod.Put, $"{Support}/designs/{slug}/draft",
                new { baseHash = empty.GetProperty("documentHash").GetString(), document }, HttpStatusCode.OK, host);
            hashes[slug] = saved.GetProperty("documentHash").GetString()!;
            var checklist = await SendAsync(client, HttpMethod.Post, $"{Support}/designs/{slug}/draft:validate", new { baseHash = hashes[slug] }, HttpStatusCode.OK, host);
            checklist.GetProperty("counts").GetProperty("error").GetInt32().Should().Be(0, $"{slug}: {checklist}");
        }

        // Published together in one release, in the order the designs name each other.
        var release = await SendAsync(client, HttpMethod.Post, $"{Support}/releases",
            new { designs = documents.Select(d => new { design = d.Slug, draftHash = hashes[d.Slug] }).ToArray(), notes = "The support solution." }, HttpStatusCode.Created, host);
        release.GetProperty("publications").GetArrayLength().Should().Be(5, release.ToString());

        // Two chat apps, each set live on version 1.
        foreach (var (app, design) in new[] { ("help", "support/helpdesk"), ("replies", "support/replies") })
        {
            await SendAsync(client, HttpMethod.Post, "apps", new { slug = app, name = app, kind = "chat", design }, HttpStatusCode.Created, host);
            await SendAsync(client, HttpMethod.Put, $"apps/{app}/live", new { version = 1, reason = "First release." }, HttpStatusCode.OK, host);
        }

        // The agent's chat: one turn, answered, and kept in the session's transcript; the session is given a title by the model after it.
        model.Then(new ScriptedModelServer.Turn("Your order ships tomorrow."), new ScriptedModelServer.Turn("Order shipping"));
        var help = await SendAsync(client, HttpMethod.Post, "apps/help/sessions/new/messages", new { text = "When does my order ship?" }, HttpStatusCode.Accepted, host);
        var answered = await WaitForRunAsync(client, help.GetProperty("runId").GetString()!, s => s is "completed" or "failed");
        answered.GetProperty("status").GetString().Should().Be("completed", answered + Tail(host));
        (await TranscriptAsync(client, "help", help, host)).Should().Contain("Your order ships tomorrow.");
        (await UntilAsync(() => model.Requests.Count >= 2)).Should().BeTrue("the session's title is asked for after the first answer\n" + Tail(host));

        // The flow's chat: the team writes the reply, the run waits for a person, who approves it in the inbox, and the flow completes.
        model.Then(new ScriptedModelServer.Turn("Dear customer, your refund is on its way."), new ScriptedModelServer.Turn("Dear customer, your refund of 20 pounds is on its way."));
        var turn = await SendAsync(client, HttpMethod.Post, "apps/replies/sessions/new/messages", new { text = "Write to the customer about their refund." }, HttpStatusCode.Accepted, host);
        var run = turn.GetProperty("runId").GetString()!;
        // The run waits while the team works, then for the person: the approval arrives in the inbox, and nothing else of the run does.
        var (inbox, item) = await InboxItemAsync(client, run, host);
        item.GetProperty("kind").GetString().Should().Be("stepApproval", inbox.ToString());
        item.GetProperty("canDecide").GetBoolean().Should().BeTrue(inbox.ToString());
        await SendAsync(client, HttpMethod.Post, $"inbox/{item.GetProperty("id").GetString()}/decision", new { decision = "approve", comment = "Good reply." }, HttpStatusCode.OK, host);

        var done = await WaitForRunAsync(client, run, s => s is "completed" or "failed");
        done.GetProperty("status").GetString().Should().Be("completed", done + Tail(host));
        (await TranscriptAsync(client, "replies", turn, host)).Should().Contain("Sent: Dear customer, your refund of 20 pounds is on its way.");
        var prompts = model.Requests.Select(r => r["messages"]![0]!["content"]!.ToString()).ToList();
        prompts.Should().ContainSingle(p => p == "Draft a reply to the customer.").And.ContainSingle(p => p == "Improve the draft reply and return it.", "each member of the team answers once");
        prompts.Should().ContainSingle(p => p == "Answer the customer's question briefly.");

        // The inbox is empty again.
        var after = await SendAsync(client, HttpMethod.Get, "inbox", null, HttpStatusCode.OK, host);
        after.GetProperty("items").EnumerateArray().Should().NotContain(i => i.GetProperty("runId").GetString() == run);
    }

    private static async Task<bool> UntilAsync(Func<bool> condition)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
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

    private static async Task<string> TranscriptAsync(HttpClient client, string app, JsonElement turn, HostProcess host)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        var session = turn.GetProperty("sessionId").GetString();
        var text = string.Empty;
        while (DateTimeOffset.UtcNow < deadline)
        {
            text = (await SendAsync(client, HttpMethod.Get, $"apps/{app}/sessions/{session}/messages", null, HttpStatusCode.OK, host)).ToString();
            if (text.Contains("\"assistant\"", StringComparison.Ordinal))
            {
                break;
            }

            await Task.Delay(500, Ct);
        }

        return text;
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
