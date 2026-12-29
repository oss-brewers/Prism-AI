using System.Net;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Operations;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Platform.Tests;

/// <summary>
/// The limits of a tenant (L09, section 7; C6.5) through the whole API host: each limit, without a row of the tenant's own
/// in <c>quotas</c>, takes the default of <c>Prism:Rag:Limits</c>, or the platform's runtime setting where the
/// configuration has none; with a row, the row's; <c>PUT /admin/tenants/{tenant}/limits</c> replaces the rows, so a kind
/// it leaves out takes the default again; and a create past a limit is refused until a row raises it.
/// </summary>
[Trait("Category", "Integration")]
[Collection(PlatformDatabaseCollection.Name)]
public sealed class LimitTests(PostgresFixture server) : IAsyncLifetime
{
    private static readonly IReadOnlyDictionary<QuotaKind, long> _configured = new Dictionary<QuotaKind, long>
    {
        [QuotaKind.Documents] = 100,
        [QuotaKind.Storage] = 1_000_000,
        [QuotaKind.Chunks] = 5_000,
        [QuotaKind.ConcurrentIngestion] = 4,
        [QuotaKind.Datasets] = 1,
    };

    private const long RuntimeMemories = 7;

    private DataLifecycleApi _api = null!;
    private ApiUser _administrator = null!;

    public async ValueTask InitializeAsync()
    {
        _api = await DataLifecycleApi.StartAsync(
            server,
            workers: false,
            new Dictionary<string, string?>
            {
                ["Prism:Rag:Limits:Documents"] = "100",
                ["Prism:Rag:Limits:StorageBytes"] = "1000000",
                ["Prism:Rag:Limits:Chunks"] = "5000",
                ["Prism:Rag:Limits:ConcurrentIngestion"] = "4",
                ["Prism:Rag:Limits:Datasets"] = "1",
            });
        _administrator = await _api.AdministratorAsync();
        (await _administrator.Browser.SendAsync(HttpMethod.Put, $"/api/v1/admin/settings/{QuotaSettings.Memories.Name}", new { value = RuntimeMemories }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task Each_limit__without_a_stored_row_takes_the_default__with_one_takes_the_row__and_a_kind_left_out_takes_the_default_again()
    {
        var owner = await _api.SignUpAsync("Owner");
        var tenant = await DataLifecycleApi.TeamAsync(owner, "Limited");
        var limits = _api.Services.GetRequiredService<ITenantLimits>();

        var defaults = await limits.ListAsync(tenant, TestContext.Current.CancellationToken);
        var replaced = await ReplaceAsync(tenant, new { documents = 11, storageBytes = 12, chunks = 13, concurrentIngestion = 14, datasets = 15, memories = 16 });
        var stored = await limits.ListAsync(tenant, TestContext.Current.CancellationToken);
        var partly = await ReplaceAsync(tenant, new { documents = 21 });
        var afterPartly = await limits.ListAsync(tenant, TestContext.Current.CancellationToken);

        foreach (var kind in QuotaKinds.All)
        {
            var name = QuotaKinds.Name(kind);
            var fallback = _configured.TryGetValue(kind, out var configured) ? configured : RuntimeMemories;
            defaults.Single(limit => limit.Kind == kind).Should().Be(new TenantLimit(kind, fallback, false), $"{name} without a row takes the default");
            stored.Single(limit => limit.Kind == kind).Should().Be(new TenantLimit(kind, Stored(kind), true), $"{name} with a row takes the row's");
            replaced.Quotas.Single(quota => quota.Kind == name).Should().BeEquivalentTo(new { HardLimit = (long?)Stored(kind), Overridden = true }, $"the response shows {name}'s stored limit");
            var expected = kind == QuotaKind.Documents ? new TenantLimit(kind, 21, true) : new TenantLimit(kind, fallback, false);
            afterPartly.Single(limit => limit.Kind == kind).Should().Be(expected, $"a replacement that leaves {name} out takes the default for it again");
            partly.Quotas.Single(quota => quota.Kind == name).Overridden.Should().Be(kind == QuotaKind.Documents);
        }
    }

    [Fact]
    public async Task A_create_past_a_limit__is_refused__until_a_stored_row_raises_it()
    {
        var owner = await _api.SignUpAsync("Owner");
        var tenant = await DataLifecycleApi.TeamAsync(owner, "Growing");
        await DataLifecycleApi.ModelsAsync(owner, tenant);

        await DataLifecycleApi.DatasetAsync(owner, tenant, "First");
        var refused = await DataLifecycleApi.ProblemAsync(await owner.Browser.PostAsync("/api/v1/datasets", new { name = "Second", embeddingModel = DataLifecycleApi.EmbeddingModel }));
        await ReplaceAsync(tenant, new { datasets = 2 });
        await DataLifecycleApi.DatasetAsync(owner, tenant, "Second");
        var refusedAgain = await DataLifecycleApi.ProblemAsync(await owner.Browser.PostAsync("/api/v1/datasets", new { name = "Third", embeddingModel = DataLifecycleApi.EmbeddingModel }));

        (refused.Status, refused.Code).Should().Be((HttpStatusCode.TooManyRequests, QuotaErrorCodes.Exceeded), "the configured default allows one dataset");
        (refusedAgain.Status, refusedAgain.Code).Should().Be((HttpStatusCode.TooManyRequests, QuotaErrorCodes.Exceeded), "the stored row allows two");
    }

    [Fact]
    public async Task Limits__are_replaced_only_by_an_operator__and_a_negative_one_is_refused()
    {
        var owner = await _api.SignUpAsync("Owner");
        var tenant = await DataLifecycleApi.TeamAsync(owner, "Guarded");
        owner.Browser.Workspace = tenant;

        var byOwner = await owner.Browser.SendAsync(HttpMethod.Put, $"/api/v1/admin/tenants/{tenant}/limits", new { datasets = 100 });
        var negative = await DataLifecycleApi.ProblemAsync(await _administrator.Browser.SendAsync(HttpMethod.Put, $"/api/v1/admin/tenants/{tenant}/limits", new { documents = -1 }));

        byOwner.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (negative.Status, negative.Code).Should().Be((HttpStatusCode.BadRequest, QuotaErrorCodes.Invalid));
    }

    private static long Stored(QuotaKind kind) => kind switch
    {
        QuotaKind.Documents => 11,
        QuotaKind.Storage => 12,
        QuotaKind.Chunks => 13,
        QuotaKind.ConcurrentIngestion => 14,
        QuotaKind.Datasets => 15,
        _ => 16,
    };

    private async Task<TenantQuotasResponse> ReplaceAsync(TenantId tenant, object limits) =>
        await DataLifecycleApi.ReadAsync<TenantQuotasResponse>(await _administrator.Browser.SendAsync(HttpMethod.Put, $"/api/v1/admin/tenants/{tenant}/limits", limits));
}
