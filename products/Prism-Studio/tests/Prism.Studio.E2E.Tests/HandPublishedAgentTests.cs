using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Prism.Studio.TestSupport;

namespace Prism.Studio.E2E.Tests;

/// <summary>T3.6, milestone "A hand-published agent" (design 09, section 5.2): a plan file is published with the development command; a run is
/// started over the API; a tool call that the plan holds raises an approval; the host is stopped and started; the approval is decided through
/// the inbox; the run completes; the transcript and the link are complete; the gateway's ledger shows the run's model calls under the run.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "E2E")]
public sealed class HandPublishedAgentTests(PostgreSqlFixture postgres)
{
    internal const string MemberKey = "e2e-admin-0123456789abcdefgh", AppKey = "e2e-key-0123456789abcdefghij";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static Dictionary<string, string> Settings(string connection, ScriptedModelServer model, string roles) => new()
    {
        ["Prism:Studio:Host:Roles"] = roles,
        ["Prism:Studio:Host:PublicAddress"] = "http://localhost:8080",
        ["Prism:Studio:Stores:PostgreSql:ConnectionString"] = connection,
        ["Prism:Gateway:Stores:PostgreSql:AllowInsecureTransport"] = "true",
        ["Prism:Agents:Stores:PostgreSql:AllowInsecureTransport"] = "true",
        ["Prism:Gateway:Connections:openai:Endpoint"] = new Uri(model.Address, "v1/").ToString(),
        ["Prism:Gateway:Connections:openai:Credential"] = "openai-test",
        ["Prism:Gateway:Connections:openai:AllowInsecureTransport"] = "true",
        ["Prism:Gateway:Secrets:openai-test"] = "sk-test-not-a-real-key",
        ["Prism:Gateway:Catalogue:openai/gpt-test:Kind"] = "Chat",
        ["Prism:Gateway:Catalogue:openai/gpt-test:Capabilities:0"] = "Streaming",
        ["Prism:Gateway:Catalogue:openai/gpt-test:Capabilities:1"] = "Tools",
        ["Prism:Gateway:Prices:openai/gpt-test:InputPerMillion"] = "1",
        ["Prism:Gateway:Prices:openai/gpt-test:OutputPerMillion"] = "2",
        ["Prism:Gateway:Defaults:chat"] = "openai/gpt-test",
        ["Prism:Studio:Http:Outbound:AllowPrivateNetworks"] = "true",
        ["Prism:Studio:Runtime:ContentKey"] = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("an e2e content key of 32 bytes!!")),
        ["Prism:Studio:Development:Keys:0:Key"] = MemberKey,
        ["Prism:Studio:Development:Keys:0:Workspace"] = "acme",
        ["Prism:Studio:Development:Keys:0:Subject"] = "user:0195f0a0-0000-7000-8000-0000000000aa",
        ["Prism:Studio:Development:Keys:0:Role"] = "Admin",
        ["Prism:Studio:Development:Keys:1:Key"] = AppKey,
        ["Prism:Studio:Development:Keys:1:Workspace"] = "acme",
        ["Prism:Studio:Development:Keys:1:Kind"] = "Key",
    };

    internal static string Plan(ScriptedModelServer model) => JsonSerializer.Serialize(new
    {
        plan = "prism.studio/agent/1",
        name = "support--orders",
        instructions = "Cancel the order the customer names.",
        model = new { target = "openai/gpt-test" },
        tools = new object[]
        {
            new
            {
                @ref = "orders-cancel",
                hash = "4c2a1d3e0b9f8a7c6d5e4f3a2b1c0d9e8f7a6b5c4d3e2f1a0b9c8d7e6f5a4b3c",
                source = new { kind = "http", settings = new { method = "POST", url = new Uri(model.Address, "orders/{id}/cancel").ToString() } },
                descriptor = new
                {
                    name = "cancel_order", description = "Cancels an order.",
                    parameterSchema = new { type = "object", properties = new { id = new { type = "string" } }, required = new[] { "id" } },
                    risk = "Destructive",
                },
                approval = "always",
            },
        },
    });

    internal static async Task PublishAsync(string owner, string plan, string app)
    {
        var file = Path.Combine(Path.GetTempPath(), $"plan-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(file, plan, Ct);
        try
        {
            var (exit, output) = await HostProcess.RunMigratorAsync(["dev", "publish-plan", file, "--workspace", "acme", "--app", app, "--connection", owner], Ct);
            exit.Should().Be(0, output);
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>Waits until the workspace is active: the development command creates a workspace through the lifecycle, in the state provisioning, and
    /// the host's saga makes it active once Prism Gateway and Prism-Agents have it (T4.5).</summary>
    internal static async Task WaitForActiveAsync(Uri address, string key = MemberKey, string workspace = "acme", CancellationToken ct = default)
    {
        ct = ct.CanBeCanceled ? ct : Ct;
        using var client = new HttpClient { BaseAddress = address, Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(90);
        var last = string.Empty;
        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                using var response = await client.GetAsync(new Uri($"/api/v1/workspaces/{workspace}/provisioning", UriKind.Relative), ct);
                last = await response.Content.ReadAsStringAsync(ct);
                if (response.IsSuccessStatusCode && JsonElement.Parse(last).GetProperty("state").GetString() == "active")
                {
                    return;
                }
            }
            catch (HttpRequestException exception)
            {
                last = exception.Message;
            }

            await Task.Delay(500, ct);
        }

        throw new TimeoutException($"The workspace {workspace} did not become active: {last}");
    }

    private static HttpClient Client(HostProcess host, string key)
    {
        var client = new HttpClient { BaseAddress = host.Address, Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return client;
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

    [Fact]
    public async Task A_hand_published_agent_runs_waits_for_an_approval_across_a_restart_and_completes()
    {
        var (owner, connection) = await postgres.CreateMigratedDatabaseAsync();
        await using var model = await ScriptedModelServer.StartAsync();
        model.Then(new ScriptedModelServer.Turn(null, "cancel_order", """{"id":"A-1009"}"""), new ScriptedModelServer.Turn("Order A-1009 is cancelled."));
        await PublishAsync(owner, Plan(model), "orders");
        var settings = Settings(connection, model, "apps,runtime");

        string run;
        await using (var first = HostProcess.Start(settings))
        {
            (await first.WaitForAsync("/health/ready", TimeSpan.FromSeconds(90), Ct)).Should().Be(HttpStatusCode.OK, first.Output);
            await HandPublishedAgentTests.WaitForActiveAsync(first.Address);
            using var app = Client(first, AppKey);
            var started = await app.PostAsJsonAsync(new Uri("/api/v1/workspaces/acme/apps/orders/runs", UriKind.Relative),
                new { input = new { text = "Please cancel order A-1009." } }, Ct);
            var body = JsonElement.Parse(await started.Content.ReadAsStringAsync(Ct));
            started.StatusCode.Should().Be(HttpStatusCode.Accepted, body + first.Output);
            run = body.GetProperty("run").GetProperty("id").GetString()!;
            var waiting = await WaitForRunAsync(app, run, s => s == "waiting");
            waiting.GetProperty("status").ToString().Should().Be("waiting", waiting + first.Output);
            model.Cancelled.Should().BeEmpty("the tool waits for its approval");

            // The host is stopped once the gateway has recorded the first call: its usage recorder writes in batches, which a killed process
            // does not finish.
            (await LedgerCallsAsync(owner, run, atLeast: 1)).Should().Be(1, first.Output);
        }

        await using var second = HostProcess.Start(settings);
        (await second.WaitForAsync("/health/ready", TimeSpan.FromSeconds(90), Ct)).Should().Be(HttpStatusCode.OK, second.Output);
        using var member = Client(second, MemberKey);
        var inbox = JsonElement.Parse(await member.GetStringAsync(new Uri("/api/v1/workspaces/acme/inbox", UriKind.Relative), Ct));
        var item = inbox.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("runId").GetString() == run);
        item.GetProperty("kind").GetString().Should().Be("toolApproval");
        item.GetProperty("canDecide").GetBoolean().Should().BeTrue(inbox.ToString());
        var decided = await member.PostAsJsonAsync(new Uri($"/api/v1/workspaces/acme/inbox/{item.GetProperty("id").GetString()}/decision", UriKind.Relative),
            new { decision = "approve", comment = "As asked." }, Ct);
        decided.StatusCode.Should().Be(HttpStatusCode.OK, await decided.Content.ReadAsStringAsync(Ct) + second.Output);

        var done = await WaitForRunAsync(member, run, s => s is "completed" or "failed");
        done.GetProperty("status").ToString().Should().Be("completed", done + second.Output);
        model.Cancelled.Should().Equal("A-1009");

        await using var db = new NpgsqlConnection(owner);
        await db.OpenAsync(Ct);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        string? status = null;
        var roles = new List<string>();
        long calls = 0;
        while (DateTimeOffset.UtcNow < deadline)
        {
            status = await Scalar(db, "SELECT final_status FROM prism_studio.run_links WHERE run_id = @r", run) as string;
            roles.Clear();
            await using (var messages = new NpgsqlCommand("SELECT role FROM prism_studio.messages m JOIN prism_studio.run_links l ON l.session_id = m.session_id WHERE l.run_id = @r ORDER BY m.created_at, m.ordinal", db))
            {
                messages.Parameters.AddWithValue("r", run);
                await using var reader = await messages.ExecuteReaderAsync(Ct);
                while (await reader.ReadAsync(Ct))
                {
                    roles.Add(reader.GetString(0));
                }
            }

            calls = (long)(await Scalar(db, "SELECT count(*) FROM prism_gateway.usage_records WHERE run_id = @r", run))!;
            if (status == "completed" && roles.Contains("assistant") && calls >= 2)
            {
                break;
            }

            await Task.Delay(500, Ct);
        }

        status.Should().Be("completed");
        roles.Should().Equal("user", "notice", "assistant");
        calls.Should().Be(2, "both of the run's model calls are in the gateway's ledger under the run");
        model.Requests.Should().HaveCount(2);
    }

    private static async Task<long> LedgerCallsAsync(string owner, string run, int atLeast)
    {
        await using var db = new NpgsqlConnection(owner);
        await db.OpenAsync(Ct);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        long calls;
        do
        {
            calls = (long)(await Scalar(db, "SELECT count(*) FROM prism_gateway.usage_records WHERE run_id = @r", run))!;
            if (calls >= atLeast)
            {
                break;
            }

            await Task.Delay(500, Ct);
        }
        while (DateTimeOffset.UtcNow < deadline);
        return calls;
    }

    private static async Task<object?> Scalar(NpgsqlConnection db, string sql, string run)
    {
        await using var command = new NpgsqlCommand(sql, db);
        command.Parameters.AddWithValue("r", run);
        return await command.ExecuteScalarAsync(Ct);
    }
}
