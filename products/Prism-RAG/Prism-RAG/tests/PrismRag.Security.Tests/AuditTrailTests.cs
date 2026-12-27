using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Hosting;
using PrismRag.Access.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Security.Tests;

/// <summary>
/// The audit trail (FR-ID-040; L09, section 8; C3.5): key creation, a grant and a settings change each reach the audit
/// sink once, through the outbox, with the actor, the tenant, the target and the outcome, and no secret; a sink that is
/// down loses nothing, as the outbox delivers its records once it is back.
/// </summary>
[Collection(SecurityDatabaseCollection.Name)]
public sealed class AuditTrailTests(PostgresFixture server) : IAsyncLifetime
{
    private readonly RecordingAuditSink _sink = new();
    private SecurityHost _host = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        _host = await SecurityHost.StartAsync(server, new SecurityHostOptions { Services = services => services.AddSingleton<IKnowledgeAuditSink>(_sink) });

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task Security_relevant_actions__each_reach_the_sink_once__with_their_actor_tenant_and_target()
    {
        var administrator = await _host.AdministratorAsync();
        var owner = await _host.SignUpAsync("owner");
        var member = await _host.SignUpAsync("member");
        var team = await SecurityHost.TeamAsync(owner, "Team", (member, "viewer"));
        var dataset = (await SecurityHost.ReadAsync<JsonElement>(await owner.SendAsync(HttpMethod.Post, "/api/v1/datasets", new { name = "Audited" }, team))).GetProperty("id").GetString();

        using var created = await owner.SendAsync(HttpMethod.Post, "/api/v1/api-keys", new CreateApiKeyRequest("audited", ["datasets:read"]), team);
        var secret = (await SecurityHost.ReadAsync<CreatedApiKeyResponse>(created)).Secret;
        (await owner.SendAsync(HttpMethod.Post, $"/api/v1/datasets/{dataset}/grants", new ResourceGrantRequest("user", member.User.ToString(), "editor"), team)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await administrator.SendAsync(HttpMethod.Put, $"/api/v1/admin/settings/{ApiSettings.ManagementPerMinute.Name}", new { value = 900 })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var key = await _sink.WaitForAsync(record => record.Action == "api_key.create", cancellationToken: Cancellation);
        var grant = await _sink.WaitForAsync(record => record.Action == "resource.grant", cancellationToken: Cancellation);
        var setting = await _sink.WaitForAsync(record => record.Action == "setting.change", cancellationToken: Cancellation);

        grant.Should().BeEquivalentTo(new { Outcome = KnowledgeAuditRecord.Success, Tenant = (PrismRag.SharedKernel.Ids.WorkspaceId?)team, ActorId = owner.User.ToString(), TargetKind = "dataset", TargetId = dataset }, options => options.ExcludingMissingMembers());
        key.Tenant.Should().Be(team);
        setting.TargetId.Should().Be(ApiSettings.ManagementPerMinute.Name);
        _sink.Records.Count(record => record.Action == "resource.grant").Should().Be(1, "a change is audited once");
        JsonSerializer.Serialize(_sink.Records).Should().NotContain(secret, "no secret reaches the audit sink");
    }

    [Fact]
    public async Task A_sink_that_is_down__loses_nothing__as_the_outbox_delivers_once_it_is_back()
    {
        var owner = await _host.SignUpAsync("owner");
        _sink.Failing = true;
        (await owner.SendAsync(HttpMethod.Post, "/api/v1/api-keys", new CreateApiKeyRequest("while down", ["datasets:read"]))).StatusCode.Should().Be(HttpStatusCode.Created);
        await Task.Delay(TimeSpan.FromSeconds(2), Cancellation);
        _sink.Records.Should().NotContain(record => record.Action == "api_key.create" && record.ActorId == owner.User.ToString());

        _sink.Failing = false;

        await _sink.WaitForAsync(record => record.Action == "api_key.create" && record.ActorId == owner.User.ToString(), TimeSpan.FromMinutes(1), Cancellation);
    }
}
