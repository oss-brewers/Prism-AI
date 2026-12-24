using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Prism.Agents.Audit;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Gateway.Hosting;

namespace Prism.Agents.Server.Tests;

/// <summary>Lifecycle deliveries (design 11, section 9; SYS-FUNC-126): the server package's optional handler posts each lifecycle event of a
/// tenant's runs to the URL in the tenant's settings, through the guarded client, signed with the tenant's secret over the timestamp and the
/// body; a tenant with no URL is sent nothing; a receiver that fails or does not answer fails the delivery, which the host retries; and a
/// destination the guard refuses is audited and not retried. End to end, a run's start and end reach the receiver in order.</summary>
[Trait("Category", "Component")]
public sealed class LifecycleDeliveryTests
{
    private const string Secret = "whsec-0123456789abcdef";
    private static readonly Uri Receiver = new("https://hooks.acme.example/runs");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(ServiceProvider Services, Receiving Web, IAuditWriter Audit)> ServicesAsync(LifecycleDeliverySettings? deliveries,
        Func<HttpRequestMessage, HttpResponseMessage>? answer = null)
    {
        var web = new Receiving(answer);
        var audit = Substitute.For<IAuditWriter>();
        var services = new ServiceCollection();
        services.AddPrismAgents(o => o.Tenancy.SingleTenant(ServerRig.Acme.Value));
        services.AddSingleton<IGuardedHttpClientFactory>(web);
        services.AddSingleton<ISecretProvider>(new Secrets());
        services.AddSingleton(audit);
        services.AddPrismAgentsLifecycleDeliveries(TimeSpan.FromSeconds(5));
        var provider = services.BuildServiceProvider();
        var tenants = provider.GetRequiredService<ITenantStore>();
        await tenants.CreateAsync(ServerRig.Acme, new NewTenant { CreatedAt = DateTimeOffset.UtcNow }, Ct);
        if (deliveries is not null)
        {
            await tenants.WriteSettingsAsync(ServerRig.Acme, new TenantSettings { LifecycleDeliveries = deliveries }, 0, "operator", Ct);
        }

        return (provider, web, audit);
    }

    private static IRunLifecycleHandler Handler(IServiceProvider services) =>
        services.GetServices<IRunLifecycleHandler>().Single(h => h.GetType().Name == "LifecycleDeliveryHandler");

    private static RunLifecycleEvent Completed(RunId run) => new($"{run}:7", RunLifecycleKind.Completed, ServerRig.Acme, run, new RunEndedEvent
    {
        Run = run,
        RootRun = run,
        Agent = "support",
        At = DateTimeOffset.UnixEpoch,
        Sequence = 7,
        Status = RunStatus.Completed,
        Reason = RunEndReason.Completed,
        Usage = new UsageTotals(),
    });

    [Fact]
    public async Task Each_event_is_posted_to_the_tenants_url_signed_over_its_timestamp_and_body()
    {
        var (services, web, _) = await ServicesAsync(new LifecycleDeliverySettings { Url = Receiver, SigningSecret = "acme-webhook" });
        await using var owned = services;
        var run = RunId.New(TimeProvider.System);

        await Handler(services).HandleAsync(Completed(run), Ct);

        var delivered = web.Received.Should().ContainSingle().Subject;
        (delivered.Uri, delivered.Method, delivered.MediaType).Should().Be((Receiver, HttpMethod.Post, "application/json"));
        delivered.Headers[LifecycleDeliveries.DeliveryIdHeader].Should().Be($"{run}:7");
        var timestamp = delivered.Headers[LifecycleDeliveries.TimestampHeader];
        delivered.Headers[LifecycleDeliveries.SignatureHeader].Should().Be(LifecycleDeliveries.Sign(Secret, timestamp, delivered.Body), "the receiver recomputes the signature");
        using var body = JsonDocument.Parse(delivered.Body);
        (body.RootElement.GetProperty("deliveryId").GetString(), body.RootElement.GetProperty("kind").GetString(), body.RootElement.GetProperty("tenant").GetString(),
            body.RootElement.GetProperty("run").GetString()).Should().Be(($"{run}:7", "completed", "acme", run.ToString()));
        body.RootElement.GetProperty("event").GetProperty("status").GetString().Should().Be("completed");
        web.Purposes.Should().OnlyContain(p => p == LifecycleDeliveries.ClientPurpose, "the client is the guarded factory's");
    }

    [Fact]
    public async Task A_tenant_with_no_url_or_no_signing_secret_is_sent_nothing()
    {
        var (none, web, _) = await ServicesAsync(null);
        await using var ownedNone = none;
        await Handler(none).HandleAsync(Completed(RunId.New(TimeProvider.System)), Ct);
        web.Received.Should().BeEmpty();

        var (unsigned, unsignedWeb, _) = await ServicesAsync(new LifecycleDeliverySettings { Url = Receiver });
        await using var ownedUnsigned = unsigned;
        await Handler(unsigned).HandleAsync(Completed(RunId.New(TimeProvider.System)), Ct);
        unsignedWeb.Received.Should().BeEmpty("a delivery is never sent unsigned");
    }

    [Fact]
    public async Task A_receiver_that_fails_fails_the_delivery_so_that_the_host_retries_it()
    {
        var (services, _, _) = await ServicesAsync(new LifecycleDeliverySettings { Url = Receiver, SigningSecret = "acme-webhook" },
            r => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { RequestMessage = r });
        await using var owned = services;

        var deliver = async () => await Handler(services).HandleAsync(Completed(RunId.New(TimeProvider.System)), Ct);

        await deliver.Should().ThrowAsync<HttpRequestException>();
    }

    [Fact]
    public async Task A_destination_the_guard_refuses_is_audited_in_the_tenants_chain_and_not_retried()
    {
        var (services, _, audit) = await ServicesAsync(new LifecycleDeliverySettings { Url = new Uri("https://10.0.0.5/hook"), SigningSecret = "acme-webhook" },
            _ => throw new OutboundBlockedException(OutboundBlockReason.Address, "10.0.0.5", "The address is not public."));
        await using var owned = services;

        await Handler(services).HandleAsync(Completed(RunId.New(TimeProvider.System)), Ct);

        await audit.Received(1).WriteAsync(ServerRig.Acme, Arg.Is<AuditRecordDraft>(d => d.Action == AuditActions.OutboundBlocked && d.Outcome == AuditOutcomes.Denied
            && d.TargetKind == "lifecycle_delivery" && d.Details["host"] == "10.0.0.5"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_runs_start_and_end_reach_the_receiver_in_order()
    {
        var web = new Receiving(null);
        await using var rig = await ServerRig.StartAsync(services: s =>
        {
            s.AddSingleton<IGuardedHttpClientFactory>(web);
            s.AddSingleton<ISecretProvider>(new Secrets());
            s.AddPrismAgentsLifecycleDeliveries();
        });
        var tenants = rig.Services.GetRequiredService<ITenantStore>();
        if (await tenants.GetAsync(ServerRig.Acme, Ct) is null)
        {
            await tenants.CreateAsync(ServerRig.Acme, new NewTenant { CreatedAt = DateTimeOffset.UtcNow }, Ct);
        }

        var version = (await tenants.GetAsync(ServerRig.Acme, Ct))!.SettingsVersion;
        await tenants.WriteSettingsAsync(ServerRig.Acme, new TenantSettings { LifecycleDeliveries = new LifecycleDeliverySettings { Url = Receiver, SigningSecret = "acme-webhook" } },
            version, "operator", Ct);

        var result = await rig.Services.GetRequiredService<IAgentRunner>().RunAsync(new RunRequest
        {
            Agent = "support",
            Tenant = ServerRig.Acme,
            Input = [new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User, "Where is my order?")],
        }, Ct);

        result.Status.Should().Be(RunStatus.Completed);

        // The host tells its handlers as it emits; the end's delivery may follow the run's completion by a moment.
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(TimeSpan.FromSeconds(10));
        while (web.Received.Count < 2)
        {
            await Task.Delay(10, patience.Token);
        }

        var kinds = web.Received.Select(r => JsonDocument.Parse(r.Body).RootElement.GetProperty("kind").GetString()).ToList();
        kinds.Should().Equal("started", "completed");
    }

    private sealed record Delivered(Uri Uri, HttpMethod Method, string? MediaType, Dictionary<string, string> Headers, byte[] Body);

    private sealed class Receiving(Func<HttpRequestMessage, HttpResponseMessage>? answer) : IGuardedHttpClientFactory
    {
        public ConcurrentQueue<Delivered> Received { get; } = new();

        public Func<HttpRequestMessage, HttpResponseMessage>? Answer { get; } = answer;

        public ConcurrentQueue<string> Purposes { get; } = new();

        public OutboundHttpOptions Options { get; } = new();

        public HttpClient CreateClient(string purpose)
        {
            Purposes.Enqueue(purpose);
            return new(new Handler(this), disposeHandler: true);
        }

        private sealed class Handler(Receiving web) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (web.Answer is { } custom)
                {
                    return custom(request);
                }

                var body = await request.Content!.ReadAsByteArrayAsync(cancellationToken);
                web.Received.Enqueue(new Delivered(request.RequestUri!, request.Method, request.Content.Headers.ContentType?.MediaType,
                    request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase), body));
                return new HttpResponseMessage(HttpStatusCode.NoContent) { RequestMessage = request, Content = new StringContent(string.Empty, Encoding.UTF8) };
            }
        }

    }

    private sealed class Secrets : ISecretProvider
    {
        public ValueTask<SecretValue> GetAsync(SecretReference reference, string? tenant, CancellationToken ct) =>
            ValueTask.FromResult(reference.Name == "acme-webhook" && tenant == "acme" ? new SecretValue(Secret) : throw new InvalidOperationException("Unknown secret."));
    }
}
