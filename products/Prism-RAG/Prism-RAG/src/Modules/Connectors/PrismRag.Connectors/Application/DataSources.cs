using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Security;
using PrismRag.Connectors.Contracts;
using PrismRag.Connectors.Domain;
using PrismRag.Connectors.Infrastructure;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Connectors.Application;

/// <summary>The connectors the plugins bring (FR-CON-001), and the check of a data source's settings against a connector's schema.</summary>
internal sealed class ConnectorCatalog(IEnumerable<IDataSourceConnector> connectors)
{
    public IDataSourceConnector? Find(string? id) => connectors.FirstOrDefault(connector => string.Equals(connector.Descriptor.Id, id?.Trim(), StringComparison.Ordinal));

    public IReadOnlyList<ConnectorDto> List() =>
        [.. connectors.OrderBy(connector => connector.Descriptor.DisplayName, StringComparer.OrdinalIgnoreCase).Select(Describe)];

    public static ConnectorDto Describe(IDataSourceConnector connector)
    {
        ArgumentNullException.ThrowIfNull(connector);
        var descriptor = connector.Descriptor;
        var capabilities = new List<string>();
        if (descriptor.Capabilities.HasFlag(ConnectorCapabilities.IncrementalCursor))
        {
            capabilities.Add("incremental_cursor");
        }

        if (descriptor.Capabilities.HasFlag(ConnectorCapabilities.DeletionDetection))
        {
            capabilities.Add("deletion_detection");
        }

        if (descriptor.Capabilities.HasFlag(ConnectorCapabilities.Permissions))
        {
            capabilities.Add("permissions");
        }

        return new ConnectorDto(descriptor.Id, descriptor.DisplayName, [.. descriptor.AuthMethods.Select(DataSource.Wire)], capabilities, descriptor.ConfigSchema.Root);
    }

    /// <summary>The faults of settings against the connector's schema, each as <c>settings…</c>.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> SchemaProblems(IDataSourceConnector connector, JsonElement settings)
    {
        ArgumentNullException.ThrowIfNull(connector);
        return [.. JsonSchemaChecker.Check(connector.Descriptor.ConfigSchema.Root, settings).Select(fault => new KeyValuePair<string, string>("settings", fault))];
    }
}

/// <summary>
/// The credentials of data sources in the secret store (FR-CON-002): a key or a service account's key as it is given, a
/// user name with its password as a JSON object, and an OAuth source's tokens as the connector gives them. A data source
/// keeps the reference only.
/// </summary>
internal sealed class DataSourceCredentials(ISecretStore secrets)
{
    /// <summary>The name a data source's credential is stored under.</summary>
    public static string NameOf(Guid dataSource) => $"data-source/{dataSource:N}";

    /// <summary>The method and value of a credential request, or why it cannot be kept.</summary>
    public static Result<(ConnectorAuthMethod Method, string Value)> Read(DataSourceCredentialRequest request, IDataSourceConnector connector)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connector);
        if (DataSource.Method(request.Method) is not { } method || method == ConnectorAuthMethod.OAuth)
        {
            return Invalid("credential.method", "Sign in with api_key, basic or service_account; an OAuth source signs in through its flow.");
        }

        if (!connector.Descriptor.AuthMethods.Contains(method))
        {
            return Invalid("credential.method", $"The connector {connector.Descriptor.DisplayName} does not sign in with {request.Method}.");
        }

        if (method == ConnectorAuthMethod.Basic)
        {
            return string.IsNullOrEmpty(request.Username) || string.IsNullOrEmpty(request.Password)
                ? Invalid("credential", "Give a user name and a password.")
                : (method, JsonSerializer.Serialize(new { username = request.Username, password = request.Password }));
        }

        return string.IsNullOrWhiteSpace(request.Secret) ? Invalid("credential.secret", "Give the key.") : (method, request.Secret.Trim());
    }

    public async Task<SecretRef> StoreAsync(DataSource source, string value, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        return await secrets.StoreAsync(SecretScope.ForWorkspace(source.TenantId), NameOf(source.Id), value, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteAsync(DataSource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.SecretRef is { } reference)
        {
            await secrets.DeleteAsync(new SecretRef(reference), cancellationToken).ConfigureAwait(false);
        }
    }

    private static ValidationError Invalid(string field, string message) => new([new(field, message)], ConnectorErrors.DataSourceInvalid);
}

/// <summary>
/// Data sources and their links (FR-CON-002…004): created with settings checked against the connector's schema and a
/// credential kept in the secret store, tested within seven seconds (saved or not), paused and resumed, deleted with
/// their links and credential; links of a source to datasets with their schedules, and a sync, rebuild or resume asked
/// for. Only the workspace's owners and admins reach these, as the routes require.
/// </summary>
internal sealed class DataSources(
    ConnectorsDbContext context,
    ConnectorCatalog catalog,
    DataSourceCredentials credentials,
    IDatasetCatalog datasets,
    IJobScheduler jobs,
    IKnowledgeContext workspace,
    TimeProvider clock)
{
    /// <summary>How long a test of a source may take.</summary>
    public static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(7);

    public static readonly Error NotFound = Error.NotFound(ConnectorErrors.DataSourceNotFound, "The data source does not exist in the workspace.");

    public static readonly Error LinkNotFound = Error.NotFound(ConnectorErrors.LinkNotFound, "The link does not exist on the data source.");

    public static readonly Error NotFoundDataset = Error.NotFound(ConnectorErrors.LinkInvalid, "The dataset does not exist in the workspace.");

    public async Task<IReadOnlyList<DataSourceDto>> ListAsync(CancellationToken cancellationToken) =>
        [.. (await context.DataSources.AsNoTracking().OrderBy(source => source.Name).ThenBy(source => source.Id).Take(500).ToListAsync(cancellationToken).ConfigureAwait(false)).Select(source => source.ToDto())];

    public async Task<Result<DataSourceDto>> GetAsync(Guid id, CancellationToken cancellationToken) =>
        await context.DataSources.AsNoTracking().FirstOrDefaultAsync(source => source.Id == id, cancellationToken).ConfigureAwait(false) is { } source ? source.ToDto() : NotFound;

    public async Task<Result<DataSourceDto>> CreateAsync(DataSourceRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (workspace.Current is not { } current)
        {
            return Error.Forbidden(PermissionErrorCodes.Forbidden, "A data source is created in a workspace.");
        }

        if (catalog.Find(request.ConnectorId) is not { } connector)
        {
            return Unknown(request.ConnectorId);
        }

        var created = DataSource.Create(IdFactory.System.NewGuid(), current, request, clock.GetUtcNow());
        if (created.IsFailure)
        {
            return created.Error;
        }

        if (await NameTakenAsync(created.Value, cancellationToken).ConfigureAwait(false) is { } taken)
        {
            return taken;
        }

        var checkedSource = await KeepAsync(created.Value, connector, request, cancellationToken).ConfigureAwait(false);
        if (checkedSource.IsFailure)
        {
            return checkedSource.Error;
        }

        context.DataSources.Add(created.Value);
        return await SaveAsync(created.Value, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<DataSourceDto>> UpdateAsync(Guid id, DataSourceRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await context.DataSources.FirstOrDefaultAsync(source => source.Id == id, cancellationToken).ConfigureAwait(false) is not { } source)
        {
            return NotFound;
        }

        if (catalog.Find(source.ConnectorId) is not { } connector)
        {
            return Unknown(source.ConnectorId);
        }

        var replaced = source.Replace(request, clock.GetUtcNow());
        if (replaced.IsFailure)
        {
            return replaced.Error;
        }

        if (await NameTakenAsync(source, cancellationToken).ConfigureAwait(false) is { } taken)
        {
            return taken;
        }

        var kept = await KeepAsync(source, connector, request, cancellationToken).ConfigureAwait(false);
        if (kept.IsFailure)
        {
            return kept.Error;
        }

        return await SaveAsync(source, cancellationToken).ConfigureAwait(false);
    }

    // A tenant's data sources have names of their own (L02, section 7): checked before a credential is kept, and held by
    // the unique index when two requests race.
    private async Task<Error?> NameTakenAsync(DataSource source, CancellationToken cancellationToken) =>
        await context.DataSources.AsNoTracking().AnyAsync(other => other.NameKey == source.NameKey && other.Id != source.Id, cancellationToken).ConfigureAwait(false)
            ? NameTaken(source.Name)
            : null;

    private static ValidationError NameTaken(string name) =>
        new([new("name", $"The workspace has a data source named '{name.Trim()}' already.")], ConnectorErrors.DataSourceNameTaken);

    private async Task<Result<DataSourceDto>> SaveAsync(DataSource source, CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException failure) when (failure.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation, ConstraintName: "ux_data_sources_name" })
        {
            return NameTaken(source.Name);
        }

        return source.ToDto();
    }

    /// <summary>Deletes a source with its links, their runs and items, and its credential; the documents it brought in stay.</summary>
    public async Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await context.DataSources.FirstOrDefaultAsync(source => source.Id == id, cancellationToken).ConfigureAwait(false) is not { } source)
        {
            return NotFound;
        }

        context.DataSources.Remove(source);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await credentials.DeleteAsync(source, cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    public async Task<Result<DataSourceDto>> PauseAsync(Guid id, bool paused, CancellationToken cancellationToken)
    {
        if (await context.DataSources.FirstOrDefaultAsync(source => source.Id == id, cancellationToken).ConfigureAwait(false) is not { } source)
        {
            return NotFound;
        }

        source.Pause(paused, clock.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return source.ToDto();
    }

    /// <summary>Tests a saved source with its own settings and credential.</summary>
    public async Task<Result<DataSourceTestResponse>> TestAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await context.DataSources.AsNoTracking().FirstOrDefaultAsync(source => source.Id == id, cancellationToken).ConfigureAwait(false) is not { } source)
        {
            return NotFound;
        }

        return catalog.Find(source.ConnectorId) is { } connector ? await ValidateAsync(connector, source.Config(), cancellationToken).ConfigureAwait(false) : Unknown(source.ConnectorId);
    }

    /// <summary>Tests settings not yet saved; a credential given is kept in the secret store for the test only.</summary>
    public async Task<Result<DataSourceTestResponse>> TestAsync(DataSourceRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (workspace.Current is not { } current)
        {
            return Error.Forbidden(PermissionErrorCodes.Forbidden, "A data source is tested in a workspace.");
        }

        if (catalog.Find(request.ConnectorId) is not { } connector)
        {
            return Unknown(request.ConnectorId);
        }

        var draft = DataSource.Create(IdFactory.System.NewGuid(), current, request, clock.GetUtcNow());
        if (draft.IsFailure)
        {
            return draft.Error;
        }

        var problems = ConnectorCatalog.SchemaProblems(connector, draft.Value.Settings);
        if (problems.Count > 0)
        {
            return new DataSourceTestResponse(false, [.. problems.Select(problem => problem.Value)]);
        }

        if (request.Credential is { } given)
        {
            var read = DataSourceCredentials.Read(given, connector);
            if (read.IsFailure)
            {
                return read.Error;
            }

            var reference = await credentials.StoreAsync(draft.Value, read.Value.Value, cancellationToken).ConfigureAwait(false);
            draft.Value.KeepCredential(read.Value.Method, reference.Value, null, null, clock.GetUtcNow());
        }

        try
        {
            return await ValidateAsync(connector, draft.Value.Config(), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await credentials.DeleteAsync(draft.Value, CancellationToken.None).ConfigureAwait(false);
        }
    }

    public async Task<Result<IReadOnlyList<LinkDto>>> LinksAsync(Guid id, CancellationToken cancellationToken)
    {
        if (!await context.DataSources.AnyAsync(source => source.Id == id, cancellationToken).ConfigureAwait(false))
        {
            return NotFound;
        }

        var links = await context.Links.AsNoTracking().Where(link => link.DataSourceId == id).OrderBy(link => link.CreatedAt).ToListAsync(cancellationToken).ConfigureAwait(false);
        var ids = links.Select(link => link.Id).ToList();
        var items = await context.SourceItems.AsNoTracking().Where(item => ids.Contains(item.LinkId)).GroupBy(item => item.LinkId)
            .Select(group => new { group.Key, Count = group.Count() }).ToDictionaryAsync(entry => entry.Key, entry => entry.Count, cancellationToken).ConfigureAwait(false);
        return links.Select(link => link.ToDto(items.GetValueOrDefault(link.Id))).ToList();
    }

    public async Task<Result<LinkDto>> CreateLinkAsync(Guid id, LinkRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await context.DataSources.AsNoTracking().FirstOrDefaultAsync(source => source.Id == id, cancellationToken).ConfigureAwait(false) is not { } source)
        {
            return NotFound;
        }

        if ((await datasets.ReadableAsync([request.Dataset], cancellationToken).ConfigureAwait(false)).Count == 0)
        {
            return new ValidationError([new("dataset", "The dataset does not exist in the workspace.")], ConnectorErrors.LinkInvalid);
        }

        var now = clock.GetUtcNow();
        var link = new Link { Id = IdFactory.System.NewGuid(), TenantId = source.TenantId, DataSourceId = id, CreatedAt = now };
        if (Link.Apply(link, request, now) is { } invalid)
        {
            return invalid;
        }

        context.Links.Add(link);

        // The first sync runs at once; the schedule takes over from then.
        SyncJob.Schedule(jobs, context, link, SyncRunKinds.Sync, IdFactory.System);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return link.ToDto(0);
    }

    public async Task<Result<LinkDto>> UpdateLinkAsync(Guid id, Guid linkId, LinkRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await context.Links.FirstOrDefaultAsync(link => link.Id == linkId && link.DataSourceId == id, cancellationToken).ConfigureAwait(false) is not { } link)
        {
            return LinkNotFound;
        }

        if (request.Dataset != link.DatasetId)
        {
            return new ValidationError([new("dataset", "A link keeps its dataset; make another link for another dataset.")], ConnectorErrors.LinkInvalid);
        }

        if (Link.Apply(link, request, clock.GetUtcNow()) is { } invalid)
        {
            return invalid;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return link.ToDto(await context.SourceItems.CountAsync(item => item.LinkId == linkId, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Deletes a link with its runs and items; the documents it brought in stay in the dataset.</summary>
    public async Task<Result> DeleteLinkAsync(Guid id, Guid linkId, CancellationToken cancellationToken)
    {
        if (await context.Links.FirstOrDefaultAsync(link => link.Id == linkId && link.DataSourceId == id, cancellationToken).ConfigureAwait(false) is not { } link)
        {
            return LinkNotFound;
        }

        context.Links.Remove(link);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    /// <summary>
    /// Asks for a sync (which also resumes one that stopped, from its checkpoint) or a rebuild: a rebuild clears the cursor
    /// and every item's fingerprint, so that everything is fetched again into the same documents.
    /// </summary>
    public async Task<Result<SyncRequestedResponse>> RequestAsync(Guid id, Guid linkId, string kind, CancellationToken cancellationToken)
    {
        if (await context.Links.FirstOrDefaultAsync(link => link.Id == linkId && link.DataSourceId == id, cancellationToken).ConfigureAwait(false) is not { } link)
        {
            return LinkNotFound;
        }

        if (kind == SyncRunKinds.Rebuild)
        {
            link.Cursor = null;
            await context.SourceItems.Where(item => item.LinkId == linkId).ExecuteUpdateAsync(set => set.SetProperty(item => item.Fingerprint, (string?)null), cancellationToken).ConfigureAwait(false);
        }

        var queued = SyncJob.Schedule(jobs, context, link, kind, IdFactory.System);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new SyncRequestedResponse(linkId, kind, queued);
    }

    /// <summary>Asks for a prune of a link, or confirms one that waits because it would remove many items.</summary>
    public async Task<Result<SyncRequestedResponse>> PruneAsync(Guid id, Guid linkId, bool confirmed, CancellationToken cancellationToken)
    {
        if (await context.Links.FirstOrDefaultAsync(link => link.Id == linkId && link.DataSourceId == id, cancellationToken).ConfigureAwait(false) is not { } link)
        {
            return LinkNotFound;
        }

        if (confirmed && link.Status != LinkStatuses.AwaitingConfirmation)
        {
            return new ValidationError([new("link", "No prune of the link waits for confirmation.")], ConnectorErrors.LinkInvalid);
        }

        PruneJob.Schedule(jobs, context, link, confirmed, IdFactory.System);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new SyncRequestedResponse(linkId, SyncRunKinds.Prune, true);
    }

    /// <summary>The links of a dataset, with the names of their data sources, as the dataset's settings show them.</summary>
    public async Task<Result<IReadOnlyList<LinkDto>>> LinksOfDatasetAsync(DatasetId dataset, CancellationToken cancellationToken)
    {
        // A dataset of another workspace, or one the caller cannot read, is not found, as on every route naming one.
        if ((await datasets.ReadableAsync([dataset], cancellationToken).ConfigureAwait(false)).Count == 0)
        {
            return NotFoundDataset;
        }

        var links = await context.Links.AsNoTracking().Where(link => link.DatasetId == dataset).OrderBy(link => link.CreatedAt).Take(500).ToListAsync(cancellationToken).ConfigureAwait(false);
        var sources = links.Select(link => link.DataSourceId).Distinct().ToList();
        var names = await context.DataSources.AsNoTracking().Where(source => sources.Contains(source.Id)).ToDictionaryAsync(source => source.Id, source => source.Name, cancellationToken).ConfigureAwait(false);
        var ids = links.Select(link => link.Id).ToList();
        var items = await context.SourceItems.AsNoTracking().Where(item => ids.Contains(item.LinkId)).GroupBy(item => item.LinkId)
            .Select(group => new { group.Key, Count = group.Count() }).ToDictionaryAsync(entry => entry.Key, entry => entry.Count, cancellationToken).ConfigureAwait(false);
        return Result.Success<IReadOnlyList<LinkDto>>([.. links.Select(link => link.ToDto(items.GetValueOrDefault(link.Id)) with { DataSourceName = names.GetValueOrDefault(link.DataSourceId) })]);
    }

    private static ValidationError Unknown(string? connector) => new([new("connectorId", $"No enabled connector is '{connector}'.")], ConnectorErrors.ConnectorUnknown);

    // The settings checked against the connector's schema, and the credential given kept in the secret store.
    private async Task<Result> KeepAsync(DataSource source, IDataSourceConnector connector, DataSourceRequest request, CancellationToken cancellationToken)
    {
        var problems = ConnectorCatalog.SchemaProblems(connector, source.Settings);
        if (problems.Count > 0)
        {
            return new ValidationError(problems, ConnectorErrors.DataSourceInvalid);
        }

        if (request.Credential is { } given)
        {
            var read = DataSourceCredentials.Read(given, connector);
            if (read.IsFailure)
            {
                return read.Error;
            }

            var reference = await credentials.StoreAsync(source, read.Value.Value, cancellationToken).ConfigureAwait(false);
            source.KeepCredential(read.Value.Method, reference.Value, null, null, clock.GetUtcNow());
        }

        return Result.Success();
    }

    private static async Task<Result<DataSourceTestResponse>> ValidateAsync(IDataSourceConnector connector, ConnectorConfig config, CancellationToken cancellationToken)
    {
        var problems = ConnectorCatalog.SchemaProblems(connector, config.Settings);
        if (problems.Count > 0)
        {
            return new DataSourceTestResponse(false, [.. problems.Select(problem => problem.Value)]);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TestTimeout);
        try
        {
            var outcome = await connector.ValidateAsync(config, timeout.Token).ConfigureAwait(false);
            return new DataSourceTestResponse(outcome.IsValid, [.. outcome.Issues.Select(issue => string.IsNullOrEmpty(issue.Field) ? issue.Message : $"{issue.Field}: {issue.Message}")]);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new DataSourceTestResponse(false, [$"The source did not answer within {TestTimeout.TotalSeconds} seconds."]);
        }
        catch (Abstractions.Errors.AuthenticationPortException failure)
        {
            return new DataSourceTestResponse(false, [$"The source refused the credential: {failure.Message}"]);
        }
        catch (Abstractions.Errors.PortException failure)
        {
            return new DataSourceTestResponse(false, [$"The source could not be reached: {failure.Message}"]);
        }
    }
}
