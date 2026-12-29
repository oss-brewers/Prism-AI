using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Prism.Studio.TestSupport;

namespace Prism.Studio.E2E.Tests;

/// <summary>T6.6 (L09, section 3.11), on the real host: a node of a flow's draft runs alone, cut out into a flow of its own, with its input by hand and
/// from an earlier run's trace; its templates read the values given and its output streams back as a draft's test run's does.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "E2E")]
public sealed class NodeRunTests(PostgreSqlFixture postgres)
{
    private const string Design = "solutions/support/designs/intake";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Flow() => new
    {
        schemaVersion = "2.0",
        kind = "flow",
        variables = new { conversation = new object[] { new { key = "tier", type = "string", @default = "bronze" } }, environment = Array.Empty<object>() },
        nodes = new object[]
        {
            new { id = "begin", type = "begin", config = new { mode = "conversational" } },
            new { id = "lookup", type = "text", config = new { operation = "merge", text = "{{sys.query}}" } },
            new { id = "reply", type = "message", config = new { text = "Order {{lookup.text}} for {{conv.tier}}." } },
        },
        edges = new object[] { new { from = "begin", to = "lookup" }, new { from = "lookup", to = "reply" } },
    };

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

    // A run's event stream until it ends: each event's type and data.
    private static async Task<List<(string Event, JsonElement Data)>> StreamAsync(HttpClient client, string path, object body, HostProcess host)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/workspaces/acme/" + path, UriKind.Relative)) { Content = JsonContent.Create(body) };
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var events = new List<(string Event, JsonElement Data)>();
        var text = new System.Text.StringBuilder();
        string? type = null;
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var reader = new StreamReader(stream);
            while (await reader.ReadLineAsync(timeout.Token) is { } line)
            {
                text.AppendLine(line);
                if (line.StartsWith("event: ", StringComparison.Ordinal))
                {
                    type = line["event: ".Length..];
                }
                else if (line.StartsWith("data: ", StringComparison.Ordinal) && type is not null)
                {
                    events.Add((type, JsonElement.Parse(line["data: ".Length..])));
                    if (type is "run.completed" or "run.failed" or "run.cancelled")
                    {
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
        {
            // What arrived in the time allowed.
        }

        response.StatusCode.Should().Be(HttpStatusCode.OK, text + Tail(host));
        events.Select(e => e.Event).Should().Contain("run.completed", text + Tail(host));
        return events;
    }

    private static string Output(List<(string Event, JsonElement Data)> events, string node) =>
        events.Last(e => e.Event == "node.completed" && e.Data.GetProperty("nodeId").GetString() == node).Data.GetProperty("output").GetProperty("text").GetString()!;

    private static async Task WaitForRunAsync(HttpClient client, string run)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var response = await client.GetAsync(new Uri($"/api/v1/workspaces/acme/runs/{run}", UriKind.Relative), Ct);
            if (response.IsSuccessStatusCode && JsonElement.Parse(await response.Content.ReadAsStringAsync(Ct)).GetProperty("status").GetString() == "completed")
            {
                return;
            }

            await Task.Delay(500, Ct);
        }
    }

    [Fact]
    public async Task A_flows_node_runs_alone_with_its_input_by_hand_and_from_an_earlier_runs_trace()
    {
        var (owner, connection) = await postgres.CreateMigratedDatabaseAsync();
        await using var model = await ScriptedModelServer.StartAsync();
        await HandPublishedAgentTests.PublishAsync(owner, HandPublishedAgentTests.Plan(model), "first");
        await using var host = HostProcess.Start(HandPublishedAgentTests.Settings(connection, model, "all"));
        (await host.WaitForAsync("/health/ready", TimeSpan.FromSeconds(90), Ct)).Should().Be(HttpStatusCode.OK, host.Output);
        await HandPublishedAgentTests.WaitForActiveAsync(host.Address);
        using var client = new HttpClient { BaseAddress = host.Address, Timeout = TimeSpan.FromSeconds(120) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", HandPublishedAgentTests.MemberKey);

        await SendAsync(client, HttpMethod.Post, "solutions", new { slug = "support", name = "Support" }, HttpStatusCode.Created, host);
        await SendAsync(client, HttpMethod.Post, "solutions/support/designs", new { slug = "intake", name = "Intake", kind = "flow" }, HttpStatusCode.Created, host);
        var empty = await SendAsync(client, HttpMethod.Get, $"{Design}/draft", null, HttpStatusCode.OK, host);
        var saved = await SendAsync(client, HttpMethod.Put, $"{Design}/draft", new { baseHash = empty.GetProperty("documentHash").GetString(), document = Flow() }, HttpStatusCode.OK, host);
        var hash = saved.GetProperty("documentHash").GetString()!;

        // The whole draft, as a test: the run whose trace a node takes its input from.
        var whole = await StreamAsync(client, $"{Design}/draft:run", new { draftHash = hash, input = new { text = "A-1009" } }, host);
        Output(whole, "reply").Should().Be("Order A-1009 for bronze.");
        var earlier = whole.First(e => e.Event == "run.started").Data.GetProperty("runId").GetString()!;
        await WaitForRunAsync(client, earlier);

        // By hand: the node reads lookup's output and conv as given; only the node and begin run.
        var alone = await StreamAsync(client, $"{Design}/draft/nodes/reply:run", new { draftHash = hash, input = new { lookup = new { text = "B-2" }, conv = new { tier = "gold" } } }, host);
        Output(alone, "reply").Should().Be("Order B-2 for gold.");
        alone.Where(e => e.Event == "node.completed").Select(e => e.Data.GetProperty("nodeId").GetString()).Should().NotContain("lookup");

        // A node that reads sys.query takes it from the input.
        var lookup = await StreamAsync(client, $"{Design}/draft/nodes/lookup:run", new { draftHash = hash, input = new { sys = new { query = "C-3" } } }, host);
        Output(lookup, "lookup").Should().Be("C-3");

        // From the earlier run's trace: lookup's output as it was, and a value by hand over it.
        var traced = await StreamAsync(client, $"{Design}/draft/nodes/reply:run", new { draftHash = hash, fromRun = earlier }, host);
        Output(traced, "reply").Should().Be("Order A-1009 for bronze.");
        var over = await StreamAsync(client, $"{Design}/draft/nodes/reply:run", new { draftHash = hash, fromRun = earlier, input = new { conv = new { tier = "silver" } } }, host);
        Output(over, "reply").Should().Be("Order A-1009 for silver.");

        // Begin does not run alone.
        await SendAsync(client, HttpMethod.Post, $"{Design}/draft/nodes/begin:run", new { draftHash = hash }, HttpStatusCode.UnprocessableEntity, host);
    }
}
