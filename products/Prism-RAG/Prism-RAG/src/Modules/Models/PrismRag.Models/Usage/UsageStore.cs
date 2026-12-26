using System.Data.Common;
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Operations;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Models.Contracts;
using PrismRag.Models.Infrastructure;
using PrismRag.Platform.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Models.Usage;

/// <summary>The usage options, under <c>Prism:Rag:Models:Usage</c>.</summary>
internal sealed class UsageOptions
{
    public const string Section = "Prism:Rag:Models:Usage";

    /// <summary>The months of usage events kept, the current one included; the daily roll-up is kept beyond them.</summary>
    public int EventRetentionMonths { get; init; } = 13;

    /// <summary>How often the scheduler role rolls the events of yesterday and today up into the daily table.</summary>
    public TimeSpan RollupInterval { get; init; } = TimeSpan.FromHours(1);
}

/// <summary>One metered call, as <c>usage_events</c> holds it (design document 02, section 4.2): partitioned by month.</summary>
[AppendOnlyRow]
internal sealed class UsageEventRow : IWorkspaceOwned
{
    public long Id { get; private set; }

    public DateTimeOffset OccurredAt { get; init; }

    public WorkspaceId WorkspaceId { get; init; }

    public Guid? UserId { get; init; }

    public string Kind { get; init; } = string.Empty;

    public string? Feature { get; init; }

    public string? ResourceId { get; init; }

    public string Provider { get; init; } = string.Empty;

    public string? Instance { get; init; }

    public string? Model { get; init; }

    public long InputTokens { get; init; }

    public long OutputTokens { get; init; }

    public long CachedTokens { get; init; }

    public long ReasoningTokens { get; init; }

    public double Units { get; init; }

    public long DurationMs { get; init; }

    public string Outcome { get; init; } = string.Empty;

    public static UsageEventRow From(UsageRecord record) => new()
    {
        OccurredAt = record.OccurredAt,
        WorkspaceId = record.Workspace,
        UserId = record.User?.Value,
        Kind = Name(record.Kind),
        Feature = record.Source,
        ResourceId = record.Resource,
        Provider = record.Provider,
        Instance = record.Instance,
        Model = record.Model,
        InputTokens = record.InputTokens,
        OutputTokens = record.OutputTokens,
        CachedTokens = record.CachedInputTokens,
        ReasoningTokens = record.ReasoningTokens,
        Units = record.Units,
        DurationMs = (long)record.Duration.TotalMilliseconds,
        Outcome = record.Outcome switch
        {
            UsageOutcome.Succeeded => "succeeded",
            UsageOutcome.Cancelled => "cancelled",
            UsageOutcome.FailedOver => "failover",
            _ => "failed",
        },
    };

    private static string Name(UsageKind kind) => kind switch
    {
        UsageKind.Chat => "chat",
        UsageKind.Embedding => "embedding",
        UsageKind.Rerank => "rerank",
        UsageKind.SpeechToText => "speech-to-text",
        UsageKind.TextToSpeech => "text-to-speech",
        UsageKind.DocumentOcr => "document-ocr",
        UsageKind.WebSearch => "web-search",
        UsageKind.DocumentUpload => UsageKinds.DocumentUpload,
        UsageKind.DocumentPages => UsageKinds.DocumentPages,
        _ => "sandbox",
    };
}

/// <summary>A day's use by kind, feature, model and user, as <c>usage_daily</c> holds it; the scheduler role rolls it up.</summary>
internal sealed class UsageDailyRow : IWorkspaceOwned
{
    public WorkspaceId WorkspaceId { get; init; }

    public DateOnly Day { get; init; }

    public string Kind { get; init; } = string.Empty;

    public string Feature { get; init; } = string.Empty;

    public string Provider { get; init; } = string.Empty;

    public string Instance { get; init; } = string.Empty;

    public string Model { get; init; } = string.Empty;

    public Guid UserId { get; init; }

    public long Calls { get; init; }

    public long Failures { get; init; }

    public long InputTokens { get; init; }

    public long OutputTokens { get; init; }

    public long CachedTokens { get; init; }

    public long ReasoningTokens { get; init; }

    public long DurationMs { get; init; }

    /// <summary>The units other than tokens: the bytes of uploaded documents, the pages parsed.</summary>
    public double Units { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }
}

[EntityConfigurationFor(typeof(ModelsDbContext))]
internal sealed class UsageEventConfiguration : IEntityTypeConfiguration<UsageEventRow>
{
    public void Configure(EntityTypeBuilder<UsageEventRow> builder)
    {
        // The table is partitioned by month and made by the migration's own statement; the key holds the partition key.
        builder.ToTable(UsageTables.Events);
        builder.HasKey(row => new { row.Id, row.OccurredAt });
        builder.Property(row => row.Id).HasDefaultValueSql("nextval('usage_events_sequence')").ValueGeneratedOnAdd();
        builder.Property(row => row.Kind).HasMaxLength(30);
        builder.Property(row => row.Feature).HasMaxLength(100);
        builder.Property(row => row.ResourceId).HasMaxLength(200);
        builder.Property(row => row.Provider).HasMaxLength(100);
        builder.Property(row => row.Instance).HasMaxLength(100);
        builder.Property(row => row.Model).HasMaxLength(InstanceModelNames.MaximumLength);
        builder.Property(row => row.Outcome).HasMaxLength(10);
    }
}

[EntityConfigurationFor(typeof(ModelsDbContext))]
internal sealed class UsageDailyConfiguration : IEntityTypeConfiguration<UsageDailyRow>
{
    public void Configure(EntityTypeBuilder<UsageDailyRow> builder)
    {
        builder.ToTable(UsageTables.Daily);
        builder.HasKey(row => new { row.WorkspaceId, row.Day, row.Kind, row.Feature, row.Provider, row.Instance, row.Model, row.UserId });
        builder.Property(row => row.Kind).HasMaxLength(30);
        builder.Property(row => row.Feature).HasMaxLength(100);
        builder.Property(row => row.Provider).HasMaxLength(100);
        builder.Property(row => row.Instance).HasMaxLength(100);
        builder.Property(row => row.Model).HasMaxLength(InstanceModelNames.MaximumLength);
    }
}

/// <summary>The kinds of usage that are not model calls, as <c>usage_events</c> names them (FR-ADM-006).</summary>
internal static class UsageKinds
{
    /// <summary>A document uploaded; its bytes are the units.</summary>
    public const string DocumentUpload = "document-upload";

    /// <summary>A document parsed; its pages are the units.</summary>
    public const string DocumentPages = "document-pages";
}

/// <summary>The names of the usage tables.</summary>
internal static class UsageTables
{
    public const string Events = "usage_events";

    public const string Daily = "usage_daily";
}

/// <summary>The longest model name the usage tables keep, the same as the instances' models.</summary>
internal static class InstanceModelNames
{
    public const int MaximumLength = Domain.InstanceModel.MaximumNameLength;
}

/// <summary>
/// The default usage sink (WP-2.7): writes each batch to <c>usage_events</c>, the records of each workspace in that
/// workspace's scope, so that row-level security admits them, and a large batch in chunks. What it wrote is added to the
/// workspace's quota counters of tokens and pages a month (WP-9.3), when the host has the quota service. The records of a
/// workspace whose deletion was requested are dropped: the gateway flushes its records a moment after the call, which can
/// be after the workspace's deletion job removed its usage, and nothing may be written for it again (NFR-PRIV-003).
/// </summary>
internal sealed class DatabaseUsageSink(IServiceScopeFactory scopes, IQuotaService? quotas = null, IWorkspaceDirectory? workspaces = null) : IUsageSink
{
    /// <summary>The most rows one save inserts.</summary>
    public const int ChunkSize = 500;

    public async Task WriteAsync(IReadOnlyList<UsageRecord> batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(batch);
        foreach (var workspace in batch.GroupBy(record => record.Workspace))
        {
            if (workspaces is not null && !await workspaces.IsActiveAsync(workspace.Key, cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            foreach (var chunk in workspace.Chunk(ChunkSize))
            {
                await using var scope = scopes.CreateAsyncScope();
                using var opened = WorkspaceScope.Begin(workspace.Key);
                var context = scope.ServiceProvider.GetRequiredService<ModelsDbContext>();
                context.UsageEvents.AddRange(chunk.Select(UsageEventRow.From));
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }

            if (quotas is not null)
            {
                try
                {
                    await CountAsync(quotas, workspace.Key, [.. workspace], cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is DbException or DbUpdateException or InvalidOperationException)
                {
                    // The records are kept; trying the batch again would write them twice. The counters miss this batch.
                }
            }
        }
    }

    /// <summary>The tokens of the model calls and the pages parsed, added to the month's counters of the quotas.</summary>
    public static async Task CountAsync(IQuotaService quotas, WorkspaceId workspace, IReadOnlyList<UsageRecord> records, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(quotas);
        var tokens = records.Where(record => record.Kind is not (UsageKind.DocumentUpload or UsageKind.DocumentPages)).Sum(record => record.InputTokens + record.OutputTokens);
        var pages = (long)records.Where(record => record.Kind == UsageKind.DocumentPages).Sum(record => record.Units);
        await quotas.RecordAsync(workspace, QuotaKind.TokensPerMonth, tokens, cancellationToken).ConfigureAwait(false);
        await quotas.RecordAsync(workspace, QuotaKind.PagesPerMonth, pages, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Rolls the usage events of yesterday and today up into <c>usage_daily</c> (WP-2.7). Each run counts the two days
/// again from their events and replaces what the table held for them, so a run that repeats counts nothing twice, and an
/// event that arrived late for yesterday is counted by the next run. It works across workspaces, in a system scope.
/// </summary>
internal sealed class UsageRollup(IServiceScopeFactory scopes, SystemScope system, TimeProvider timeProvider)
{
    private const string Rollup = """
        INSERT INTO usage_daily (workspace_id, day, kind, feature, provider, instance, model, user_id, calls, failures, input_tokens, output_tokens, cached_tokens, reasoning_tokens, duration_ms, units, updated_at)
        SELECT workspace_id, (occurred_at AT TIME ZONE 'UTC')::date, kind, coalesce(feature, ''), provider, coalesce(instance, ''), coalesce(model, ''),
               coalesce(user_id, '00000000-0000-0000-0000-000000000000'::uuid),
               count(*), count(*) FILTER (WHERE outcome <> 'succeeded'),
               sum(input_tokens), sum(output_tokens), sum(cached_tokens), sum(reasoning_tokens), sum(duration_ms), sum(units), @now
        FROM usage_events
        WHERE occurred_at >= @from AND occurred_at < @to
        GROUP BY 1, 2, 3, 4, 5, 6, 7, 8
        ON CONFLICT (workspace_id, day, kind, feature, provider, instance, model, user_id) DO UPDATE SET
            calls = EXCLUDED.calls, failures = EXCLUDED.failures, input_tokens = EXCLUDED.input_tokens, output_tokens = EXCLUDED.output_tokens,
            cached_tokens = EXCLUDED.cached_tokens, reasoning_tokens = EXCLUDED.reasoning_tokens, duration_ms = EXCLUDED.duration_ms, units = EXCLUDED.units, updated_at = EXCLUDED.updated_at
        """;

    /// <summary>Rolls up yesterday and today; answers how many day lines were written.</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var today = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        await using var scope = scopes.CreateAsyncScope();
        using var opened = system.Begin("usage.rollup: the daily usage of every workspace");
        var context = scope.ServiceProvider.GetRequiredService<ModelsDbContext>();
        return await context.Database.ExecuteSqlRawAsync(
            Rollup,
            [
                new Npgsql.NpgsqlParameter("from", today.AddDays(-1)),
                new Npgsql.NpgsqlParameter("to", today.AddDays(1)),
                new Npgsql.NpgsqlParameter("now", now),
            ],
            cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Runs <see cref="UsageRollup"/> on the scheduler role: when the host starts and every <see cref="UsageOptions.RollupInterval"/>.</summary>
internal sealed partial class UsageRollupService(UsageRollup rollup, IOptions<UsageOptions> options, TimeProvider timeProvider, ILogger<UsageRollupService> logger, HostRoleOptions? roles = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // A host without roles, such as a test host, is not the scheduler.
        if (roles is null || !roles.Roles.HasFlag(HostRoles.Scheduler))
        {
            return;
        }

        using var timer = new PeriodicTimer(options.Value.RollupInterval, timeProvider);
        do
        {
            try
            {
                var lines = await rollup.RunAsync(stoppingToken).ConfigureAwait(false);
                LogRolledUp(logger, lines);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Rolled up {Lines} lines of daily usage.")]
    private static partial void LogRolledUp(ILogger logger, int lines);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "The roll-up of daily usage failed; the next run tries again.")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}

internal sealed record UsageReportQuery(WorkspaceId Workspace, DateOnly From, DateOnly To, string? Feature, string? Model) : IQuery<UsageReportResponse>;

/// <summary>
/// A workspace's usage over a period (FR-MOD-014, FR-ADM-006): from the events for the months they are kept, and from the
/// daily roll-up for days before them, by day, feature, model and user; the documents uploaded and the pages parsed,
/// which reach the sink as usage records of their own kinds, are counted apart from the model calls. A period ends on
/// its last day, and is a year at most.
/// </summary>
internal sealed class UsageReportHandler(ModelsDbContext context, IOptions<UsageOptions> options, TimeProvider timeProvider) : IQueryHandler<UsageReportQuery, UsageReportResponse>
{
    /// <summary>The longest period a report covers.</summary>
    public const int MaximumDays = 366;

    private const string Report = """
        SELECT day, feature, provider, instance, model, nullif(user_id, '00000000-0000-0000-0000-000000000000'::uuid) AS user_id,
               sum(calls), sum(failures), sum(input_tokens), sum(output_tokens), sum(cached_tokens), sum(reasoning_tokens), sum(duration_ms),
               sum(documents), sum(pages), sum(storage_bytes)
        FROM (
            SELECT (occurred_at AT TIME ZONE 'UTC')::date AS day, coalesce(feature, '') AS feature, provider, coalesce(instance, '') AS instance, coalesce(model, '') AS model,
                   coalesce(user_id, '00000000-0000-0000-0000-000000000000'::uuid) AS user_id,
                   CASE WHEN kind IN (@upload, @pages) THEN 0 ELSE 1 END::bigint AS calls,
                   CASE WHEN kind IN (@upload, @pages) OR outcome = 'succeeded' THEN 0 ELSE 1 END::bigint AS failures,
                   input_tokens, output_tokens, cached_tokens, reasoning_tokens, duration_ms,
                   CASE WHEN kind = @upload THEN 1 ELSE 0 END::bigint AS documents,
                   CASE WHEN kind = @pages THEN units ELSE 0 END::bigint AS pages,
                   CASE WHEN kind = @upload THEN units ELSE 0 END::bigint AS storage_bytes
            FROM usage_events
            WHERE workspace_id = @workspace AND occurred_at >= @eventsFrom AND occurred_at < @to
            UNION ALL
            SELECT day, feature, provider, instance, model, user_id,
                   CASE WHEN kind IN (@upload, @pages) THEN 0 ELSE calls END, CASE WHEN kind IN (@upload, @pages) THEN 0 ELSE failures END,
                   input_tokens, output_tokens, cached_tokens, reasoning_tokens, duration_ms,
                   CASE WHEN kind = @upload THEN calls ELSE 0 END, CASE WHEN kind = @pages THEN units ELSE 0 END::bigint, CASE WHEN kind = @upload THEN units ELSE 0 END::bigint
            FROM usage_daily
            WHERE workspace_id = @workspace AND day >= @fromDay AND day < @dailyTo
        ) usage
        WHERE (@feature::text IS NULL OR feature = @feature::text) AND (@model::text IS NULL OR model = @model::text)
        GROUP BY day, feature, provider, instance, model, user_id
        ORDER BY day, feature, provider, instance, model, user_id
        """;

    public async Task<Result<UsageReportResponse>> HandleAsync(UsageReportQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.To < query.From || query.To.DayNumber - query.From.DayNumber >= MaximumDays)
        {
            return new ValidationError([new("to", $"Choose a period whose end is not before its start, of {MaximumDays} days at most.")], UsageErrorCodes.RangeInvalid);
        }

        // The events are kept for whole months; before the oldest kept month, the daily roll-up answers.
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var keptFrom = new DateOnly(now.Year, now.Month, 1).AddMonths(-(options.Value.EventRetentionMonths - 1));
        var eventsFrom = query.From > keptFrom ? query.From : keptFrom;
        var toExclusive = query.To.AddDays(1);
        var lines = new List<UsageReportLine>();
        var connection = context.Database.GetDbConnection();
        await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = Report;
            Add(command, "workspace", query.Workspace.Value);
            Add(command, "eventsFrom", Start(eventsFrom));
            Add(command, "to", Start(toExclusive));
            Add(command, "fromDay", query.From);
            Add(command, "dailyTo", keptFrom < toExclusive ? keptFrom : toExclusive);
            Add(command, "feature", (object?)query.Feature ?? DBNull.Value);
            Add(command, "model", (object?)query.Model ?? DBNull.Value);
            Add(command, "upload", UsageKinds.DocumentUpload);
            Add(command, "pages", UsageKinds.DocumentPages);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                lines.Add(new UsageReportLine(
                    DateOnly.FromDateTime(reader.GetDateTime(0)),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    await reader.IsDBNullAsync(5, cancellationToken).ConfigureAwait(false) ? null : reader.GetGuid(5),
                    reader.GetInt64(6),
                    reader.GetInt64(7),
                    reader.GetInt64(8),
                    reader.GetInt64(9),
                    reader.GetInt64(10),
                    reader.GetInt64(11),
                    reader.GetInt64(12),
                    reader.GetInt64(13),
                    reader.GetInt64(14),
                    reader.GetInt64(15)));
            }
        }
        finally
        {
            await context.Database.CloseConnectionAsync().ConfigureAwait(false);
        }

        var totals = new UsageTotals(
            lines.Sum(line => line.Calls),
            lines.Sum(line => line.Failures),
            lines.Sum(line => line.InputTokens),
            lines.Sum(line => line.OutputTokens),
            lines.Sum(line => line.CachedTokens),
            lines.Sum(line => line.ReasoningTokens),
            lines.Sum(line => line.DurationMilliseconds),
            lines.Sum(line => line.Documents),
            lines.Sum(line => line.Pages),
            lines.Sum(line => line.StorageBytes));
        return new UsageReportResponse(query.From, query.To, lines, totals);
    }

    private static DateTimeOffset Start(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}

/// <summary>A usage report as comma-separated values, one line per report line, with a header.</summary>
internal static class UsageCsv
{
    public const string Header = "day,feature,provider,instance,model,user_id,calls,failures,input_tokens,output_tokens,cached_tokens,reasoning_tokens,duration_ms,documents,pages,storage_bytes";

    public static string Write(UsageReportResponse report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var csv = new StringBuilder(Header).Append('\n');
        foreach (var line in report.Lines)
        {
            csv.AppendJoin(',',
                    line.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    Field(line.Feature),
                    Field(line.Provider),
                    Field(line.Instance),
                    Field(line.Model),
                    line.UserId?.ToString() ?? string.Empty,
                    Number(line.Calls),
                    Number(line.Failures),
                    Number(line.InputTokens),
                    Number(line.OutputTokens),
                    Number(line.CachedTokens),
                    Number(line.ReasoningTokens),
                    Number(line.DurationMilliseconds),
                    Number(line.Documents),
                    Number(line.Pages),
                    Number(line.StorageBytes))
                .Append('\n');
        }

        return csv.ToString();
    }

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    // A field with a comma, a quote or a line break is quoted, its quotes doubled; one that a spreadsheet would read as
    // a formula is prefixed with a quote.
    private static string Field(string value)
    {
        var safe = value.Length > 0 && value[0] is '=' or '+' or '-' or '@' ? "'" + value : value;
        return safe.AsSpan().IndexOfAny(",\"\n\r") >= 0 ? "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : safe;
    }
}
