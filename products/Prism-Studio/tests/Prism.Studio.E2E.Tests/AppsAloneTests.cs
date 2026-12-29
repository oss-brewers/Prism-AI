using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Prism.Studio.TestSupport;

namespace Prism.Studio.E2E.Tests;

/// <summary>T3.6, in its first form: a host with the roles apps and runtime, and no design, serves a hand-published app (design 09, section 5.2).</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "E2E")]
public sealed class AppsAloneTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task A_host_without_design_serves_the_app()
    {
        var ct = TestContext.Current.CancellationToken;
        var (owner, connection) = await postgres.CreateMigratedDatabaseAsync();
        await using var model = await ScriptedModelServer.StartAsync();
        model.Then(new ScriptedModelServer.Turn("Your order shipped yesterday."));
        await HandPublishedAgentTests.PublishAsync(owner,
            """{ "plan": "prism.studio/agent/1", "name": "support--triage", "instructions": "Answer in one sentence.", "model": { "target": "default:chat" } }""", "triage");

        await using var host = HostProcess.Start(HandPublishedAgentTests.Settings(connection, model, "apps,runtime"));
        (await host.WaitForAsync("/health/ready", TimeSpan.FromSeconds(90), ct)).Should().Be(HttpStatusCode.OK, host.Output);
        await HandPublishedAgentTests.WaitForActiveAsync(host.Address);
        using var client = new HttpClient { BaseAddress = host.Address, Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", HandPublishedAgentTests.AppKey);
        var answer = await client.PostAsJsonAsync(new Uri("/api/v1/workspaces/acme/apps/triage/runs", UriKind.Relative),
            new { input = new { text = "Where is my order?" }, wait = "PT30S" }, ct);
        var body = JsonElement.Parse(await answer.Content.ReadAsStringAsync(ct));
        answer.StatusCode.Should().Be(HttpStatusCode.OK, body + host.Output);
        body.GetProperty("output").GetProperty("text").GetString().Should().Be("Your order shipped yesterday.", "the app's caller gets the answer of the run it started");
        body.GetProperty("run").GetProperty("status").GetString().Should().Be("completed");
    }
}
