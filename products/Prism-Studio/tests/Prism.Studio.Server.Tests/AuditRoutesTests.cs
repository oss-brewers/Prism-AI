using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Prism.Studio.Planes;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>T11.4: the audit trail of a workspace (design 09, section 2.4): a search by actor, action, target, run and period, of the workspace's
/// own records only; verification; an export followed as an operation to its file; administrators and the owner only.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class AuditRoutesTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Day = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private static async Task<ServerRig> RigAsync(PostgreSqlFixture postgres)
    {
        var rig = await ServerRig.CreateAsync(postgres);
        (string Actor, string Action, string Kind, string Id, int Days, string? Run)[] records =
        [
            ("user:ada", "studio.policy.changed", "workspace", "acme", 0, null),
            ("user:ana", "studio.key.created", "api_key", "psk_one", 1, null),
            ("user:ada", "studio.secret.set", "secret", "orders-api", 2, null),
            ("key:dev-1", "run.started", "run", "run_7", 3, "run_7"),
            ("user:ada", "studio.key.revoked", "api_key", "psk_one", 4, null),
        ];
        foreach (var (actor, action, kind, id, days, run) in records)
        {
            var colon = actor.IndexOf(':', StringComparison.Ordinal);
            await rig.Agents.WriteAuditAsync(ServerRig.Acme, new AuditEntry(actor[..colon], actor[(colon + 1)..], action, kind, id, "ok", Day.AddDays(days))
            {
                Run = run is null ? null : new RunId(run),
            }, Ct);
        }

        await rig.Agents.WriteAuditAsync(new WorkspaceId("globex"), new AuditEntry("user", "gil", "studio.policy.changed", "workspace", "globex", "ok", Day), Ct);
        return rig;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(ServerRig rig, HttpMethod method, string path, string key, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path.StartsWith('/') ? path : $"/api/v1/workspaces/acme/{path}", UriKind.Relative));
        request.Headers.Authorization = new("Bearer", key);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using var response = await rig.Client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length == 0 ? default : JsonElement.Parse(text));
    }

    private static List<string> Actions(JsonElement page) => [.. page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("action").GetString()!)];

    [Fact]
    public async Task Each_filter_narrows_the_search_to_the_workspaces_own_records()
    {
        await using var rig = await RigAsync(postgres);

        var (Status, Body) = await SendAsync(rig, HttpMethod.Get, "audit", ServerRig.Admin);
        Status.Should().Be(HttpStatusCode.OK);
        Actions(Body).Should().Equal("studio.policy.changed", "studio.key.created", "studio.secret.set", "run.started", "studio.key.revoked");
        Body.GetProperty("items").EnumerateArray().Should().NotContain(i => i.GetProperty("targetId").GetString() == "globex", "another workspace's records are not this one's");

        Actions((await SendAsync(rig, HttpMethod.Get, "audit?actor=ada", ServerRig.Admin)).Body).Should().Equal("studio.policy.changed", "studio.secret.set", "studio.key.revoked");
        Actions((await SendAsync(rig, HttpMethod.Get, "audit?actor=key:dev-1", ServerRig.Admin)).Body).Should().Equal("run.started");
        Actions((await SendAsync(rig, HttpMethod.Get, "audit?action=studio.key.created", ServerRig.Admin)).Body).Should().Equal("studio.key.created");
        Actions((await SendAsync(rig, HttpMethod.Get, "audit?target=api_key", ServerRig.Admin)).Body).Should().Equal("studio.key.created", "studio.key.revoked");
        Actions((await SendAsync(rig, HttpMethod.Get, "audit?target=secret:orders-api", ServerRig.Admin)).Body).Should().Equal("studio.secret.set");
        var run = await SendAsync(rig, HttpMethod.Get, "audit?run=run_7", ServerRig.Admin);
        Actions(run.Body).Should().Equal("run.started");
        run.Body.GetProperty("items")[0].GetProperty("run").GetString().Should().Be("run_7");
        Actions((await SendAsync(rig, HttpMethod.Get, "audit?from=2026-12-02&to=2026-12-04", ServerRig.Admin)).Body).Should().Equal("studio.key.created", "studio.secret.set", "run.started");
        Actions((await SendAsync(rig, HttpMethod.Get, "audit?from=2026-12-03T09:00:00Z", ServerRig.Admin)).Body).Should().Equal("studio.secret.set", "run.started", "studio.key.revoked");
    }

    [Fact]
    public async Task A_search_pages_with_its_cursor_and_refuses_a_bad_one_or_a_bad_period()
    {
        await using var rig = await RigAsync(postgres);
        var (Status, Body) = await SendAsync(rig, HttpMethod.Get, "audit?limit=2", ServerRig.Admin);
        Actions(Body).Should().Equal("studio.policy.changed", "studio.key.created");
        var cursor = Body.GetProperty("nextCursor").GetString();
        var second = await SendAsync(rig, HttpMethod.Get, $"audit?limit=2&cursor={cursor}", ServerRig.Admin);
        Actions(second.Body).Should().Equal("studio.secret.set", "run.started");
        var last = await SendAsync(rig, HttpMethod.Get, $"audit?limit=2&cursor={second.Body.GetProperty("nextCursor").GetString()}", ServerRig.Admin);
        Actions(last.Body).Should().Equal("studio.key.revoked");
        last.Body.TryGetProperty("nextCursor", out _).Should().BeFalse("the chain has ended");

        (await SendAsync(rig, HttpMethod.Get, "audit?cursor=zero", ServerRig.Admin)).Status.Should().Be(HttpStatusCode.BadRequest);
        var period = await SendAsync(rig, HttpMethod.Get, "audit?from=yesterday", ServerRig.Admin);
        period.Status.Should().Be(HttpStatusCode.BadRequest);
        period.Body.GetProperty("code").GetString().Should().Be("studio.validation");
        (await SendAsync(rig, HttpMethod.Get, "audit?from=2026-12-04&to=2026-12-02", ServerRig.Admin)).Status.Should().Be(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData(ServerRig.Viewer)]
    [InlineData(ServerRig.Builder)]
    [InlineData(ServerRig.Key)]
    public async Task Only_an_administrator_or_the_owner_reads_verifies_or_exports(string key)
    {
        await using var rig = await RigAsync(postgres);
        (await SendAsync(rig, HttpMethod.Get, "audit", key)).Status.Should().Be(HttpStatusCode.Forbidden);
        (await SendAsync(rig, HttpMethod.Post, "audit:verify", key, new { })).Status.Should().Be(HttpStatusCode.Forbidden);
        (await SendAsync(rig, HttpMethod.Post, "audit:export", key, new { })).Status.Should().Be(HttpStatusCode.Forbidden);
        (await SendAsync(rig, HttpMethod.Get, "audit", ServerRig.OwnerKey)).Status.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Verification_reports_the_records_it_checked_over_the_period()
    {
        await using var rig = await RigAsync(postgres);
        var (Status, Body) = await SendAsync(rig, HttpMethod.Post, "audit:verify", ServerRig.Admin, new { });
        Status.Should().Be(HttpStatusCode.OK);
        Body.GetProperty("valid").GetBoolean().Should().BeTrue();
        Body.GetProperty("checked").GetInt64().Should().Be(5);

        (await SendAsync(rig, HttpMethod.Post, "audit:verify", ServerRig.Admin, new { from = "2026-12-02", to = "2026-12-03" })).Body.GetProperty("checked").GetInt64().Should().Be(2);
        (await SendAsync(rig, HttpMethod.Post, "audit:verify", ServerRig.Admin, new { from = "2027-01-01" })).Body.GetProperty("checked").GetInt64().Should().Be(0);
    }

    [Fact]
    public async Task An_export_is_followed_as_an_operation_to_its_file()
    {
        await using var rig = await RigAsync(postgres);
        var (Status, Body) = await SendAsync(rig, HttpMethod.Post, "audit:export", ServerRig.Admin, new { from = "2026-12-01", to = "2026-12-03" });
        Status.Should().Be(HttpStatusCode.Accepted);
        Body.GetProperty("kind").GetString().Should().Be("audit-export");
        var id = Body.GetProperty("id").GetString();

        JsonElement operation = default;
        for (var attempt = 0; attempt < 100; attempt++)
        {
            operation = (await SendAsync(rig, HttpMethod.Get, $"operations/{id}", ServerRig.Admin)).Body;
            if (operation.GetProperty("state").GetString() is "succeeded" or "failed")
            {
                break;
            }

            await Task.Delay(100, Ct);
        }

        operation.GetProperty("state").GetString().Should().Be("succeeded", operation.ToString());
        var link = operation.GetProperty("result").GetProperty("link").GetString()!;
        link.Should().Be($"/api/v1/workspaces/acme/exports/{id}.jsonl");

        using var download = new HttpRequestMessage(HttpMethod.Get, new Uri(link, UriKind.Relative));
        download.Headers.Authorization = new("Bearer", ServerRig.Admin);
        using var file = await rig.Client.SendAsync(download, Ct);
        file.StatusCode.Should().Be(HttpStatusCode.OK);
        var content = await file.Content.ReadAsStringAsync(Ct);
        content.Should().Contain("studio.policy.changed").And.Contain("studio.secret.set").And.NotContain("studio.key.revoked", "the period ends before it")
            .And.NotContain("globex");

        (await SendAsync(rig, HttpMethod.Get, link, ServerRig.Viewer)).Status.Should().Be(HttpStatusCode.Forbidden);
        (await SendAsync(rig, HttpMethod.Get, $"operations/{id}", ServerRig.Viewer)).Status.Should().Be(HttpStatusCode.NotFound, "an export is the administrators'");
        (await SendAsync(rig, HttpMethod.Get, $"operations/{Guid.CreateVersion7()}", ServerRig.Admin)).Status.Should().Be(HttpStatusCode.NotFound);
    }
}
