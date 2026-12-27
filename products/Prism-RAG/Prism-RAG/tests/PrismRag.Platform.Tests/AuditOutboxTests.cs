using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Hosting;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Platform.Tests;

/// <summary>
/// Audit records travel through the outbox (L09, section 8; C3.5): each reaches the sink once, a tenant's in the order they
/// were recorded, and a sink that refuses is retried until it accepts.
/// </summary>
[Trait("Category", "Integration")]
[Collection(PlatformDatabaseCollection.Name)]
public sealed class AuditOutboxTests(PostgresFixture server) : IAsyncLifetime
{
    private DataLifecycleApi _api = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _api = await DataLifecycleApi.StartAsync(server, workers: false);

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task A_tenants_records__reach_the_sink_once__in_the_order_they_were_recorded()
    {
        var tenant = WorkspaceId.New();
        var recorder = _api.Services.GetRequiredService<IAuditRecorder>();

        foreach (var step in new[] { "first", "second", "third" })
        {
            await recorder.RecordAsync(Record(tenant, $"test.{step}"), Cancellation);
        }

        await _api.Audit.WaitForAsync(record => record.Action == "test.third" && record.Tenant == tenant, cancellationToken: Cancellation);
        await Task.Delay(TimeSpan.FromSeconds(1), Cancellation);
        _api.Audit.Records.Where(record => record.Tenant == tenant).Select(record => record.Action).Should().Equal("test.first", "test.second", "test.third");
    }

    [Fact]
    public async Task A_sink_that_refuses__is_retried_until_it_accepts()
    {
        var tenant = WorkspaceId.New();
        _api.Audit.Failing = true;
        await _api.Services.GetRequiredService<IAuditRecorder>().RecordAsync(Record(tenant, "test.retried"), Cancellation);
        await Task.Delay(TimeSpan.FromSeconds(2), Cancellation);
        var whileDown = _api.Audit.Records.Count(record => record.Tenant == tenant);

        _api.Audit.Failing = false;

        await _api.Audit.WaitForAsync(record => record.Action == "test.retried" && record.Tenant == tenant, TimeSpan.FromMinutes(1), Cancellation);
        whileDown.Should().Be(0);
        _api.Audit.Records.Count(record => record.Tenant == tenant).Should().Be(1);
    }

    private static KnowledgeAuditRecord Record(WorkspaceId tenant, string action) =>
        new(tenant, "system", null, action, "test", "t1", KnowledgeAuditRecord.Success, TimeProvider.System.GetUtcNow());
}
