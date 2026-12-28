using System.Text.Json;
using PrismRag.Abstractions.Messaging;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Connectors.Contracts;

/// <summary>The codes of the errors of the Connectors module.</summary>
public static class ConnectorErrors
{
    /// <summary>The data source does not exist in the workspace.</summary>
    public const string DataSourceNotFound = "data_source.not_found";

    /// <summary>A field of a data source is out of its range or against its connector's schema.</summary>
    public const string DataSourceInvalid = "data_source.invalid";

    /// <summary>The tenant has a data source of the name already, whatever its case.</summary>
    public const string DataSourceNameTaken = "data_source.name_taken";

    /// <summary>No enabled connector has the id given.</summary>
    public const string ConnectorUnknown = "connector.unknown";

    /// <summary>The link does not exist on the data source.</summary>
    public const string LinkNotFound = "link.not_found";

    /// <summary>A field of a link is out of its range.</summary>
    public const string LinkInvalid = "link.invalid";

    /// <summary>The data source needs its owner to sign in to the source again.</summary>
    public const string AuthorizationRequired = "data_source.authorization_required";

    /// <summary>An OAuth callback named no flow that is waiting, or its proof did not match.</summary>
    public const string OAuthInvalid = "oauth.invalid";
}

/// <summary>A connector the workspace may use (FR-CON-001).</summary>
/// <param name="Id">Its id, which a data source names.</param>
/// <param name="DisplayName">Its name.</param>
/// <param name="AuthMethods">How it signs in: <c>none</c>, <c>api_key</c>, <c>basic</c>, <c>oauth</c> or <c>service_account</c>.</param>
/// <param name="Capabilities">What it does beyond a full listing: <c>incremental_cursor</c>, <c>deletion_detection</c>, <c>permissions</c>.</param>
/// <param name="ConfigSchema">The JSON schema of its settings.</param>
public sealed record ConnectorDto(string Id, string DisplayName, IReadOnlyList<string> AuthMethods, IReadOnlyList<string> Capabilities, JsonElement ConfigSchema);

/// <summary>What a data source signs in with; kept in the secret store and never shown.</summary>
/// <param name="Method"><c>api_key</c>, <c>basic</c> or <c>service_account</c>; OAuth signs in through its own flow.</param>
public sealed record DataSourceCredentialRequest(string Method)
{
    /// <summary>The API key or token, or a service account's key.</summary>
    public string? Secret { get; init; }

    /// <summary>The user name, for basic sign-in.</summary>
    public string? Username { get; init; }

    /// <summary>The password, for basic sign-in.</summary>
    public string? Password { get; init; }
}

/// <summary>A data source to create, or its settings to replace (FR-CON-002).</summary>
/// <param name="Name">Its name, 1 to 128 characters.</param>
/// <param name="ConnectorId">Its connector.</param>
public sealed record DataSourceRequest(string Name, string ConnectorId)
{
    /// <summary>The connector's settings, as its schema describes them; an empty object when left out.</summary>
    public JsonElement? Settings { get; init; }

    /// <summary>What it signs in with; the credential kept is kept when left out.</summary>
    public DataSourceCredentialRequest? Credential { get; init; }
}

/// <summary>A data source of the workspace; its secrets are never shown.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Name">Its name.</param>
/// <param name="ConnectorId">Its connector.</param>
/// <param name="Settings">The connector's settings.</param>
/// <param name="Status"><c>active</c>, <c>paused</c> or <c>needs_authorization</c>.</param>
/// <param name="AuthMethod">How it signs in; null without a credential.</param>
/// <param name="HasCredential">Whether a credential is kept.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="UpdatedAt">When it last changed.</param>
public sealed record DataSourceDto(Guid Id, string Name, string ConnectorId, JsonElement Settings, string Status, string? AuthMethod, bool HasCredential, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    /// <summary>The account the credential belongs to, when the source says.</summary>
    public string? Account { get; init; }

    /// <summary>When an OAuth access token stops working; it is renewed before then.</summary>
    public DateTimeOffset? CredentialExpiresAt { get; init; }
}

/// <summary>What a test of a data source found (FR-CON-004).</summary>
/// <param name="Valid">Whether the settings are valid and the source answered with them.</param>
/// <param name="Problems">What is wrong, specifically; none when valid.</param>
public sealed record DataSourceTestResponse(bool Valid, IReadOnlyList<string> Problems);

/// <summary>Where to send the user to give the source consent (FR-CON-002).</summary>
/// <param name="AuthorizationUrl">The source's consent page, with the flow's state and proof.</param>
public sealed record OAuthStartResponse(Uri AuthorizationUrl);

/// <summary>An OAuth flow to start.</summary>
/// <param name="ReturnUrl">The page of the web client to return to once the source answered; the data source's page when left out.</param>
public sealed record OAuthStartRequest(Uri? ReturnUrl = null);

/// <summary>A link of a data source to a dataset, or its settings to replace (FR-CON-003).</summary>
/// <param name="Dataset">The dataset the source's items become documents of.</param>
public sealed record LinkRequest(DatasetId Dataset)
{
    /// <summary>What of the source to bring in, as the connector's settings of a scope describe it (a prefix, a folder, a query); all of it when left out.</summary>
    public JsonElement? Scope { get; init; }

    /// <summary>How often it syncs: an interval such as <c>30m</c>, <c>2h</c> or <c>1d</c> (at least 5 minutes), or a cron expression of five fields; every 30 minutes when left out.</summary>
    public string? Schedule { get; init; }

    /// <summary>The time zone of a cron schedule, as an IANA id such as <c>Europe/London</c>; UTC when left out.</summary>
    public string? TimeZone { get; init; }

    /// <summary>How often removed items are pruned, as the schedule is written; daily when left out.</summary>
    public string? PruneSchedule { get; init; }

    /// <summary>Whether a document brought in is parsed at once; true when left out.</summary>
    public bool? AutoParse { get; init; }

    /// <summary>Whether a prune may remove more than 30 % of the link's documents without asking; false when left out.</summary>
    public bool? AllowLargeDeletions { get; init; }
}

/// <summary>A link of a data source to a dataset.</summary>
/// <param name="Id">Its id.</param>
/// <param name="DataSource">Its data source.</param>
/// <param name="Dataset">Its dataset.</param>
/// <param name="Schedule">How often it syncs.</param>
/// <param name="PruneSchedule">How often it prunes.</param>
/// <param name="AutoParse">Whether a document brought in is parsed at once.</param>
/// <param name="AllowLargeDeletions">Whether a prune may remove more than 30 % without asking.</param>
/// <param name="Status"><c>active</c> or <c>paused</c>.</param>
/// <param name="CreatedAt">When it was created.</param>
public sealed record LinkDto(Guid Id, Guid DataSource, DatasetId Dataset, string Schedule, string PruneSchedule, bool AutoParse, bool AllowLargeDeletions, string Status, DateTimeOffset CreatedAt)
{
    /// <summary>What of the source it brings in; all of it when null.</summary>
    public JsonElement? Scope { get; init; }

    /// <summary>The time zone of a cron schedule.</summary>
    public string? TimeZone { get; init; }

    /// <summary>When it syncs next.</summary>
    public DateTimeOffset? NextSyncAt { get; init; }

    /// <summary>When its last sync finished.</summary>
    public DateTimeOffset? LastSyncAt { get; init; }

    /// <summary>How many of the source's items it holds.</summary>
    public int Items { get; init; }

    /// <summary>The name of the link's data source, as the dataset's list of its sources shows it.</summary>
    public string? DataSourceName { get; init; }
}

/// <summary>A link made from a dataset's side: the data source, and the link's settings, the dataset being the route's.</summary>
/// <param name="DataSource">The data source to link the dataset to.</param>
public sealed record DatasetLinkRequest(Guid DataSource)
{
    /// <summary>What of the source the link brings in, which the connector reads under <c>scope</c>.</summary>
    public JsonElement? Scope { get; init; }

    /// <summary>How often it syncs: an interval such as <c>30m</c>, or a cron expression of five fields; every 30 minutes when not given.</summary>
    public string? Schedule { get; init; }

    /// <summary>The time zone of a cron schedule; UTC when not given.</summary>
    public string? TimeZone { get; init; }

    /// <summary>How often it prunes; daily when not given.</summary>
    public string? PruneSchedule { get; init; }

    /// <summary>Whether the documents it brings in are parsed at once; true when not given.</summary>
    public bool? AutoParse { get; init; }

    /// <summary>Whether a prune may remove more than 30 % of its items without confirmation.</summary>
    public bool? AllowLargeDeletions { get; init; }

    /// <summary>The link's request for the dataset given.</summary>
    public LinkRequest For(DatasetId dataset) => new(dataset)
    {
        Scope = Scope,
        Schedule = Schedule,
        TimeZone = TimeZone,
        PruneSchedule = PruneSchedule,
        AutoParse = AutoParse,
        AllowLargeDeletions = AllowLargeDeletions,
    };
}

/// <summary>What a sync did to the link's documents.</summary>
/// <param name="Added">Items that became new documents.</param>
/// <param name="Updated">Items whose documents were given new content.</param>
/// <param name="Removed">Items whose documents were removed.</param>
/// <param name="Skipped">Items unchanged since the last sync, which were not fetched.</param>
/// <param name="Failed">Items that could not be brought in.</param>
/// <param name="Permissions">Items whose documents were given a new access list from the source's permissions, without being fetched (FR-CON-011).</param>
public sealed record SyncCounters(int Added, int Updated, int Removed, int Skipped, int Failed, int Permissions = 0)
{
    /// <summary>How many of the source principals the run gave documents map to no one, and so grant nobody (C6.3).</summary>
    public int Unmapped { get; init; }
}

/// <summary>A run of a link (FR-CON-007).</summary>
/// <param name="Id">Its id.</param>
/// <param name="Link">Its link.</param>
/// <param name="Kind"><c>sync</c>, <c>prune</c> or <c>rebuild</c>.</param>
/// <param name="Status"><c>running</c>, <c>succeeded</c>, <c>failed</c> or <c>throttled</c>.</param>
/// <param name="Counters">What it did.</param>
/// <param name="StartedAt">When it started.</param>
public sealed record SyncRunDto(Guid Id, Guid Link, string Kind, string Status, SyncCounters Counters, DateTimeOffset StartedAt)
{
    /// <summary>When it finished.</summary>
    public DateTimeOffset? FinishedAt { get; init; }

    /// <summary>Why it failed, or why it waits.</summary>
    public string? Error { get; init; }
}

/// <summary>A sync, prune or rebuild that was asked for.</summary>
/// <param name="Link">The link.</param>
/// <param name="Kind">What was asked for.</param>
/// <param name="Queued">Whether a job was queued; false when one waits already.</param>
public sealed record SyncRequestedResponse(Guid Link, string Kind, bool Queued);

/// <summary>
/// A sync or rebuild of a link ended (FR-API-040: <c>sync.completed</c> when it succeeded, <c>sync.failed</c> when it
/// failed; a run that waits for the source, or for a confirmation, is neither).
/// </summary>
/// <param name="Workspace">The link's workspace.</param>
/// <param name="DataSource">The data source.</param>
/// <param name="Link">The link.</param>
/// <param name="Dataset">The dataset it fills.</param>
/// <param name="Run">The run.</param>
/// <param name="Kind"><c>sync</c> or <c>rebuild</c>.</param>
/// <param name="Status">How it ended: <c>succeeded</c>, <c>failed</c> or <c>throttled</c>.</param>
/// <param name="Counters">What it changed.</param>
/// <param name="Error">Why it failed, if it did.</param>
public sealed record SyncCompleted(TenantId Workspace, Guid DataSource, Guid Link, DatasetId Dataset, Guid Run, string Kind, string Status, SyncCounters Counters, string? Error) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "connectors.sync_completed";
}
