using PrismRag.Abstractions.Access;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Http;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Telemetry;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Platform.Contracts;
using PrismRag.Platform.Domain;
using PrismRag.Platform.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Platform.Application;

/// <summary>
/// A workspace's trace export as it is kept: a row of <c>workspace_settings</c> under <see cref="TraceExportService.Key"/>,
/// which is not a runtime setting of the catalogue, with the headers in the secret store.
/// </summary>
/// <param name="Endpoint">The address as given.</param>
/// <param name="HeaderNames">The names of the headers, for showing them masked without revealing them.</param>
/// <param name="Headers">The reference of the secret that holds the headers as a JSON object, when there are any.</param>
internal sealed record StoredTraceExport(string Endpoint, IReadOnlyList<string> HeaderNames, string? Headers);

/// <summary>
/// A workspace's own OTLP endpoint (FR-ADM-009, design document 07, section 7.3): read with its headers masked, set with
/// the headers stored as a secret of the workspace, removed, and tested. A change is put in force on this host at once,
/// and on every other host through the settings' change notification, which <see cref="TraceExportLoader"/> listens to.
/// The workspace's owners and admins manage it, as the routes require.
/// </summary>
internal sealed class TraceExportService(
    PlatformDbContext context,
    ISecretStore secrets,
    IWorkspaceContext workspace,
    WorkspaceTraceExportRegistry registry,
    SettingsService settings,
    IOptions<OutboundHttpOptions> outbound,
    TimeProvider clock)
{
    /// <summary>The key of the row in <c>workspace_settings</c>.</summary>
    public const string Key = "telemetry.trace_export";

    /// <summary>The longest address accepted.</summary>
    public const int MaximumEndpointLength = 2000;

    /// <summary>The longest header value accepted.</summary>
    public const int MaximumHeaderLength = 4096;

    private static readonly Error _notFound = Error.NotFound(TraceExportErrorCodes.NotFound, "The workspace has no trace export endpoint.");

    // Headers the exporter sets itself, or that would change what the request is.
    private static readonly HashSet<string> _reserved = new(StringComparer.OrdinalIgnoreCase) { "Host", "Content-Type", "Content-Length", "Content-Encoding", "Transfer-Encoding", "Connection", "Expect", "Upgrade", "TE", "Trailer" };

    public async Task<Result<TraceExportResponse>> GetAsync(WorkspaceId named, CancellationToken cancellationToken)
    {
        if (Mismatch(named) is { } mismatch)
        {
            return mismatch;
        }

        return await RowAsync(named, cancellationToken).ConfigureAwait(false) is { } row && Parse(row.Value) is { } stored
            ? Response(stored, row.UpdatedAt)
            : _notFound;
    }

    public async Task<Result<TraceExportResponse>> SetAsync(WorkspaceId named, SetTraceExportRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Mismatch(named) is { } mismatch)
        {
            return mismatch;
        }

        var row = await RowAsync(named, cancellationToken).ConfigureAwait(false);
        var previous = row is null ? null : Parse(row.Value);
        var stored = previous?.Headers is { } kept ? await RevealAsync(kept, cancellationToken).ConfigureAwait(false) : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Null keeps the headers; a masked value keeps that header's stored value.
        var headers = request.Headers is null
            ? stored
            : request.Headers.ToDictionary(
                header => header.Key.Trim(),
                header => header.Value == TraceExportHeaders.Mask && stored.TryGetValue(header.Key.Trim(), out var value) ? value : header.Value,
                StringComparer.OrdinalIgnoreCase);
        if (Check(request.Endpoint, headers, outbound.Value) is { } invalid)
        {
            return invalid;
        }

        var endpoint = request.Endpoint.Trim();
        var reference = headers.Count == 0
            ? null
            : (await secrets.StoreAsync(SecretScope.ForWorkspace(named), "trace-export/headers", JsonSerializer.Serialize(headers), cancellationToken).ConfigureAwait(false)).Value;
        var next = new StoredTraceExport(endpoint, [.. headers.Keys.Order(StringComparer.OrdinalIgnoreCase)], reference);
        var now = clock.GetUtcNow();
        var json = JsonSerializer.Serialize(next);
        if (row is null)
        {
            row = new WorkspaceSetting(named, Key, json, now);
            context.WorkspaceSettings.Add(row);
        }
        else
        {
            row.Change(json, now);
        }

        await SaveAndNotifyAsync(named, cancellationToken).ConfigureAwait(false);
        if (previous?.Headers is { } old)
        {
            await secrets.DeleteAsync(new SecretRef(old), cancellationToken).ConfigureAwait(false);
        }

        registry.Set(named, new TraceExportTarget(new Uri(endpoint, UriKind.Absolute), headers));
        return Response(next, now);
    }

    public async Task<Result> DeleteAsync(WorkspaceId named, CancellationToken cancellationToken)
    {
        if (Mismatch(named) is { } mismatch)
        {
            return mismatch;
        }

        if (await RowAsync(named, cancellationToken).ConfigureAwait(false) is not { } row)
        {
            return _notFound;
        }

        var stored = Parse(row.Value);
        context.WorkspaceSettings.Remove(row);
        await SaveAndNotifyAsync(named, cancellationToken).ConfigureAwait(false);
        if (stored?.Headers is { } reference)
        {
            await secrets.DeleteAsync(new SecretRef(reference), cancellationToken).ConfigureAwait(false);
        }

        registry.Remove(named);
        return Result.Success();
    }

    public async Task<Result<TraceExportTestResponse>> TestAsync(WorkspaceId named, CancellationToken cancellationToken)
    {
        if (Mismatch(named) is { } mismatch)
        {
            return mismatch;
        }

        if (await RowAsync(named, cancellationToken).ConfigureAwait(false) is not { } row || Parse(row.Value) is not { } stored)
        {
            return _notFound;
        }

        var headers = stored.Headers is { } reference ? await RevealAsync(reference, cancellationToken).ConfigureAwait(false) : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var probe = await registry.TestAsync(new TraceExportTarget(new Uri(stored.Endpoint, UriKind.Absolute), headers), cancellationToken).ConfigureAwait(false);
        return new TraceExportTestResponse(probe.Reachable, probe.Status, probe.Error);
    }

    /// <summary>The stored value of a row, or null when it cannot be read.</summary>
    public static StoredTraceExport? Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<StoredTraceExport>(json) is { Endpoint.Length: > 0 } stored ? stored : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The first problem of an endpoint and its headers, or null when they may be used.</summary>
    public static ValidationError? Check(string? endpoint, IReadOnlyDictionary<string, string> headers, OutboundHttpOptions outbound)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(outbound);
        var errors = new List<KeyValuePair<string, string>>();
        var trimmed = endpoint?.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var url) || trimmed!.Length > MaximumEndpointLength || !string.IsNullOrEmpty(url.UserInfo) || !string.IsNullOrEmpty(url.Query) || !string.IsNullOrEmpty(url.Fragment))
        {
            errors.Add(new("endpoint", $"Give an absolute address of at most {MaximumEndpointLength} characters, without credentials, query or fragment."));
        }
        else
        {
            var allowed = outbound.AllowPrivateNetworks || outbound.AllowedHosts.Any(host => string.Equals(host, url.Host, StringComparison.OrdinalIgnoreCase));
            if (!(url.Scheme == Uri.UriSchemeHttps || (allowed && url.Scheme == Uri.UriSchemeHttp)))
            {
                errors.Add(new("endpoint", "Give an https address."));
            }
            else if (!allowed && (url.IsLoopback || (System.Net.IPAddress.TryParse(url.DnsSafeHost, out var address) && PrismRag.Infrastructure.Resilience.SsrfGuard.IsPrivate(address))))
            {
                errors.Add(new("endpoint", "The address is on a private network, which the trace export may not reach."));
            }
        }

        if (headers.Count > TraceExportHeaders.MaximumCount)
        {
            errors.Add(new("headers", $"Give at most {TraceExportHeaders.MaximumCount} headers."));
        }

        foreach (var (name, value) in headers)
        {
            if (name.Length is 0 or > 100 || !name.All(IsTokenCharacter) || _reserved.Contains(name))
            {
                errors.Add(new("headers", $"'{name}' is not a header name the export may send."));
            }
            else if (string.IsNullOrEmpty(value) || value.Length > MaximumHeaderLength || value.Any(character => character is '\r' or '\n' or '\0') || value == TraceExportHeaders.Mask)
            {
                // The message names the header, never its value.
                errors.Add(new($"headers.{name}", $"Give a value of 1 to {MaximumHeaderLength} characters on one line."));
            }
        }

        return errors.Count == 0 ? null : new ValidationError(errors, TraceExportErrorCodes.Invalid);
    }

    private static bool IsTokenCharacter(char character) =>
        char.IsAsciiLetterOrDigit(character) || "!#$%&'*+-.^_`|~".Contains(character, StringComparison.Ordinal);

    private static TraceExportResponse Response(StoredTraceExport stored, DateTimeOffset updatedAt) =>
        new(
            stored.Endpoint,
            TraceExportTarget.TracesOf(new Uri(stored.Endpoint, UriKind.Absolute)).ToString(),
            stored.HeaderNames.ToDictionary(name => name, _ => TraceExportHeaders.Mask, StringComparer.OrdinalIgnoreCase),
            updatedAt);

    // The route names the workspace; the row-level security and the stored secret are the request's workspace's, so the two must agree.
    private Error? Mismatch(WorkspaceId named) =>
        workspace.Current == named
            ? null
            : Error.Validation(TraceExportErrorCodes.WorkspaceMismatch, $"The path names another workspace than the one the request acts in; name it in the {WorkspaceHeaders.WorkspaceId} header too.");

    private Task<WorkspaceSetting?> RowAsync(WorkspaceId named, CancellationToken cancellationToken) =>
        context.WorkspaceSettings.SingleOrDefaultAsync(setting => setting.Key == Key && setting.WorkspaceId == named, cancellationToken);

    private async Task<Dictionary<string, string>> RevealAsync(string reference, CancellationToken cancellationToken) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(await secrets.RevealAsync(new SecretRef(reference), cancellationToken).ConfigureAwait(false)) is { } headers
            ? new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    // Saves the change and tells every host in its transaction, as a change of a setting does.
    private async Task SaveAndNotifyAsync(WorkspaceId named, CancellationToken cancellationToken)
    {
        var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await context.Database.ExecuteSqlRawAsync(PostgresDialect.Instance.Notify("channel", "payload"), [new NpgsqlParameter("channel", SettingsService.Channel), new NpgsqlParameter("payload", SettingsService.Payload(Key, named))], cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        settings.Evict(Key, named);
    }
}

/// <summary>
/// Puts the workspaces' trace export endpoints in force on this host: all of them when the host starts, and again when
/// one changes on any host (the settings' change notification) or the notifications were lost. It reads every
/// workspace's row in a system scope, which is audited with its reason.
/// </summary>
internal sealed partial class TraceExportLoader(IServiceProvider services, SettingsService settings, ILogger<TraceExportLoader> logger) : BackgroundService
{
    // At most one load waits behind the one running: changes that come together are loaded together.
    private readonly System.Threading.Channels.Channel<bool> _changed = System.Threading.Channels.Channel.CreateBounded<bool>(new System.Threading.Channels.BoundedChannelOptions(1) { FullMode = System.Threading.Channels.BoundedChannelFullMode.DropWrite });

    /// <summary>Completed after the first load, for tests.</summary>
    public Task Loaded => _loaded.Task;

    private readonly TaskCompletionSource _loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Reads every workspace's endpoint and makes the registry hold exactly those.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (services.GetService<PersistenceOptions>() is null || services.GetService<WorkspaceTraceExportRegistry>() is not { } registry)
        {
            return;
        }

        var targets = new Dictionary<WorkspaceId, TraceExportTarget>();
        await using (var scope = services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var secrets = scope.ServiceProvider.GetRequiredService<ISecretStore>();
            using (scope.ServiceProvider.GetRequiredService<SystemScope>().Begin("Loads the workspaces' trace export endpoints (FR-ADM-009)"))
            {
                var rows = await context.WorkspaceSettings.AsNoTracking().AcrossWorkspaces().Where(setting => setting.Key == TraceExportService.Key).ToListAsync(cancellationToken).ConfigureAwait(false);
                foreach (var row in rows)
                {
                    if (TraceExportService.Parse(row.Value) is not { } stored || !Uri.TryCreate(stored.Endpoint, UriKind.Absolute, out var endpoint))
                    {
                        continue;
                    }

                    var headers = stored.Headers is { } reference
                        ? JsonSerializer.Deserialize<Dictionary<string, string>>(await secrets.RevealAsync(new SecretRef(reference), cancellationToken).ConfigureAwait(false)) ?? []
                        : [];
                    targets[row.WorkspaceId] = new TraceExportTarget(endpoint, headers);
                }
            }
        }

        registry.Replace(targets);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        settings.Changed += OnChanged;
        try
        {
            // The first load runs at once; each change asks for another.
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await LoadAsync(stoppingToken).ConfigureAwait(false);
                    _loaded.TrySetResult();
                }
                catch (Exception exception) when (exception is System.Data.Common.DbException or InvalidOperationException or JsonException or TimeoutException or Abstractions.Errors.PortException)
                {
                    LogLoadFailed(logger, exception);
                }

                await _changed.Reader.ReadAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host stops.
        }
        finally
        {
            settings.Changed -= OnChanged;
        }
    }

    private void OnChanged(string key)
    {
        if (key is TraceExportService.Key or SettingsService.AllSettings)
        {
            _changed.Writer.TryWrite(true);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The workspaces' trace export endpoints could not be loaded; they are loaded again on the next change")]
    private static partial void LogLoadFailed(ILogger logger, Exception exception);
}
