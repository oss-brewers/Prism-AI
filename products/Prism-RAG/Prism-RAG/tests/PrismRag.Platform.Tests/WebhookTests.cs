using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Security;
using PrismRag.AI.Runs;
using PrismRag.Connectors.Contracts;
using PrismRag.Conversations.Contracts;
using PrismRag.Infrastructure.Http;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Ingestion.Contracts;
using PrismRag.Knowledge.Contracts;
using PrismRag.Platform.Application;
using PrismRag.Platform.Contracts;
using PrismRag.Platform.Domain;
using PrismRag.Platform.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Plugins;

namespace PrismRag.Platform.Tests;

/// <summary>An address that takes webhook deliveries: what it received, and the answers it is told to give first.</summary>
internal sealed class WebhookReceiver : IAsyncDisposable
{
    private WebApplication? _app;

    public ConcurrentQueue<(IHeaderDictionary Headers, string Body)> Received { get; } = new();

    public ConcurrentQueue<int> Answers { get; } = new();

    public Uri Address { get; private set; } = new("http://127.0.0.1/");

    public async Task StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        _app = builder.Build();
        _app.MapPost("/hook", async (HttpContext context) =>
        {
            using var reader = new StreamReader(context.Request.Body);
            Received.Enqueue((new HeaderDictionary(context.Request.Headers.ToDictionary(header => header.Key, header => header.Value)), await reader.ReadToEndAsync(context.RequestAborted)));
            return Results.StatusCode(Answers.TryDequeue(out var answer) ? answer : StatusCodes.Status204NoContent);
        });
        await _app.StartAsync();
        Address = new Uri(_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/') + "/hook");
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
    }
}

/// <summary>The Platform module with what webhooks need: a secret store, the guarded client allowed to reach this host, and a workspace.</summary>
internal sealed class WebhookHarness : IAsyncDisposable
{
    private readonly PlatformHarness _platform;

    private WebhookHarness(PlatformHarness platform) => _platform = platform;

    public WorkspaceId Workspace { get; } = WorkspaceId.New();

    public UserId User { get; } = UserId.New();

    public PlatformHarness Platform => _platform;

    public static async Task<WebhookHarness> CreateAsync(PostgresFixture server)
    {
        var database = await PlatformHarness.MigratedDatabaseAsync(server);
        return new WebhookHarness(PlatformHarness.ForDatabase(database, services =>
        {
            services.AddSingleton<ISecretStore, InMemorySecretStore>();
            services.AddGuardedHttp(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [$"{OutboundHttpOptions.Section}:AllowPrivateNetworks"] = "true" }).Build());
        }));
    }

    /// <summary>Runs work with the services of a scope in the workspace, as its owner.</summary>
    public async Task<T> InWorkspaceAsync<T>(Func<IServiceProvider, Task<T>> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        using (WorkspaceScope.Begin(Workspace, User, WorkspaceRole.Owner))
        {
            await using var scope = _platform.Services.CreateAsyncScope();
            return await work(scope.ServiceProvider);
        }
    }

    public Task<CreatedWebhookSubscriptionDto> SubscribeAsync(Uri address, params string[] events) =>
        InWorkspaceAsync(async services => (await services.GetRequiredService<WebhookService>().CreateAsync(new WebhookSubscriptionRequest("Ops", address.ToString(), events), TestContext.Current.CancellationToken)).Value);

    /// <summary>Publishes an event as its consumer would, saving the deliveries; how many subscriptions it reached.</summary>
    public Task<int> PublishAsync(string type, object data) =>
        InWorkspaceAsync(async services =>
        {
            var reached = await services.GetRequiredService<WebhookPublisher>().PublishAsync(Workspace, type, $"evt-{IdFactory.System.NewGuid():N}", _platform.Time.GetUtcNow(), data, TestContext.Current.CancellationToken);
            await services.GetRequiredService<PlatformDbContext>().SaveChangesAsync(TestContext.Current.CancellationToken);
            return reached;
        });

    /// <summary>
    /// Hands a module's integration event to its consumer as the inbox would: written to JSON by the outbox and read back
    /// as the consumer's own record of it, which must keep to the module's contract; saving what it changed.
    /// </summary>
    public Task HandleAsync<TContract, TEvent, THandler>(TContract published)
        where TContract : IIntegrationEventPayload
        where TEvent : IIntegrationEventPayload
        where THandler : IIntegrationEventHandler<TEvent> =>
        InWorkspaceAsync(async services =>
        {
            TEvent.EventType.Should().Be(TContract.EventType);
            var integrationEvent = JsonSerializer.Deserialize<TEvent>(JsonSerializer.Serialize(published, OutboxJson.Options), OutboxJson.Options)!;
            var handler = ActivatorUtilities.CreateInstance<THandler>(services);
            (await handler.HandleAsync(integrationEvent, new IntegrationEventContext($"msg-{IdFactory.System.NewGuid():N}", _platform.Time.GetUtcNow(), Workspace), TestContext.Current.CancellationToken)).IsSuccess.Should().BeTrue();
            await services.GetRequiredService<PlatformDbContext>().SaveChangesAsync(TestContext.Current.CancellationToken);
            return true;
        });

    public Task<List<WebhookDelivery>> DeliveriesAsync() =>
        InWorkspaceAsync(async services => await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(services.GetRequiredService<PlatformDbContext>().WebhookDeliveries, TestContext.Current.CancellationToken));

    /// <summary>Makes the next attempt of a delivery, as a worker of the webhooks queue would.</summary>
    public Task DeliverAsync(Guid delivery) =>
        InWorkspaceAsync(async services =>
        {
            var envelope = new JobEnvelope { JobId = IdFactory.System.NewGuid().ToString("N"), Queue = WebhookDeliveryJob.Queue, JobType = WebhookDeliveryJob.JobType, Workspace = Workspace, Routing = new Dictionary<string, string>(StringComparer.Ordinal) { ["delivery"] = delivery.ToString() } };
            var handler = ActivatorUtilities.CreateInstance<WebhookDeliveryJobHandler>(services);
            return await handler.HandleAsync(WebhookDeliveryJob.FromEnvelope(envelope), new JobContext(envelope, 1, 3), TestContext.Current.CancellationToken);
        });

    public ValueTask DisposeAsync() => _platform.DisposeAsync();
}

/// <summary>
/// Outbound webhooks (WP-8.9, FR-API-040): a subscription's secret shown once; deliveries signed so that the receiver
/// can verify them; 5xx tried again with a growing wait, given up after 24 hours; another answer failing at once;
/// delivered again on request; and an address on a private network refused.
/// </summary>
[Trait("Category", "Component")]
[Collection(PlatformDatabaseCollection.Name)]
public sealed class WebhookSubscriptionTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_delivery__is_signed_with_the_subscription_s_secret__with_its_event_in_the_body_and_headers()
    {
        await using var receiver = new WebhookReceiver();
        await receiver.StartAsync();
        await using var harness = await WebhookHarness.CreateAsync(server);
        var created = await harness.SubscribeAsync(receiver.Address, WebhookEventTypes.DocumentFailed);

        var reached = await harness.PublishAsync(WebhookEventTypes.DocumentFailed, new { documentId = "d1" });
        var ignored = await harness.PublishAsync(WebhookEventTypes.DocumentIngested, new { documentId = "d2" });
        var delivery = (await harness.DeliveriesAsync()).Single();
        await harness.DeliverAsync(delivery.Id);

        (reached, ignored).Should().Be((1, 0));
        var (headers, body) = receiver.Received.Should().ContainSingle().Subject;
        var signature = headers[WebhookDeliveryJobHandler.SignatureHeader].ToString();
        var stamp = long.Parse(signature.Split(',')[0][2..], System.Globalization.CultureInfo.InvariantCulture);
        signature.Should().Be(WebhookDeliveryJobHandler.Signature(created.Secret, stamp, body));
        (headers["X-PrismRag-Event"].ToString(), headers["X-PrismRag-Delivery"].ToString()).Should().Be((WebhookEventTypes.DocumentFailed, delivery.Id.ToString()));
        var json = JsonDocument.Parse(body).RootElement;
        (json.GetProperty("type").GetString(), json.GetProperty("workspaceId").GetString(), json.GetProperty("data").GetProperty("documentId").GetString(), json.GetProperty("id").GetString())
            .Should().Be((WebhookEventTypes.DocumentFailed, harness.Workspace.ToString(), "d1", delivery.EventId));
        (await harness.DeliveriesAsync()).Single().Status.Should().Be(DeliveryStatuses.Succeeded);
    }

    [Fact]
    public async Task A_5xx__is_tried_again_with_a_growing_wait__and_given_up_after_24_hours()
    {
        await using var receiver = new WebhookReceiver();
        await receiver.StartAsync();
        await using var harness = await WebhookHarness.CreateAsync(server);
        await harness.SubscribeAsync(receiver.Address, WebhookEventTypes.RunFailed);
        await harness.PublishAsync(WebhookEventTypes.RunFailed, new { runId = "r1" });
        var id = (await harness.DeliveriesAsync()).Single().Id;

        receiver.Answers.Enqueue(503);
        receiver.Answers.Enqueue(500);
        await harness.DeliverAsync(id);
        var first = (await harness.DeliveriesAsync()).Single();
        await harness.DeliverAsync(id);
        await harness.DeliverAsync(id);
        var second = (await harness.DeliveriesAsync()).Single();

        (first.Status, first.Attempts, first.LastStatusCode, first.NextAttemptAt).Should().Be((DeliveryStatuses.Pending, 1, 503, harness.Platform.Time.GetUtcNow().AddMinutes(1)));
        (second.Status, second.Attempts).Should().Be((DeliveryStatuses.Succeeded, 3));
        WebhookDelivery.WaitAfter(2).Should().Be(TimeSpan.FromMinutes(2));
        WebhookDelivery.WaitAfter(9).Should().Be(TimeSpan.FromHours(1));

        await harness.PublishAsync(WebhookEventTypes.RunFailed, new { runId = "r2" });
        var late = (await harness.DeliveriesAsync()).Single(delivery => delivery.Status == DeliveryStatuses.Pending).Id;
        harness.Platform.Time.Advance(TimeSpan.FromHours(23.99));
        receiver.Answers.Enqueue(500);
        await harness.DeliverAsync(late);

        var givenUp = (await harness.DeliveriesAsync()).Single(delivery => delivery.Id == late);
        (givenUp.Status, givenUp.NextAttemptAt).Should().Be((DeliveryStatuses.Failed, (DateTimeOffset?)null));
    }

    [Fact]
    public async Task Another_answer__fails_at_once__and_a_failed_delivery_is_delivered_again_on_request()
    {
        await using var receiver = new WebhookReceiver();
        await receiver.StartAsync();
        await using var harness = await WebhookHarness.CreateAsync(server);
        var created = await harness.SubscribeAsync(receiver.Address, WebhookEventTypes.SyncCompleted);
        await harness.PublishAsync(WebhookEventTypes.SyncCompleted, new { linkId = "l1" });
        var id = (await harness.DeliveriesAsync()).Single().Id;
        receiver.Answers.Enqueue(404);

        await harness.DeliverAsync(id);
        var failed = (await harness.DeliveriesAsync()).Single();
        var redelivered = await harness.InWorkspaceAsync(async services => await services.GetRequiredService<WebhookService>().RedeliverAsync(created.Subscription.Id, id, Cancellation));
        await harness.DeliverAsync(id);
        var listed = await harness.InWorkspaceAsync(async services => await services.GetRequiredService<WebhookService>().DeliveriesAsync(created.Subscription.Id, Cancellation));

        (failed.Status, failed.Attempts, failed.LastStatusCode).Should().Be((DeliveryStatuses.Failed, 1, 404));
        redelivered.Value.Status.Should().Be(DeliveryStatuses.Pending);
        listed.Value.Should().ContainSingle().Which.Status.Should().Be(DeliveryStatuses.Succeeded);
        receiver.Received.Should().HaveCount(2);
    }

    [Fact]
    public async Task An_unreachable_address__is_tried_again__a_turned_off_subscription_s_delivery_fails_unsent__and_a_finished_one_is_left()
    {
        await using var receiver = new WebhookReceiver();
        await receiver.StartAsync();
        await using var harness = await WebhookHarness.CreateAsync(server);
        var closed = await harness.SubscribeAsync(new Uri("http://127.0.0.1:1/hook"), WebhookEventTypes.RunFailed);
        var open = await harness.SubscribeAsync(receiver.Address, WebhookEventTypes.SyncCompleted);
        await harness.PublishAsync(WebhookEventTypes.RunFailed, new { runId = "r1" });
        await harness.PublishAsync(WebhookEventTypes.SyncCompleted, new { linkId = "l1" });
        var deliveries = await harness.DeliveriesAsync();
        var unreachable = deliveries.Single(delivery => delivery.SubscriptionId == closed.Subscription.Id).Id;
        var turnedOff = deliveries.Single(delivery => delivery.SubscriptionId == open.Subscription.Id).Id;

        await harness.DeliverAsync(unreachable);
        await harness.InWorkspaceAsync(async services => await services.GetRequiredService<WebhookService>().UpdateAsync(open.Subscription.Id, new WebhookSubscriptionRequest("Ops", receiver.Address.ToString(), [WebhookEventTypes.SyncCompleted]) { Enabled = false }, Cancellation));
        await harness.DeliverAsync(turnedOff);
        await harness.DeliverAsync(turnedOff);
        var after = await harness.DeliveriesAsync();

        var retried = after.Single(delivery => delivery.Id == unreachable);
        (retried.Status, retried.Attempts, retried.LastStatusCode).Should().Be((DeliveryStatuses.Pending, 1, (int?)null));
        retried.LastError.Should().StartWith("The address could not be reached");
        retried.NextAttemptAt.Should().NotBeNull("an address that cannot be reached is tried again");
        var unsent = after.Single(delivery => delivery.Id == turnedOff);
        (unsent.Status, unsent.Attempts, unsent.LastError).Should().Be((DeliveryStatuses.Failed, 1, "The subscription was turned off or deleted."));
        receiver.Received.Should().BeEmpty("nothing is sent for a turned-off subscription, and a failed delivery is not attempted again by itself");
    }

    [Theory]
    [InlineData("", "https://hooks.example/a", "run.failed", "name")]
    [InlineData("long", "https://hooks.example/a", "run.failed", "name")]
    [InlineData("Ops", "not an address", "run.failed", "address")]
    [InlineData("Ops", "long", "run.failed", "address")]
    [InlineData("Ops", "https://127.0.0.1/hook", "run.failed", "address")]
    [InlineData("Ops", "https://hooks.example/a", "", "events")]
    public void A_subscription_request__names_each_field_that_is_wrong(string name, string address, string events, string field)
    {
        var request = new WebhookSubscriptionRequest(
            name == "long" ? new string('n', WebhookSubscription.MaximumNameLength + 1) : name,
            address == "long" ? "https://hooks.example/" + new string('a', WebhookSubscription.MaximumUrlLength) : address,
            events.Length == 0 ? [] : [events]);

        var checkedRequest = WebhookSubscription.Check(request, allowPrivate: false);

        checkedRequest.Error.Should().BeOfType<ValidationError>().Which.Errors.Keys.Should().Equal(field);
    }

    [Fact]
    public async Task The_secret__is_shown_once__a_private_address_is_refused__and_a_subscription_is_changed_and_deleted()
    {
        await using var harness = await WebhookHarness.CreateAsync(server);
        var created = await harness.SubscribeAsync(new Uri("https://hooks.example/prismrag"), WebhookEventTypes.All.ToArray());

        var (listed, privateAddress, plainHttp, unknownEvent, changed, deleted, gone) = await harness.InWorkspaceAsync(async services =>
        {
            var service = services.GetRequiredService<WebhookService>();
            var guarded = ActivatorUtilities.CreateInstance<WebhookService>(services, Options.Create(new OutboundHttpOptions()));
            return (
                await service.ListAsync(Cancellation),
                await guarded.CreateAsync(new WebhookSubscriptionRequest("Inside", "https://10.0.0.5/hook", [WebhookEventTypes.RunFailed]), Cancellation),
                await guarded.CreateAsync(new WebhookSubscriptionRequest("Plain", "http://hooks.example/hook", [WebhookEventTypes.RunFailed]), Cancellation),
                await service.CreateAsync(new WebhookSubscriptionRequest("Odd", "https://hooks.example/hook", ["document.renamed"]), Cancellation),
                await service.UpdateAsync(created.Subscription.Id, new WebhookSubscriptionRequest("Ops team", "https://hooks.example/v2", [WebhookEventTypes.RunFailed]) { Enabled = false }, Cancellation),
                await service.DeleteAsync(created.Subscription.Id, Cancellation),
                await service.GetAsync(created.Subscription.Id, Cancellation));
        });

        created.Secret.Should().MatchRegex("^[0-9a-f]{64}$");
        JsonSerializer.Serialize(listed).Should().NotContain(created.Secret);
        privateAddress.Error.Code.Should().Be(WebhookErrors.Invalid);
        plainHttp.IsFailure.Should().BeTrue();
        unknownEvent.IsFailure.Should().BeTrue();
        (changed.Value.Name, changed.Value.Enabled, changed.Value.Events).Should().BeEquivalentTo(("Ops team", false, new[] { WebhookEventTypes.RunFailed }));
        deleted.IsSuccess.Should().BeTrue();
        gone.Error.Code.Should().Be(WebhookErrors.NotFound);
    }
}

/// <summary>Each event a subscription can choose (WP-8.9): the integration event it comes from, and the data it carries.</summary>
[Trait("Category", "Component")]
[Collection(PlatformDatabaseCollection.Name)]
public sealed class WebhookEventCoverageTests(PostgresFixture server)
{
    [Fact]
    public async Task Each_event_type__is_delivered_with_its_documented_data()
    {
        await using var harness = await WebhookHarness.CreateAsync(server);
        await harness.SubscribeAsync(new Uri("https://hooks.example/all"), WebhookEventTypes.All.ToArray());
        var workspace = harness.Workspace;
        var dataset = DatasetId.New();
        var document = DocumentId.New();
        var run = RunId.New();

        await harness.HandleAsync<DocumentIngested, IngestedDocument, DocumentIngestedWebhooks>(new DocumentIngested(workspace, dataset, document, Guid.Empty, 2));
        await harness.HandleAsync<DocumentIngestionFailed, FailedDocument, DocumentFailedWebhooks>(new DocumentIngestionFailed(workspace, dataset, document, Guid.Empty, "parse", "The file is damaged."));
        await harness.HandleAsync<DatasetDeleted, DeletedDataset, DatasetDeletedWebhooks>(new DatasetDeleted(dataset, workspace));
        await harness.HandleAsync<SyncCompleted, EndedSync, SyncWebhooks>(new SyncCompleted(workspace, Guid.Empty, Guid.Empty, dataset, Guid.Empty, "sync", "succeeded", new SyncCounters(1, 0, 0, 0, 0), null));
        await harness.HandleAsync<SyncCompleted, EndedSync, SyncWebhooks>(new SyncCompleted(workspace, Guid.Empty, Guid.Empty, dataset, Guid.Empty, "sync", "failed", new SyncCounters(0, 0, 0, 0, 1), "The source refused the credential."));
        await harness.HandleAsync<SyncCompleted, EndedSync, SyncWebhooks>(new SyncCompleted(workspace, Guid.Empty, Guid.Empty, dataset, Guid.Empty, "sync", "throttled", new SyncCounters(0, 0, 0, 0, 0), null));
        await harness.HandleAsync<RunCompleted, EndedRun, RunWebhooks>(new RunCompleted(run, workspace, RunKind.Agent, "agent-1", RunStatus.Succeeded));
        await harness.HandleAsync<RunCompleted, EndedRun, RunWebhooks>(new RunCompleted(run, workspace, RunKind.Pipeline, "pipeline-1", RunStatus.Failed));
        await harness.HandleAsync<RunCompleted, EndedRun, RunWebhooks>(new RunCompleted(run, workspace, RunKind.Agent, "agent-1", RunStatus.Cancelled));
        await harness.HandleAsync<RunSuspended, SuspendedRun, RunSuspendedWebhooks>(new RunSuspended(run, workspace, RunKind.Agent, "agent-1"));
        await harness.HandleAsync<MessageFeedbackGiven, GivenFeedback, FeedbackWebhooks>(new MessageFeedbackGiven(workspace, AssistantId.New(), ConversationId.New(), Guid.Empty, harness.User, -1, "Wrong policy."));

        var deliveries = await harness.DeliveriesAsync();
        var data = deliveries.ToDictionary(delivery => delivery.EventType, delivery => JsonDocument.Parse(delivery.Body).RootElement.GetProperty("data"));

        deliveries.Select(delivery => delivery.EventType).Should().BeEquivalentTo(WebhookEventTypes.All, "a throttled sync and a cancelled run are none of them");
        data[WebhookEventTypes.DocumentIngested].GetProperty("generation").GetInt32().Should().Be(2);
        data[WebhookEventTypes.DocumentFailed].GetProperty("error").GetString().Should().Be("The file is damaged.");
        data[WebhookEventTypes.DatasetDeleted].GetProperty("datasetId").GetString().Should().Be(dataset.ToString());
        data[WebhookEventTypes.SyncCompleted].GetProperty("counters").GetProperty("added").GetInt32().Should().Be(1);
        data[WebhookEventTypes.SyncFailed].GetProperty("error").GetString().Should().Contain("credential");
        (data[WebhookEventTypes.RunCompleted].GetProperty("kind").GetString(), data[WebhookEventTypes.RunFailed].GetProperty("kind").GetString()).Should().Be(("agent", "pipeline"));
        data[WebhookEventTypes.RunSuspended].GetProperty("status").GetString().Should().Be("suspended");
        (data[WebhookEventTypes.MessageFeedback].GetProperty("rating").GetInt32(), data[WebhookEventTypes.MessageFeedback].GetProperty("comment").GetString()).Should().Be((-1, "Wrong policy."));
    }
}

/// <summary>
/// Outbound webhook targets against the SSRF set (WP-8.11, NFR-SEC-010): a subscription to a loopback, private,
/// link-local or encoded address is refused when it is made, whatever form the address is written in.
/// </summary>
[Trait("Category", "Security")]
[Collection(PlatformDatabaseCollection.Name)]
public sealed class SsrfWebhookTargetTests(PostgresFixture server)
{
    public static TheoryData<string> Forbidden =>
    [
        "https://127.0.0.1/hook", "https://localhost/hook", "https://[::1]/hook", "https://10.0.0.5/hook", "https://192.168.1.1/hook", "https://172.16.0.1/hook",
        "https://169.254.169.254/latest/meta-data/", "https://2130706433/hook", "https://0x7f.0.0.1/hook", "https://127.1/hook", "https://[::ffff:127.0.0.1]/hook",
    ];

    [Theory]
    [MemberData(nameof(Forbidden))]
    public async Task A_subscription_to_a_private_address__is_refused(string address)
    {
        await using var harness = await WebhookHarness.CreateAsync(server);

        var created = await harness.InWorkspaceAsync(services => ActivatorUtilities.CreateInstance<WebhookService>(services, Options.Create(new OutboundHttpOptions()))
            .CreateAsync(new WebhookSubscriptionRequest("Inside", address, [WebhookEventTypes.RunFailed]), TestContext.Current.CancellationToken));

        created.IsFailure.Should().BeTrue($"{address} is not a public address");
        created.Error.Code.Should().Be(WebhookErrors.Invalid);
    }
}
