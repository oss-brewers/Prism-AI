using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.TestSupport;

namespace Prism.Studio.E2E.Tests.Suites;

/// <summary>The whole host as a process with two workspaces, <c>acme</c> and <c>globex</c>, for the security suites of T12.5 (release criterion 4:
/// the security requirements on a deployment with two workspaces). Each workspace is made active by the development command with the
/// milestone's agent as its app <c>orders</c>; each has a development key of an administrator and an app key. The scripted model answers each
/// request by its own conversation. <see cref="FillAsync"/> gives a workspace rows in as many of Studio's tables as its API reaches.</summary>
internal sealed class TwoWorkspaceHost : IAsyncDisposable
{
    public const string AcmeMember = HandPublishedAgentTests.MemberKey, AcmeApp = HandPublishedAgentTests.AppKey;
    public const string GlobexMember = "e2e-globex-admin-0123456789ab", GlobexApp = "e2e-globex-key-0123456789abc";

    private TwoWorkspaceHost(HostProcess host, ScriptedModelServer model, string owner, string app)
    {
        Host = host;
        Model = model;
        Owner = owner;
        App = app;
    }

    public HostProcess Host { get; }

    public ScriptedModelServer Model { get; }

    /// <summary>The owner's connection to the database (a superuser in the test's container: row-level security does not apply to it).</summary>
    public string Owner { get; }

    /// <summary>The hosts' connection: row-level security applies.</summary>
    public string App { get; }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<TwoWorkspaceHost> StartAsync(PostgreSqlFixture postgres, Action<Dictionary<string, string>>? configure = null)
    {
        var (owner, connection) = await postgres.CreateMigratedDatabaseAsync();
        var model = await ScriptedModelServer.StartAsync();
        model.Responder = Respond;
        var plan = HandPublishedAgentTests.Plan(model);
        foreach (var workspace in new[] { "acme", "globex" })
        {
            var file = Path.Combine(Path.GetTempPath(), $"plan-{Guid.NewGuid():N}.json");
            await File.WriteAllTextAsync(file, plan, Ct);
            try
            {
                var (exit, output) = await HostProcess.RunMigratorAsync(["dev", "publish-plan", file, "--workspace", workspace, "--app", "orders", "--connection", owner], Ct);
                exit.Should().Be(0, output);
            }
            finally
            {
                File.Delete(file);
            }
        }

        var settings = HandPublishedAgentTests.Settings(connection, model, "design,apps,runtime");
        settings["Prism:Studio:Development:Keys:2:Key"] = GlobexMember;
        settings["Prism:Studio:Development:Keys:2:Workspace"] = "globex";
        settings["Prism:Studio:Development:Keys:2:Subject"] = "user:0195f0a0-0000-7000-8000-0000000000bb";
        settings["Prism:Studio:Development:Keys:2:Role"] = "Admin";
        settings["Prism:Studio:Development:Keys:3:Key"] = GlobexApp;
        settings["Prism:Studio:Development:Keys:3:Workspace"] = "globex";
        settings["Prism:Studio:Development:Keys:3:Kind"] = "Key";
        configure?.Invoke(settings);
        var host = HostProcess.Start(settings);
        (await host.WaitForAsync("/health/ready", TimeSpan.FromSeconds(90), Ct)).Should().Be(HttpStatusCode.OK, host.Output);
        await HandPublishedAgentTests.WaitForActiveAsync(host.Address, AcmeMember, "acme");
        await HandPublishedAgentTests.WaitForActiveAsync(host.Address, GlobexMember, "globex");
        return new TwoWorkspaceHost(host, model, owner, connection);
    }

    /// <summary>The model: a cancellation of the order the user names, then a text that names it; any other request, an answer that repeats
    /// what the user wrote.</summary>
    private static ScriptedModelServer.Turn Respond(JsonNode body)
    {
        var text = ScriptedModelServer.LastUserText(body);
        if (text.StartsWith("Please cancel order ", StringComparison.Ordinal))
        {
            var order = StandardDeployment.OrderOf(text);
            return ScriptedModelServer.HasToolResult(body)
                ? new ScriptedModelServer.Turn($"Order {order} is cancelled.")
                : new ScriptedModelServer.Turn(null, "cancel_order", JsonSerializer.Serialize(new { id = order }));
        }

        if (text.StartsWith("Please look up order ", StringComparison.Ordinal))
        {
            var order = StandardDeployment.OrderOf(text);
            return ScriptedModelServer.HasToolResult(body)
                ? new ScriptedModelServer.Turn($"Order {order} has shipped.")
                : new ScriptedModelServer.Turn(null, "orders_lookup", JsonSerializer.Serialize(new { id = order }));
        }

        return new ScriptedModelServer.Turn($"You wrote: {text}");
    }

    public HttpClient Client(string key)
    {
        var client = new HttpClient { BaseAddress = Host.Address, Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return client;
    }

    /// <summary>Sends a request to a path under <c>/api/v1/</c>; its status, its body as text and as JSON where it is JSON.</summary>
    public static async Task<(HttpStatusCode Status, string Text, JsonElement Json)> SendAsync(HttpClient client, HttpMethod method, string path, object? body)
    {
        using var request = new HttpRequestMessage(method, new Uri("/api/v1/" + path, UriKind.Relative));
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using var response = await client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        JsonElement json = default;
        if (text.Length > 0 && text[0] is '{' or '[')
        {
            try
            {
                json = JsonElement.Parse(text);
            }
            catch (JsonException)
            {
            }
        }

        return (response.StatusCode, text, json);
    }

    /// <summary>What <see cref="FillAsync"/> made, by the name of the route parameter that reaches it.</summary>
    public sealed record Filled(IReadOnlyDictionary<string, string> Parameters, string Run, string Export);

    /// <summary>Gives a workspace a secret, a credential, two tools, a solution with a published agent, a finished run of its app with an approval
    /// decided, a chat turn, and an export of the solution; every value a person sets carries <paramref name="marker"/>.</summary>
    public async Task<Filled> FillAsync(string workspace, string memberKey, string appKey, string marker)
    {
        using var member = Client(memberKey);
        using var app = Client(appKey);
        var w = $"workspaces/{workspace}";
        async Task<JsonElement> Expect(HttpMethod method, string path, object? body, params HttpStatusCode[] expected)
        {
            var (status, text, json) = await SendAsync(member, method, $"{w}/{path}", body);
            status.Should().BeOneOf(expected, $"{method} {path}: {text}\n{Tail()}");
            return json;
        }

        await Expect(HttpMethod.Put, "secrets/orders-api", new { value = $"{marker}-secret" }, HttpStatusCode.OK, HttpStatusCode.Created, HttpStatusCode.NoContent);
        await Expect(HttpMethod.Put, "tool-credentials/orders-key", new { kind = "bearer", value = $"{marker}-credential" }, HttpStatusCode.OK, HttpStatusCode.Created);
        await Expect(HttpMethod.Post, "tools", new
        {
            slug = "orders-lookup",
            description = $"Finds an order ({marker}).",
            request = new { method = "GET", url = new Uri(Model.Address, "orders/{id}").ToString() },
            inputSchema = new { type = "object", properties = new { id = new { type = "string" } }, required = new[] { "id" } },
            risk = "ReadOnly",
            credential = "orders-key",
        }, HttpStatusCode.Created);
        await Expect(HttpMethod.Post, "solutions", new { slug = "support", name = $"Support {marker}" }, HttpStatusCode.Created);
        await Expect(HttpMethod.Post, "solutions/support/designs", new { slug = "helper", name = "Helper", kind = "agent" }, HttpStatusCode.Created);
        var draft = await Expect(HttpMethod.Get, "solutions/support/designs/helper/draft", null, HttpStatusCode.OK);
        var saved = await Expect(HttpMethod.Put, "solutions/support/designs/helper/draft", new
        {
            baseHash = draft.GetProperty("documentHash").GetString(),
            document = new
            {
                schemaVersion = "2.0",
                kind = "agent",
                nodes = new object[]
                {
                    new { id = "agent", type = "agent", name = "Helper", config = new { instructions = $"Help the customer ({marker}).", model = "default" } },
                    new { id = "lookup", type = "tool", config = new { tool = "orders-lookup" } },
                },
                edges = new object[] { new { from = "lookup", to = "agent", port = "tools" } },
                layout = new { agent = new { x = 0, y = 0 }, lookup = new { x = -260, y = 0 } },
            },
        }, HttpStatusCode.OK);
        await Expect(HttpMethod.Post, "solutions/support/designs/helper:publish", new { draftHash = saved.GetProperty("documentHash").GetString(), notes = marker }, HttpStatusCode.Created);

        // A run of the app that waits for its approval, decided in the inbox.
        var (started, startedText, startedJson) = await SendAsync(app, HttpMethod.Post, $"{w}/apps/orders/runs", new { input = new { text = $"Please cancel order {marker}-1." } });
        started.Should().Be(HttpStatusCode.Accepted, startedText + Tail());
        var run = startedJson.GetProperty("run").GetProperty("id").GetString()!;
        (await WaitForRunAsync(member, workspace, run, "waiting")).Should().Be("waiting", Tail());
        var inbox = await Expect(HttpMethod.Get, "inbox", null, HttpStatusCode.OK);
        var item = inbox.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("runId").GetString() == run);
        await Expect(HttpMethod.Post, $"inbox/{item.GetProperty("id").GetString()}/decision", new { decision = "approve", comment = marker }, HttpStatusCode.OK);
        (await WaitForRunAsync(member, workspace, run, "completed")).Should().Be("completed", Tail());

        // A subscription to the workspace's events, an embed token for the app, and a chat turn in a session of its own.
        await Expect(HttpMethod.Post, "webhook-subscriptions", new { url = "https://hooks.example/audit", events = new[] { "studio.run.failed" }, description = marker },
            HttpStatusCode.Created);
        var appView = await Expect(HttpMethod.Get, "apps/orders", null, HttpStatusCode.OK);
        await Expect(HttpMethod.Post, "embed-tokens", new { app = appView.GetProperty("id").GetString(), name = "shop", origins = new[] { "https://shop.example" } }, HttpStatusCode.Created);
        using (var turn = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/v1/{w}/apps/orders/sessions/{Guid.CreateVersion7()}/messages", UriKind.Relative))
        {
            Content = JsonContent.Create(new { text = $"Hello ({marker})." }),
        })
        {
            // The milestone's app is of the kind api: a chat turn is refused there, and the attempt is all the suites need of it.
            turn.Headers.Accept.ParseAdd("application/json");
            using var answered = await member.SendAsync(turn, Ct);
        }

        // The solution exported as a package.
        var (exported, exportText, exportJson) = await SendAsync(member, HttpMethod.Post, $"{w}/solutions/support:export", new { });
        exported.Should().BeOneOf([HttpStatusCode.OK, HttpStatusCode.Accepted], exportText + Tail());

        var runRow = JsonElement.Parse(await member.GetStringAsync(new Uri($"/api/v1/{w}/runs/{run}", UriKind.Relative), Ct));
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["solution"] = "support",
            ["design"] = "helper",
            ["app"] = "orders",
            ["run"] = run,
            ["slug"] = "orders-lookup",
            ["name"] = "orders-api",
            ["number"] = "1",
            ["id"] = item.GetProperty("id").GetString()!,
        };
        if (runRow.TryGetProperty("session", out var session) && session.ValueKind == JsonValueKind.String)
        {
            parameters["session"] = session.GetString()!;
        }

        return new Filled(parameters, run, exportText);
    }

    public static async Task<string?> WaitForRunAsync(HttpClient client, string workspace, string run, string status)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
        string? now = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            var response = await client.GetAsync(new Uri($"/api/v1/workspaces/{workspace}/runs/{run}", UriKind.Relative), Ct);
            if (response.IsSuccessStatusCode)
            {
                now = JsonElement.Parse(await response.Content.ReadAsStringAsync(Ct)).GetProperty("status").GetString();
                if (now == status)
                {
                    return now;
                }
            }

            await Task.Delay(500, Ct);
        }

        return now;
    }

    public string Tail() => Host.Output[^Math.Min(Host.Output.Length, 4000)..];

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        await Model.DisposeAsync();
    }
}
