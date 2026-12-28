using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Planes;
using Prism.Studio.Runtime.Flows;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Host.Tests;

/// <summary>The domain events of each active workspace reach its waiting flows (T7.3's wait-event; T9.4): one subscription of all topics for each
/// active workspace, in one group across the runtime, whose events go through <see cref="IFlowEvents"/>; a workspace that is no longer active is
/// left; a run plane without subscriptions, or a host without the store, subscribes nothing.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class FlowEventSubscriptionsTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Recorded : IFlowEvents
    {
        public List<(WorkspaceId Workspace, string Topic, string? Key, JsonElement Payload)> Events { get; } = [];

        public ValueTask<int> PublishAsync(WorkspaceId workspace, string topic, string? correlationKey, JsonElement payload, CancellationToken cancellationToken)
        {
            Events.Add((workspace, topic, correlationKey, payload.Clone()));
            return ValueTask.FromResult(1);
        }
    }

    private static async Task StateAsync(string owner, string workspace, string state)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "INSERT INTO prism_studio.workspaces (id, name, state, created_by, created_at, state_changed_at) VALUES (@w, @w, @s, gen_random_uuid(), now(), now()) ON CONFLICT (id) DO UPDATE SET state = EXCLUDED.state",
            connection);
        command.Parameters.AddWithValue("w", workspace);
        command.Parameters.AddWithValue("s", state);
        await command.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task Each_active_workspace_is_subscribed_once_its_events_reach_its_waits_and_one_no_longer_active_is_left()
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        await StateAsync(owner, "acme", "active");
        await StateAsync(owner, "globex", "suspended");
        await using var data = NpgsqlDataSource.Create(app);
        var runs = new FakeRunPlane();
        var events = new Recorded();
        var system = new SystemScope(new LoggingSystemScopeAuditor(NullLogger<LoggingSystemScopeAuditor>.Instance), TimeProvider.System);
        var subscriptions = new FlowEventSubscriptions(events, TimeProvider.System, NullLogger<FlowEventSubscriptions>.Instance, new StudioDataSource(data), system, runs);

        (await subscriptions.ReconcileAsync(Ct)).Should().Be(1);
        (await subscriptions.ReconcileAsync(Ct)).Should().Be(0, "a workspace is subscribed once");
        runs.Subscriptions.Should().Equal((new WorkspaceId("acme"), "#", FlowEventSubscriptions.Group));
        await runs.PublishEventAsync(new Principal(new WorkspaceId("acme"), "user:ana", PrincipalKind.User), "order.paid", "A-7", JsonSerializer.SerializeToElement(new { amount = 12 }), Ct);

        events.Events.Should().ContainSingle();
        (events.Events[0].Workspace.Value, events.Events[0].Topic, events.Events[0].Key).Should().Be(("acme", "order.paid", "A-7"));
        events.Events[0].Payload.GetProperty("amount").GetInt32().Should().Be(12);

        await StateAsync(owner, "acme", "suspended");
        (await subscriptions.ReconcileAsync(Ct)).Should().Be(0);
        subscriptions.Subscribed.Should().BeEmpty();
        runs.Subscriptions.Should().BeEmpty("a workspace no longer active is left");
        await subscriptions.StopAsync(Ct);
    }

    [Fact]
    public async Task Without_the_store_or_a_run_plane_that_delivers_events_nothing_is_subscribed()
    {
        var events = new Recorded();
        (await new FlowEventSubscriptions(events, TimeProvider.System, NullLogger<FlowEventSubscriptions>.Instance).ReconcileAsync(Ct)).Should().Be(0);
        (await new FlowEventSubscriptions(events, TimeProvider.System, NullLogger<FlowEventSubscriptions>.Instance, runs: NSubstitute.Substitute.For<IRunPlane>())
            .ReconcileAsync(Ct)).Should().Be(0);
    }
}
