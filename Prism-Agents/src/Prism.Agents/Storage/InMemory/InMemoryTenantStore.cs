using Prism.Agents.Tenancy;

namespace Prism.Agents.Storage.InMemory;

/// <summary>Tenants, their versioned settings and their quota on concurrent runs, in memory (design 02, section 11).</summary>
public sealed class InMemoryTenantStore : ITenantStore
{
    private readonly InMemoryStoreState _state;

    internal InMemoryTenantStore(InMemoryStoreState state) => _state = state;

    /// <inheritdoc />
    public StoreDescriptor Descriptor => InMemoryStores.Descriptor;

    /// <inheritdoc />
    public ValueTask<TenantRecord?> GetAsync(TenantId tenant, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            return ValueTask.FromResult(_state.Find(tenant)?.Record);
        }
    }

    /// <inheritdoc />
    public ValueTask<TenantRecord> CreateAsync(TenantId tenant, NewTenant values, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(values);
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            var data = _state.For(tenant);
            data.Record ??= new TenantRecord { Id = tenant, Status = TenantStatus.Active, DisplayName = values.DisplayName, CreatedAt = values.CreatedAt };
            return ValueTask.FromResult(data.Record);
        }
    }

    /// <inheritdoc />
    public ValueTask<TenantSettingsVersion> WriteSettingsAsync(TenantId tenant, TenantSettings settings, int expectedVersion, string changedBy, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(changedBy);
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            var data = _state.Find(tenant);
            var record = data?.Record ?? throw new InvalidOperationException($"The tenant '{tenant}' does not exist; create it before writing its settings.");
            if (record.SettingsVersion != expectedVersion)
            {
                throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.SettingsVersionConflict,
                    $"The settings of the tenant '{tenant}' are at version {record.SettingsVersion}, not {expectedVersion}. Read them again, and write the change over the version read."));
            }

            var version = new TenantSettingsVersion
            {
                Tenant = tenant,
                Version = record.SettingsVersion + 1,
                Settings = settings,
                ChangedBy = changedBy,
                ChangedAt = _state.Time.GetUtcNow(),
            };
            data.Settings.Add(version);
            data.Record = record with { SettingsVersion = version.Version };
            return ValueTask.FromResult(version);
        }
    }

    /// <inheritdoc />
    public ValueTask<TenantSettingsVersion?> ReadSettingsAsync(TenantId tenant, int? version, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            var data = _state.Find(tenant);
            var wanted = version ?? data?.Record?.SettingsVersion ?? 0;
            return ValueTask.FromResult(data?.Settings.FirstOrDefault(s => s.Version == wanted));
        }
    }

    /// <inheritdoc />
    public ValueTask SetStatusAsync(TenantId tenant, TenantStatus status, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            var data = _state.Find(tenant);
            var record = data?.Record ?? throw new InvalidOperationException($"The tenant '{tenant}' does not exist.");
            data.Record = record with
            {
                Status = status,
                SuspendedAt = status == TenantStatus.Suspended && record.Status != TenantStatus.Suspended ? _state.Time.GetUtcNow() : record.SuspendedAt,
            };
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask WriteQuotaAsync(TenantId tenant, QuotaLimit limit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(limit);
        ArgumentOutOfRangeException.ThrowIfNegative(limit.Limit);
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            _state.For(tenant).Quotas[limit.Kind] = limit;
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<QuotaLimit>> ReadQuotasAsync(TenantId tenant, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            return ValueTask.FromResult<IReadOnlyList<QuotaLimit>>([.. (IEnumerable<QuotaLimit>?)_state.Find(tenant)?.Quotas.Values ?? []]);
        }
    }
}
