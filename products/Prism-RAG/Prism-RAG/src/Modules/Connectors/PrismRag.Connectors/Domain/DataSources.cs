using System.Globalization;
using System.Text.Json;
using Cronos;
using PrismRag.Abstractions.Connectors;
using PrismRag.Connectors.Contracts;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Connectors.Domain;

/// <summary>The states of a data source.</summary>
internal static class DataSourceStatuses
{
    public const string Active = "active";

    public const string Paused = "paused";

    /// <summary>The source refused the credential, or an OAuth grant was revoked: its owner must sign in again.</summary>
    public const string NeedsAuthorization = "needs_authorization";
}

/// <summary>An OAuth flow that waits for the source's answer: its state, its proof key and where it returns to.</summary>
/// <param name="State">The random state the source sends back.</param>
/// <param name="CodeVerifier">The proof key of the code exchange.</param>
/// <param name="RedirectUri">The callback address the consent was asked with.</param>
/// <param name="ReturnUrl">The page of the web client to return to.</param>
/// <param name="StartedAt">When the flow started; it is good for ten minutes.</param>
internal sealed record OAuthPending(string State, string CodeVerifier, Uri RedirectUri, Uri? ReturnUrl, DateTimeOffset StartedAt);

/// <summary>
/// A data source (design document 02, section 4.10; FR-CON-002): a connector with its settings, checked against the
/// connector's schema, and its credential, kept in the secret store by reference. An OAuth source keeps the pending
/// flow until the source answers. It belongs to its workspace, whose owners and admins manage it.
/// </summary>
internal sealed class DataSource : AggregateRoot<Guid>, ITenantOwned
{
    public const int MaximumNameLength = 128;

    /// <summary>How long an OAuth flow waits for the source's answer.</summary>
    public static readonly TimeSpan OAuthLifetime = TimeSpan.FromMinutes(10);

    private DataSource(Guid id)
        : base(id)
    {
    }

    public TenantId TenantId { get; private set; }

    public string ConnectorId { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    /// <summary>The name as uniqueness compares it: trimmed and case folded, unique among the tenant's data sources.</summary>
    public string NameKey { get; private set; } = string.Empty;

    public JsonElement Settings { get; private set; }

    public string Status { get; private set; } = DataSourceStatuses.Active;

    /// <summary>How it signs in: the wire name of a <see cref="ConnectorAuthMethod"/>; null without a credential.</summary>
    public string? AuthMethod { get; private set; }

    /// <summary>The reference of its credential in the secret store.</summary>
    public string? SecretRef { get; private set; }

    public string? Account { get; private set; }

    public DateTimeOffset? CredentialExpiresAt { get; private set; }

    public OAuthPending? OAuthPending { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>A new data source of the connector, its settings checked against the connector's schema by the caller.</summary>
    public static Result<DataSource> Create(Guid id, TenantId workspace, DataSourceRequest request, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        var source = new DataSource(id) { TenantId = workspace, ConnectorId = request.ConnectorId.Trim(), CreatedAt = now };
        var applied = source.Apply(request, now);
        return applied.IsFailure ? applied.Error : source;
    }

    /// <summary>Replaces the name and the settings; the connector stays the one it was made with.</summary>
    public Result Replace(DataSourceRequest request, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        return !string.Equals(request.ConnectorId?.Trim(), ConnectorId, StringComparison.Ordinal)
            ? Invalid("connectorId", "A data source keeps its connector; make another for another connector.")
            : Apply(request, now);
    }

    /// <summary>Keeps the reference of a credential stored in the secret store, as it was given or as a source renewed it.</summary>
    public void KeepCredential(ConnectorAuthMethod method, string secretRef, DateTimeOffset? expiresAt, string? account, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secretRef);
        AuthMethod = Wire(method);
        SecretRef = secretRef;
        CredentialExpiresAt = expiresAt;
        Account = account ?? Account;
        OAuthPending = null;
        if (Status == DataSourceStatuses.NeedsAuthorization)
        {
            Status = DataSourceStatuses.Active;
        }

        UpdatedAt = now;
    }

    /// <summary>The credential the connector is given: the method and the reference of its secret.</summary>
    public ConnectorCredential? Credential() =>
        SecretRef is { } reference && Method(AuthMethod) is { } method
            ? new ConnectorCredential(method, new Abstractions.Security.SecretRef(reference)) { ExpiresAt = CredentialExpiresAt, Account = Account }
            : null;

    /// <summary>The settings and credential the connector is given.</summary>
    public ConnectorConfig Config() => new(Settings) { Credential = Credential() };

    /// <summary>Starts an OAuth flow: a pending flow replaces any other.</summary>
    public void BeginOAuth(OAuthPending pending, DateTimeOffset now)
    {
        OAuthPending = pending;
        UpdatedAt = now;
    }

    /// <summary>Ends a pending OAuth flow without a credential, as when the user refused consent.</summary>
    public void EndOAuth(DateTimeOffset now)
    {
        OAuthPending = null;
        UpdatedAt = now;
    }

    /// <summary>The source refused the credential or revoked the grant: its owner must sign in again.</summary>
    public void RequireAuthorization(DateTimeOffset now)
    {
        Status = DataSourceStatuses.NeedsAuthorization;
        UpdatedAt = now;
    }

    public void Pause(bool paused, DateTimeOffset now)
    {
        if (Status != DataSourceStatuses.NeedsAuthorization)
        {
            Status = paused ? DataSourceStatuses.Paused : DataSourceStatuses.Active;
        }

        UpdatedAt = now;
    }

    public DataSourceDto ToDto() => new(Id, Name, ConnectorId, Settings, Status, AuthMethod, SecretRef is not null, CreatedAt, UpdatedAt)
    {
        Account = Account,
        CredentialExpiresAt = CredentialExpiresAt,
    };

    /// <summary>The wire name of a way to sign in.</summary>
    public static string Wire(ConnectorAuthMethod method) => method switch
    {
        ConnectorAuthMethod.ApiKey => "api_key",
        ConnectorAuthMethod.Basic => "basic",
        ConnectorAuthMethod.OAuth => "oauth",
        ConnectorAuthMethod.ServiceAccount => "service_account",
        _ => "none",
    };

    /// <summary>The way to sign in a wire name names; null for none or an unknown one.</summary>
    public static ConnectorAuthMethod? Method(string? wire) => wire switch
    {
        "api_key" => ConnectorAuthMethod.ApiKey,
        "basic" => ConnectorAuthMethod.Basic,
        "oauth" => ConnectorAuthMethod.OAuth,
        "service_account" => ConnectorAuthMethod.ServiceAccount,
        _ => null,
    };

    private static ValidationError Invalid(string field, string message) => new([new(field, message)], ConnectorErrors.DataSourceInvalid);

    private Result Apply(DataSourceRequest request, DateTimeOffset now)
    {
        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > MaximumNameLength)
        {
            return Invalid("name", $"A data source is named in 1 to {MaximumNameLength} characters.");
        }

        var settings = request.Settings is { ValueKind: JsonValueKind.Object } given ? given.Clone() : JsonElement.Parse("{}").Clone();
        if (request.Settings is { ValueKind: not (JsonValueKind.Object or JsonValueKind.Undefined or JsonValueKind.Null) })
        {
            return Invalid("settings", "The settings are a JSON object.");
        }

        Name = name;
        NameKey = name.Trim().ToUpperInvariant();
        Settings = settings;
        UpdatedAt = now;
        return Result.Success();
    }
}

/// <summary>The states of a link.</summary>
internal static class LinkStatuses
{
    public const string Active = "active";

    public const string Paused = "paused";

    /// <summary>A prune would remove more than the share allowed, and waits for confirmation.</summary>
    public const string AwaitingConfirmation = "awaiting_confirmation";
}

/// <summary>
/// A link of a data source to a dataset (FR-CON-003): what of the source it brings in, how often it syncs and prunes,
/// whether what it brings in is parsed at once, and the connector's checkpoint of the last batch it committed.
/// </summary>
internal sealed class Link : ITenantOwned
{
    public const string DefaultSchedule = "30m";

    public const string DefaultPruneSchedule = "1d";

    public Guid Id { get; set; }

    public TenantId TenantId { get; set; }

    public Guid DataSourceId { get; set; }

    public DatasetId DatasetId { get; set; }

    public JsonElement? Scope { get; set; }

    public string Schedule { get; set; } = DefaultSchedule;

    public string? TimeZone { get; set; }

    public string PruneSchedule { get; set; } = DefaultPruneSchedule;

    public bool AutoParse { get; set; } = true;

    public bool AllowLargeDeletions { get; set; }

    public string Status { get; set; } = LinkStatuses.Active;

    /// <summary>The connector's checkpoint of the last batch committed; null to start from the beginning.</summary>
    public string? Cursor { get; set; }

    public DateTimeOffset? NextSyncAt { get; set; }

    public DateTimeOffset? NextPruneAt { get; set; }

    public DateTimeOffset? LastSyncAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>The settings of a request, checked; the schedule's next run is from now.</summary>
    public static ValidationError? Apply(Link link, LinkRequest request, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(request);
        var failures = new List<KeyValuePair<string, string>>();
        if (request.Dataset.IsEmpty)
        {
            failures.Add(new("dataset", "Name the dataset the source's items become documents of."));
        }

        var schedule = request.Schedule?.Trim() is { Length: > 0 } given ? given : DefaultSchedule;
        var prune = request.PruneSchedule?.Trim() is { Length: > 0 } givenPrune ? givenPrune : DefaultPruneSchedule;
        var zone = request.TimeZone?.Trim() is { Length: > 0 } givenZone ? givenZone : null;
        var sync = SyncSchedule.Parse(schedule, zone);
        if (sync.IsFailure)
        {
            failures.Add(new("schedule", sync.Error.Message));
        }

        var pruning = SyncSchedule.Parse(prune, zone);
        if (pruning.IsFailure)
        {
            failures.Add(new("pruneSchedule", pruning.Error.Message));
        }

        if (request.Scope is { ValueKind: not (JsonValueKind.Object or JsonValueKind.Null or JsonValueKind.Undefined) })
        {
            failures.Add(new("scope", "The scope is a JSON object."));
        }

        if (failures.Count > 0)
        {
            return new ValidationError(failures, ConnectorErrors.LinkInvalid);
        }

        link.DatasetId = request.Dataset;
        link.Scope = request.Scope is { ValueKind: JsonValueKind.Object } scope ? scope.Clone() : null;
        link.Schedule = schedule;
        link.PruneSchedule = prune;
        link.TimeZone = zone;
        link.AutoParse = request.AutoParse ?? true;
        link.AllowLargeDeletions = request.AllowLargeDeletions ?? false;
        link.NextSyncAt = sync.Value.Next(now);
        link.NextPruneAt = pruning.Value.Next(now);
        link.UpdatedAt = now;
        return null;
    }

    /// <summary>The settings of the source merged with the link's scope, which the connector reads under <c>scope</c>.</summary>
    public JsonElement Settings(JsonElement sourceSettings)
    {
        if (Scope is not { } scope)
        {
            return sourceSettings;
        }

        var merged = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (sourceSettings.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in sourceSettings.EnumerateObject())
            {
                merged[property.Name] = property.Value;
            }
        }

        merged["scope"] = scope;
        return JsonSerializer.SerializeToElement(merged);
    }

    public LinkDto ToDto(int items) => new(Id, DataSourceId, DatasetId, Schedule, PruneSchedule, AutoParse, AllowLargeDeletions, Status, CreatedAt)
    {
        Scope = Scope,
        TimeZone = TimeZone,
        NextSyncAt = NextSyncAt,
        LastSyncAt = LastSyncAt,
        Items = items,
    };
}

/// <summary>When a link syncs: an interval, or a cron expression of five fields in a time zone.</summary>
internal sealed class SyncSchedule
{
    /// <summary>The shortest interval.</summary>
    public static readonly TimeSpan Minimum = TimeSpan.FromMinutes(5);

    private readonly TimeSpan? _interval;
    private readonly CronExpression? _cron;
    private readonly TimeZoneInfo _zone;

    private SyncSchedule(TimeSpan? interval, CronExpression? cron, TimeZoneInfo zone)
    {
        _interval = interval;
        _cron = cron;
        _zone = zone;
    }

    /// <summary>
    /// A schedule as it is written: <c>30m</c>, <c>2h</c>, <c>1d</c> (minutes, hours, days, at least five minutes), or a
    /// cron expression of five fields, in the time zone given or UTC.
    /// </summary>
    public static Result<SyncSchedule> Parse(string schedule, string? timeZone)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        TimeZoneInfo zone;
        try
        {
            zone = timeZone is null ? TimeZoneInfo.Utc : TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        }
        catch (Exception failure) when (failure is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return Error.Validation(ConnectorErrors.LinkInvalid, $"There is no time zone '{timeZone}'; name one such as Europe/London.");
        }

        var text = schedule.Trim();
        if (text.Length >= 2 && char.IsAsciiDigit(text[0]) && text[^1] is 'm' or 'h' or 'd' && int.TryParse(text[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var amount))
        {
            var interval = text[^1] switch
            {
                'm' => TimeSpan.FromMinutes(amount),
                'h' => TimeSpan.FromHours(amount),
                _ => TimeSpan.FromDays(amount),
            };
            return interval < Minimum
                ? Error.Validation(ConnectorErrors.LinkInvalid, $"A link syncs at most every {Minimum.TotalMinutes} minutes.")
                : new SyncSchedule(interval, null, zone);
        }

        try
        {
            return new SyncSchedule(null, CronExpression.Parse(text, CronFormat.Standard), zone);
        }
        catch (CronFormatException failure)
        {
            return Error.Validation(ConnectorErrors.LinkInvalid, $"Write an interval such as 30m, 2h or 1d, or a cron expression of five fields: {failure.Message}");
        }
    }

    /// <summary>The next time after the one given.</summary>
    public DateTimeOffset Next(DateTimeOffset after) =>
        _interval is { } interval
            ? after + interval
            : _cron!.GetNextOccurrence(after, _zone) ?? after + TimeSpan.FromDays(365);
}

/// <summary>The kinds and states of a run.</summary>
internal static class SyncRunKinds
{
    public const string Sync = "sync";

    public const string Prune = "prune";

    public const string Rebuild = "rebuild";

    /// <summary>
    /// A permission sync (FR-CON-011): the whole listing of the source, of which only the permissions of the items the link
    /// brought in are read, mapped again and written onto their documents and index records; nothing is fetched or ingested.
    /// </summary>
    public const string Permissions = "permissions";
}

internal static class SyncRunStatuses
{
    public const string Running = "running";

    public const string Succeeded = "succeeded";

    public const string Failed = "failed";

    /// <summary>The source asked the run to wait; it goes on later from its checkpoint.</summary>
    public const string Throttled = "throttled";

    /// <summary>A prune would remove more than the share allowed; the link waits for its owner to confirm.</summary>
    public const string AwaitingConfirmation = "awaiting_confirmation";
}

/// <summary>A run of a link: its kind, state, counters and the checkpoint it reached (FR-CON-007).</summary>
internal sealed class SyncRun : ITenantOwned, IHasDomainEvents
{
    private readonly List<IDomainEvent> _events = [];

    public Guid Id { get; set; }

    public TenantId TenantId { get; set; }

    public Guid LinkId { get; set; }

    public string Kind { get; set; } = SyncRunKinds.Sync;

    /// <summary>The job that runs it, whose next attempt takes over a run its worker left running.</summary>
    public string? JobId { get; set; }

    public string Status { get; set; } = SyncRunStatuses.Running;

    public SyncCounters Counters { get; set; } = new(0, 0, 0, 0, 0);

    public string? Checkpoint { get; set; }

    public string? Error { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }

    public IReadOnlyList<IDomainEvent> DomainEvents => _events;

    public SyncRunDto ToDto() => new(Id, LinkId, Kind, Status, Counters, StartedAt) { FinishedAt = FinishedAt, Error = Error };

    /// <summary>Records that the run of a sync or rebuild ended, for the integration event of its outcome (FR-API-040).</summary>
    public void Ended(Link link, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(link);
        _events.Add(new SyncRunEnded(TenantId, link.DataSourceId, link.Id, link.DatasetId, Id, Kind, Status, Counters, Error, now));
    }

    public IReadOnlyList<IDomainEvent> TakeDomainEvents()
    {
        var taken = _events.ToList();
        _events.Clear();
        return taken;
    }
}

/// <summary>A run of a sync or rebuild ended, with its outcome and counters.</summary>
internal sealed record SyncRunEnded(TenantId Workspace, Guid DataSource, Guid Link, DatasetId Dataset, Guid Run, string Kind, string Status, SyncCounters Counters, string? Error, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>An item of a link's source: which document it became, and the fingerprint it had then (FR-CON-006).</summary>
internal sealed class SourceItemRecord : ITenantOwned
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; set; }

    public Guid LinkId { get; set; }

    public string ExternalId { get; set; } = string.Empty;

    /// <summary>The fingerprint the item had when it was brought in; null forces the next sync to fetch it again.</summary>
    public string? Fingerprint { get; set; }

    public DocumentId DocumentId { get; set; }

    /// <summary>The last prune's snapshot that saw the item.</summary>
    public Guid? LastSeenSnapshot { get; set; }

    /// <summary>Who may read the item at its source, for a connector that reports it.</summary>
    public List<string> Permissions { get; set; } = [];

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>What a sync does with an item it was given.</summary>
internal enum ItemDecision
{
    /// <summary>The link has not brought the item in: fetch it and make a document.</summary>
    New,

    /// <summary>Its fingerprint changed, or none is known: fetch it and give its document the new content.</summary>
    Changed,

    /// <summary>Its fingerprint is the one kept: skip it without fetching.</summary>
    Unchanged,
}

/// <summary>
/// The change detection of a sync (design document 05, section 14): an item's fingerprint is the source's version tag,
/// or its modification time with its size; an item without either is always fetched again.
/// </summary>
internal static class FingerprintComparer
{
    /// <summary>The item's fingerprint; null when the source gives nothing to compare.</summary>
    public static string? Fingerprint(SourceItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!string.IsNullOrEmpty(item.Reference.Version))
        {
            return $"v:{item.Reference.Version}";
        }

        return item.Reference.ModifiedAt is { } modified
            ? string.Create(CultureInfo.InvariantCulture, $"m:{modified.UtcTicks}:{item.Length?.ToString(CultureInfo.InvariantCulture) ?? "-"}")
            : null;
    }

    /// <summary>What to do with an item, given the record of it the link keeps.</summary>
    public static ItemDecision Decide(SourceItem item, SourceItemRecord? known)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (known is null)
        {
            return ItemDecision.New;
        }

        var fingerprint = Fingerprint(item);
        return fingerprint is not null && string.Equals(fingerprint, known.Fingerprint, StringComparison.Ordinal) ? ItemDecision.Unchanged : ItemDecision.Changed;
    }
}
