using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Prism.Agents.Audit;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Cli;

/// <summary><c>prism-agents audit verify</c>, <c>audit export</c> and <c>audit purge</c> (SEC-14, SEC-15; design 09, section 8): verify a
/// tenant's chain in the database or an export on disk, export a range, and purge the records past audit retention, which leaves each chain
/// verifiable from its anchor.</summary>
internal static class AuditCommands
{
    /// <summary>The retention of audit records when <c>--before</c> and <c>--retention-months</c> are not given (design 02, section 10).</summary>
    public const int DefaultRetentionMonths = 24;

    private static readonly CliOption ConnectionOption = new("connection", "The application role's connection string; the tool writes the record of what it did with it.");
    private static readonly CliOption TenantOption = new("tenant", "The tenant whose chain it is; $system for the chain of what belongs to no tenant.");
    private static readonly CliOption FromOption = new("from", "The first sequence of the range; 1 when not given.");
    private static readonly CliOption ToOption = new("to", "The last sequence of the range; the end of the chain when not given.");
    private static readonly CliOption InsecureOption = new("allow-insecure-transport", "Connects without TLS, for a database on the same host only.", TakesValue: false);

    public static CliCommand Verify { get; } = new("audit verify", "Verifies a tenant's audit chain in the database, or an exported file, and names the first broken sequence.",
        [ConnectionOption, TenantOption, FromOption, ToOption, new("file", "An export to verify by itself, instead of a chain in the database."), InsecureOption], VerifyAsync);

    public static CliCommand Export { get; } = new("audit export", "Exports a range of a tenant's audit chain as newline-delimited JSON that verifies by itself.",
        [ConnectionOption, TenantOption, FromOption, ToOption, new("output", "The file to write; - for the standard output."), InsecureOption], ExportAsync);

    public static CliCommand Purge { get; } = new("audit purge", "Removes the audit records older than the retention, by whole months, under the owner's connection, and writes each chain's anchor.",
    [
        new("connection", "The owner's connection string, which alone may delete an audit record."),
        new("before", "Removes the records older than the first day of this date's month, such as 2025-01-01."),
        new("retention-months", $"Removes the records older than this many months; {DefaultRetentionMonths} when neither this nor --before is given."),
        new("tenant", "Purges this tenant's chain alone, for a tenant's shorter retention; every tenant when not given."),
        InsecureOption,
    ], PurgeAsync);

    private static async Task<CliResult> VerifyAsync(CliHost host, CliArguments arguments, CancellationToken ct)
    {
        AuditVerification result;
        var json = new JsonObject();
        if (arguments.Value("file") is { } file)
        {
            if (arguments.Has("tenant") || arguments.Has("connection") || arguments.Has("from") || arguments.Has("to"))
            {
                throw new CliUsageException("'--file' verifies an export by itself, and takes none of --tenant, --connection, --from and --to.");
            }

            await using var stream = File.OpenRead(file);
            result = await AuditExport.VerifyAsync(stream, ct);
            json["file"] = Path.GetFileName(file);
        }
        else
        {
            var tenant = Tenant(arguments);
            result = await host.Database.VerifyAsync(host.Connection(arguments, "the database whose chain is verified"), arguments.Has("allow-insecure-transport"), tenant,
                Range(arguments), host.Time, ct);
            json["tenant"] = tenant.Value;
        }

        json["intact"] = result.Intact;
        json["checked"] = result.Checked;
        json["firstBrokenSequence"] = result.FirstBrokenSequence;
        json["reason"] = result.Reason;
        return new CliResult(result.Intact ? PrismAgentsCli.Success : PrismAgentsCli.Failure, json, result.Intact
            ? [string.Create(CultureInfo.InvariantCulture, $"The chain is intact: {result.Checked} record(s) verified.")]
            : [string.Create(CultureInfo.InvariantCulture, $"The chain is broken at sequence {(result.FirstBrokenSequence is { } s ? s.ToString(CultureInfo.InvariantCulture) : "(none)")}, after {result.Checked} record(s): {result.Reason}")]);
    }

    private static async Task<CliResult> ExportAsync(CliHost host, CliArguments arguments, CancellationToken ct)
    {
        var tenant = Tenant(arguments);
        var output = arguments.Required("output", "the file to write the export to, or - for the standard output");
        var connection = host.Connection(arguments, "the database whose chain is exported");
        AuditExportSummary summary;
        if (output == "-")
        {
            using var buffer = new MemoryStream();
            summary = await host.Database.ExportAsync(connection, arguments.Has("allow-insecure-transport"), tenant, Range(arguments), buffer, host.Time, ct);
            await host.Output.WriteAsync(Encoding.UTF8.GetString(buffer.ToArray()).AsMemory(), ct);
            return new CliResult(PrismAgentsCli.Success, Summary(tenant, summary, null), []);
        }

        await using (var file = File.Create(output))
        {
            summary = await host.Database.ExportAsync(connection, arguments.Has("allow-insecure-transport"), tenant, Range(arguments), file, host.Time, ct);
        }

        return new CliResult(PrismAgentsCli.Success, Summary(tenant, summary, output),
            [string.Create(CultureInfo.InvariantCulture, $"Exported {summary.Records} record(s) of '{tenant}', from sequence {summary.AnchorSequence + 1} to {summary.LastSequence}, to {output}; digest {summary.Digest}.")]);
    }

    private static async Task<CliResult> PurgeAsync(CliHost host, CliArguments arguments, CancellationToken ct)
    {
        if (arguments.Has("before") && arguments.Has("retention-months"))
        {
            throw new CliUsageException("Give '--before' or '--retention-months', not both.");
        }

        DateTimeOffset before;
        if (arguments.Value("before") is { } date)
        {
            before = DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
                ? parsed
                : throw new CliUsageException($"'--before' takes a date, such as 2025-01-01, not '{date}'.");
        }
        else
        {
            before = host.Time.GetUtcNow().AddMonths(-(int)(arguments.Number("retention-months") ?? DefaultRetentionMonths));
        }

        TenantId? tenant = arguments.Has("tenant") ? Tenant(arguments) : null;
        var summary = await host.Database.PurgeAsync(host.Connection(arguments, "the owner's connection, which alone may delete an audit record"), before, tenant,
            arguments.Has("allow-insecure-transport"), ct);
        var tenants = new JsonArray([.. summary.Tenants.Select(t => new JsonObject
        {
            ["tenant"] = t.Tenant.Value,
            ["anchorSequence"] = t.AnchorSequence,
            ["anchorHash"] = t.AnchorHash,
            ["removed"] = t.Removed,
        })]);
        var text = new List<string>
        {
            string.Create(CultureInfo.InvariantCulture, $"Removed the audit records older than {summary.Cutoff:yyyy-MM-dd} from {summary.Tenants.Count} chain(s)."),
        };
        text.AddRange(summary.Tenants.Select(t => string.Create(CultureInfo.InvariantCulture, $"  {t.Tenant}: {t.Removed} record(s); the chain now starts after its anchor, sequence {t.AnchorSequence}.")));
        text.AddRange(summary.PartitionsDropped.Select(p => $"  dropped the empty partition {p}"));
        return new CliResult(PrismAgentsCli.Success, new JsonObject
        {
            ["cutoff"] = summary.Cutoff.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["tenants"] = tenants,
            ["partitionsDropped"] = new JsonArray([.. summary.PartitionsDropped.Select(p => JsonValue.Create(p))]),
        }, text);
    }

    private static JsonObject Summary(TenantId tenant, AuditExportSummary summary, string? output) => new()
    {
        ["tenant"] = tenant.Value,
        ["output"] = output,
        ["records"] = summary.Records,
        ["anchorSequence"] = summary.AnchorSequence,
        ["lastSequence"] = summary.LastSequence,
        ["digest"] = summary.Digest,
    };

    private static TenantId Tenant(CliArguments arguments)
    {
        var text = arguments.Required("tenant", "the tenant whose chain it is");
        if (string.Equals(text, TenantId.System.Value, StringComparison.Ordinal))
        {
            return TenantId.System;
        }

        return TenantId.TryParse(text, out var tenant) ? tenant : throw new CliUsageException($"'{text}' is not a tenant identifier.");
    }

    private static AuditRange Range(CliArguments arguments)
    {
        var from = arguments.Number("from") ?? 1;
        var to = arguments.Number("to");
        return to < from ? throw new CliUsageException("'--to' is before '--from'.") : new AuditRange { FromSequence = from, ToSequence = to };
    }
}
