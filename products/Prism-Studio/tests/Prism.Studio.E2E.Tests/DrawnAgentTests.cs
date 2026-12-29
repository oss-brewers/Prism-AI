using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Prism.Studio.TestSupport;

namespace Prism.Studio.E2E.Tests;

/// <summary>T6's exit, milestone "A drawn agent" (design 09, section 5.2), written with T8.2: the agent of the first milestone is drawn through the API
/// with HTTP tools of the catalogue, one of them reading a credential; a tool is tried without code; the draft is validated against the workspace's
/// policy, run from the canvas as a test, published, and run from an app, whose tool call reaches the service with the credential.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "E2E")]
public sealed class DrawnAgentTests(PostgreSqlFixture postgres)
{
    private const string Token = "orders-token-0123456789";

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

    private static object Tool(string slug, string description, string method, Uri url, string risk, string? credential = null) => new
    {
        slug,
        description,
        request = new { method, url = url.ToString() },
        inputSchema = new { type = "object", properties = new { id = new { type = "string", description = "The order's number." } }, required = new[] { "id" } },
        risk,
        credential,
    };

    private static object Agent() => new
    {
        schemaVersion = "2.0",
        kind = "agent",
        nodes = new object[]
        {
            new { id = "agent", type = "agent", name = "Orders", config = new { instructions = "Look up or cancel the order the customer names.", model = "default" } },
            new { id = "lookup", type = "tool", config = new { tool = "orders-lookup" } },
            new { id = "cancel", type = "tool", config = new { tool = "orders-cancel" } },
        },
        edges = new object[] { new { from = "lookup", to = "agent", port = "tools" }, new { from = "cancel", to = "agent", port = "tools" } },
        layout = new { agent = new { x = 0, y = 0 }, lookup = new { x = -260, y = -60 }, cancel = new { x = -260, y = 60 } },
    };

    [Fact]
    public async Task An_agent_drawn_with_catalogue_tools_is_validated_tested_published_and_run_from_an_app()
    {
        var (owner, connection) = await postgres.CreateMigratedDatabaseAsync();
        await using var model = await ScriptedModelServer.StartAsync();

        // The workspace is made active by the development command, as the first milestone's was; everything after it goes through the API.
        await HandPublishedAgentTests.PublishAsync(owner, HandPublishedAgentTests.Plan(model), "first");
        await using var host = HostProcess.Start(HandPublishedAgentTests.Settings(connection, model, "all"));
        (await host.WaitForAsync("/health/ready", TimeSpan.FromSeconds(90), Ct)).Should().Be(HttpStatusCode.OK, host.Output);
        await HandPublishedAgentTests.WaitForActiveAsync(host.Address);
        using var client = Client(host);

        // The catalogue: a credential whose value goes to the secret store, and two HTTP tools from one request each.
        var credential = await SendAsync(client, HttpMethod.Put, "tool-credentials/orders-key", new { kind = "bearer", value = Token }, HttpStatusCode.OK, host);
        credential.ToString().Should().NotContain(Token);
        await SendAsync(client, HttpMethod.Post, "tools", Tool("orders-lookup", "Finds an order by its number.", "GET", new Uri(model.Address, "orders/{id}"), "ReadOnly"), HttpStatusCode.Created, host);
        await SendAsync(client, HttpMethod.Post, "tools", Tool("orders-cancel", "Cancels an order.", "POST", new Uri(model.Address, "orders/{id}/cancel"), "StateChanging", "orders-key"),
            HttpStatusCode.Created, host);

        // A tool is tried without code.
        var tried = await SendAsync(client, HttpMethod.Post, "tools/orders-lookup:test", new { arguments = new { id = "T-1" } }, HttpStatusCode.OK, host);
        tried.GetProperty("outcome").GetString().Should().Be("succeeded", tried.ToString());
        tried.GetProperty("status").GetInt32().Should().Be(200);
        tried.GetProperty("result").GetString().Should().Contain("shipped");

        // Drawn, saved and validated: no finding of passes 1 to 6.
        await SendAsync(client, HttpMethod.Post, "solutions", new { slug = "support", name = "Support" }, HttpStatusCode.Created, host);
        await SendAsync(client, HttpMethod.Post, "solutions/support/designs", new { slug = "orders", name = "Orders", kind = "agent" }, HttpStatusCode.Created, host);
        const string design = "solutions/support/designs/orders";
        var empty = await SendAsync(client, HttpMethod.Get, $"{design}/draft", null, HttpStatusCode.OK, host);
        var saved = await SendAsync(client, HttpMethod.Put, $"{design}/draft", new { baseHash = empty.GetProperty("documentHash").GetString(), document = Agent() }, HttpStatusCode.OK, host);
        var hash = saved.GetProperty("documentHash").GetString()!;
        var checklist = await SendAsync(client, HttpMethod.Post, $"{design}/draft:validate", new { baseHash = hash }, HttpStatusCode.OK, host);
        checklist.GetProperty("counts").GetProperty("error").GetInt32().Should().Be(0, checklist.ToString());

        // Run from the canvas as a test: the read-only tool reaches the service, and the answer streams back.
        model.Then(new ScriptedModelServer.Turn(null, "orders_lookup", """{"id":"A-1009"}"""), new ScriptedModelServer.Turn("Order A-1009 has shipped."));
        using (var test = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/v1/workspaces/acme/{design}/draft:run", UriKind.Relative))
        {
            Content = JsonContent.Create(new { draftHash = hash, input = new { text = "Where is order A-1009?" } }),
        })
        {
            using var response = await client.SendAsync(test, HttpCompletionOption.ResponseHeadersRead, Ct);
            var events = await ReadSomeAsync(response, until: "shipped");
            response.StatusCode.Should().Be(HttpStatusCode.OK, events + Tail(host));
            events.Should().Contain("orders_lookup").And.Contain("shipped", Tail(host));
        }

        // Published: the version pins both tools at their registrations.
        var published = await SendAsync(client, HttpMethod.Post, $"{design}:publish", new { draftHash = hash, notes = "The drawn agent." }, HttpStatusCode.Created, host);
        published.GetProperty("version").GetProperty("number").GetInt32().Should().Be(1);
        var pins = JsonElement.Parse((string)(await ScalarAsync(owner, "SELECT pins::text FROM prism_studio.design_versions WHERE number = 1"))!);
        pins.GetProperty("tools").EnumerateObject().Select(p => p.Name).Should().Equal("orders-cancel", "orders-lookup");

        // An app runs the live version (apps are made through the API from T9.3; here, as the first milestone's was, by a row).
        await ScalarAsync(owner, """
            INSERT INTO prism_studio.apps (id, workspace_id, solution_id, design_id, slug, name, kind, live_version, access, owner_user_id, created_at, updated_at)
            SELECT gen_random_uuid(), d.workspace_id, d.solution_id, d.id, 'orders', 'Orders', 'api', 1, 'members', '0195f0a0-0000-7000-8000-0000000000aa', now(), now()
              FROM prism_studio.designs d WHERE d.slug = 'orders'
            """);
        model.Then(new ScriptedModelServer.Turn(null, "orders_cancel", """{"id":"A-1009"}"""), new ScriptedModelServer.Turn("Order A-1009 is cancelled."));
        var started = await SendAsync(client, HttpMethod.Post, "apps/orders/runs", new { input = new { text = "Please cancel order A-1009." } }, HttpStatusCode.Accepted, host);
        var run = started.GetProperty("run").GetProperty("id").GetString()!;

        var status = await WaitForRunAsync(client, run, s => s is "waiting" or "completed" or "failed");
        if (status.GetProperty("status").GetString() == "waiting")
        {
            // A state-changing call waits for a person under the workspace's policy: the member approves it in the inbox.
            var inbox = await SendAsync(client, HttpMethod.Get, "inbox", null, HttpStatusCode.OK, host);
            var item = inbox.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("runId").GetString() == run);
            await SendAsync(client, HttpMethod.Post, $"inbox/{item.GetProperty("id").GetString()}/decision", new { decision = "approve", comment = "As asked." }, HttpStatusCode.OK, host);
            status = await WaitForRunAsync(client, run, s => s is "completed" or "failed");
        }

        status.GetProperty("status").GetString().Should().Be("completed", status + Tail(host));
        model.Cancelled.Should().Equal("A-1009");
        model.CancelAuthorizations.Should().ContainSingle().Which.Should().Be($"Bearer {Token}", "the credential is read at the moment of use and placed as the tool says");
        (await ScalarAsync(owner, $"SELECT count(*) FROM prism_studio.run_links WHERE run_id = '{run}'")).Should().Be(1L);
    }

    private static async Task<string> ReadSomeAsync(HttpResponseMessage response, string? until = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var text = new System.Text.StringBuilder();
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var reader = new StreamReader(stream);
            while (await reader.ReadLineAsync(timeout.Token) is { } line)
            {
                text.AppendLine(line);
                if (until is not null && line.Length == 0 && text.ToString().Contains(until, StringComparison.Ordinal))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
        {
            // What arrived in the time allowed.
        }

        return text.ToString();
    }

    private static async Task<JsonElement> WaitForRunAsync(HttpClient client, string run, Func<string, bool> done)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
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

    private static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var db = new NpgsqlConnection(connectionString);
        await db.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, db);
        return await command.ExecuteScalarAsync(Ct);
    }
}
