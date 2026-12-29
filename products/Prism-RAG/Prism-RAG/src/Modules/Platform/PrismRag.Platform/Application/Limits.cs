using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Operations;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Platform.Domain;
using PrismRag.Platform.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Platform.Application;

/// <summary>
/// The defaults of the tenants' limits (L09, section 7), under <c>Prism:Rag:Limits</c>: what a tenant without a row of
/// its own in <c>quotas</c> may hold. A kind not configured, or configured as 0, falls back to the platform's runtime
/// setting of the kind (<c>quota.default_*</c>), whose own default is no limit.
/// </summary>
internal sealed record TenantLimitsOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Prism:Rag:Limits";

    /// <summary>The documents of a tenant's datasets.</summary>
    public long? Documents { get; init; }

    /// <summary>The bytes of a tenant's stored content.</summary>
    public long? StorageBytes { get; init; }

    /// <summary>The chunks of a tenant's documents' active generations.</summary>
    public long? Chunks { get; init; }

    /// <summary>The ingestion runs of a tenant queued or running at once.</summary>
    public long? ConcurrentIngestion { get; init; }

    /// <summary>A tenant's datasets.</summary>
    public long? Datasets { get; init; }

    /// <summary>A tenant's memories.</summary>
    public long? Memories { get; init; }

    /// <summary>The default of a kind, when one is configured.</summary>
    public long? DefaultFor(QuotaKind kind) => (kind switch
    {
        QuotaKind.Storage => StorageBytes,
        QuotaKind.Documents => Documents,
        QuotaKind.Chunks => Chunks,
        QuotaKind.Datasets => Datasets,
        QuotaKind.Memories => Memories,
        _ => ConcurrentIngestion,
    }) is > 0 and var value ? value : null;
}

/// <summary>
/// The limits of tenants (L09, section 7; C6.5): a tenant's own, from its row of the kind in <c>quotas</c> (its hard
/// limit), else the configured default of <see cref="TenantLimitsOptions"/>, else the platform's runtime setting of the
/// kind. A host without a database has only the defaults. An operator replaces a tenant's own limits at once through
/// <c>PUT /admin/tenants/{tenant}/limits</c>.
/// </summary>
internal sealed class TenantLimits(IServiceScopeFactory scopes, ISettings settings, TenantLimitsOptions options, TimeProvider clock) : ITenantLimits
{
    public async Task<TenantLimit> GetAsync(TenantId tenant, QuotaKind kind, CancellationToken cancellationToken)
    {
        if (await OwnAsync(tenant, kind, cancellationToken).ConfigureAwait(false) is { } own)
        {
            return new TenantLimit(kind, own.HardLimit, true);
        }

        return new TenantLimit(kind, await DefaultAsync(kind, cancellationToken).ConfigureAwait(false), false);
    }

    public async Task<IReadOnlyList<TenantLimit>> ListAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        var limits = new List<TenantLimit>();
        foreach (var kind in QuotaKinds.All)
        {
            limits.Add(await GetAsync(tenant, kind, cancellationToken).ConfigureAwait(false));
        }

        return limits;
    }

    /// <summary>The default of a kind for a tenant without a row of its own.</summary>
    public async Task<long?> DefaultAsync(QuotaKind kind, CancellationToken cancellationToken)
    {
        if (options.DefaultFor(kind) is { } configured)
        {
            return configured;
        }

        var platform = await settings.GetAsync(QuotaSettings.DefaultFor(kind), null, cancellationToken).ConfigureAwait(false);
        return platform > 0 ? platform : null;
    }

    /// <summary>
    /// Replaces the tenant's own limits: a kind the request gives is stored as its hard limit, with the soft limit left to
    /// the default share; a kind it leaves out loses its row, so the defaults apply to it again.
    /// </summary>
    public async Task<Result> ReplaceAsync(TenantId tenant, SetTenantLimitsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var invalid = QuotaKinds.All.Where(kind => request.ValueOf(kind) is < 0).Select(kind => new KeyValuePair<string, string>(QuotaKinds.Name(kind), "A limit is 0 or more.")).ToList();
        if (invalid.Count > 0)
        {
            return new ValidationError(invalid, QuotaErrorCodes.Invalid);
        }

        using (WorkspaceScope.Begin(tenant))
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var rows = await context.Set<QuotaLimit>().ToListAsync(cancellationToken).ConfigureAwait(false);
            var now = clock.GetUtcNow();
            foreach (var kind in QuotaKinds.All)
            {
                var row = rows.SingleOrDefault(limit => limit.Kind == kind);
                if (request.ValueOf(kind) is not { } value)
                {
                    if (row is not null)
                    {
                        context.Remove(row);
                    }
                }
                else if (row is null)
                {
                    context.Add(new QuotaLimit(tenant, kind, null, value, now));
                }
                else
                {
                    row.Change(null, value, now);
                }
            }

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return Result.Success();
    }

    private async Task<QuotaLimit?> OwnAsync(TenantId tenant, QuotaKind kind, CancellationToken cancellationToken)
    {
        using (WorkspaceScope.Begin(tenant))
        {
            await using var scope = scopes.CreateAsyncScope();
            if (scope.ServiceProvider.GetService<PersistenceOptions>() is null)
            {
                return null;
            }

            return await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Set<QuotaLimit>().AsNoTracking()
                .SingleOrDefaultAsync(limit => limit.Kind == kind, cancellationToken).ConfigureAwait(false);
        }
    }
}
