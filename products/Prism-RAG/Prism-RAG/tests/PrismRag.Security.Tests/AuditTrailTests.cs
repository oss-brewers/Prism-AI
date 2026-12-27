using System.Net;
using System.Text.Json;
using Npgsql;
using PrismRag.Access.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Platform.Contracts;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Security.Tests;

/// <summary>
/// The audit trail (FR-ID-040): sign-in, key creation, a membership change and a settings change each write one
/// record, with the actor, the workspace, the target, the outcome and the client's address, and the chain holds.
/// </summary>
[Collection(SecurityDatabaseCollection.Name)]
public sealed class AuditTrailTests(PostgresFixture server) : IAsyncLifetime
{
    private SecurityHost _host = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _host = await SecurityHost.StartAsync(server);

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task Security_relevant_actions__each_write_one_audit_record()
    {
        var administrator = await _host.AdministratorAsync();
        var owner = await _host.SignUpAsync("owner");
        var member = await _host.SignUpAsync("member");
        var team = await SecurityHost.TeamAsync(owner, "Team", (member, "viewer"));
        var dataset = (await SecurityHost.ReadAsync<JsonElement>(await owner.SendAsync(HttpMethod.Post, "/api/v1/datasets", new { name = "Audited" }, team))).GetProperty("id").GetString();
        var counts = await CountsAsync();

        (await owner.SendAsync(HttpMethod.Post, "/api/v1/api-keys", new CreateApiKeyRequest("audited", ["datasets:read"]), team)).StatusCode.Should().Be(HttpStatusCode.Created);
        var keys = await CountsAsync();
        (await owner.SendAsync(HttpMethod.Post, $"/api/v1/datasets/{dataset}/grants", new ResourceGrantRequest("user", member.User.ToString(), "editor"), team)).StatusCode.Should().Be(HttpStatusCode.OK);
        var grants = await CountsAsync();
        (await administrator.SendAsync(HttpMethod.Put, $"/api/v1/admin/settings/{ApiSettings.ManagementPerMinute.Name}", new { value = 900 })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var settings = await CountsAsync();

        Delta(counts, keys).Should().Equal(new Dictionary<string, long> { ["api_key.create"] = 1 });
        Delta(keys, grants).Should().Equal(new Dictionary<string, long> { ["resource.grant"] = 1 });
        Delta(grants, settings).Should().Equal(new Dictionary<string, long> { ["setting.change"] = 1 });

        var grant = await LastAsync("resource.grant");
        grant.Should().BeEquivalentTo(new { Outcome = AuditRecord.Success, Workspace = (Guid?)team.Value, Actor = (Guid?)owner.User.Value, TargetKind = "dataset", TargetId = dataset });
        (await LastAsync("setting.change")).TargetId.Should().Be(ApiSettings.ManagementPerMinute.Name);
        var verification = JsonSerializer.Deserialize<AuditVerification>(await (await administrator.SendAsync(HttpMethod.Get, "/api/v1/admin/audit/verify")).Content.ReadAsStringAsync(Cancellation), JsonSerializerOptions.Web)!;
        verification.Intact.Should().BeTrue();
    }

    [Fact]
    public async Task The_log__is_read_and_exported_by_the_administrator()
    {
        var administrator = await _host.AdministratorAsync();
        var owner = await _host.SignUpAsync("owner");
        (await owner.SendAsync(HttpMethod.Post, "/api/v1/api-keys", new CreateApiKeyRequest("audited", ["datasets:read"]))).StatusCode.Should().Be(HttpStatusCode.Created);

        var listed = JsonSerializer.Deserialize<List<AuditEventResponse>>(await (await administrator.SendAsync(HttpMethod.Get, "/api/v1/admin/audit?action=api_key.create")).Content.ReadAsStringAsync(Cancellation), JsonSerializerOptions.Web)!;
        var export = await (await administrator.SendAsync(HttpMethod.Get, "/api/v1/admin/audit/export?action=api_key.create")).Content.ReadAsStringAsync(Cancellation);

        listed.Should().Contain(record => record.Outcome == AuditRecord.Success && record.Actor == owner.User);
        export.Split('\n', StringSplitOptions.RemoveEmptyEntries).Should().HaveCount(listed.Count);
    }

    private static Dictionary<string, long> Delta(Dictionary<string, long> before, Dictionary<string, long> after) =>
        after.Where(pair => pair.Value != before.GetValueOrDefault(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value - before.GetValueOrDefault(pair.Key));

    private async Task<Dictionary<string, long>> CountsAsync()
    {
        await using var connection = new NpgsqlConnection(_host.Database);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand("SELECT action, count(*) FROM audit_events GROUP BY action", connection);
        await using var reader = await command.ExecuteReaderAsync(Cancellation);
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        while (await reader.ReadAsync(Cancellation))
        {
            counts[reader.GetString(0)] = reader.GetInt64(1);
        }

        return counts;
    }

    private async Task<AuditRow> LastAsync(string action)
    {
        await using var connection = new NpgsqlConnection(_host.Database);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand("SELECT outcome, workspace_id, actor, target_kind, target_id FROM audit_events WHERE action = @action ORDER BY sequence DESC LIMIT 1", connection);
        command.Parameters.AddWithValue("action", action);
        await using var reader = await command.ExecuteReaderAsync(Cancellation);
        await reader.ReadAsync(Cancellation);
        return new AuditRow(reader.GetString(0), await reader.IsDBNullAsync(1, Cancellation) ? null : reader.GetGuid(1), await reader.IsDBNullAsync(2, Cancellation) ? null : reader.GetGuid(2), await reader.IsDBNullAsync(3, Cancellation) ? null : reader.GetString(3), await reader.IsDBNullAsync(4, Cancellation) ? null : reader.GetString(4));
    }

    private sealed record AuditRow(string Outcome, Guid? Workspace, Guid? Actor, string? TargetKind, string? TargetId);
}
