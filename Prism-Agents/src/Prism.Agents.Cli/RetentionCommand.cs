using System.Globalization;
using System.Text.Json.Nodes;
using Prism.Agents.Lifecycle;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Cli;

/// <summary><c>prism-agents retention purge</c> (NFR-SEC-2; design 02, section 10; design 11, section 10): runs the retention service once over the
/// stores' own connection, for every tenant under the deployment's lock, or for one tenant: finished runs past their retention with their
/// journals, context items and files, expired sessions, and files whose writing never finished. Each tenant's own period, within the deployment's
/// bounds, replaces the period given here. Audit records keep their own retention: <c>prism-agents audit purge</c>. Tenant deletions are done by a
/// host process, which holds the run host and the erasers they need.</summary>
internal static class RetentionCommand
{
    public static CliCommand Command { get; } = new("retention purge", "Deletes content past its retention, once: finished runs, expired sessions and unfinished files.",
    [
        new("connection", "The application role's connection string."),
        new("management-connection", "A connection string of a login of prism_agents_management, which finds every tenant's work; needed unless --tenant is given."),
        new("tenant", "Purges this tenant alone, without the deployment's lock; every tenant when not given."),
        new("runs-days", "Keeps a finished run this many days after it ended; 90 when not given, or a tenant's own period."),
        new("unfinished-files-hours", "Keeps a file whose writing never finished this many hours; 24 when not given."),
        new("allow-insecure-transport", "Connects without TLS, for a database on the same host only.", TakesValue: false),
    ], RunAsync);

    private static async Task<CliResult> RunAsync(CliHost host, CliArguments arguments, CancellationToken ct)
    {
        var connection = host.Connection(arguments, "the database whose content is purged");
        TenantId? tenant = arguments.Value("tenant") is { } named
            ? TenantId.TryParse(named, out var parsed) ? parsed : throw new CliUsageException($"'--tenant' is not a tenant identifier: '{named}'.")
            : null;
        var retention = new RetentionOptions();
        if (arguments.Number("runs-days") is { } days)
        {
            retention.Runs = TimeSpan.FromDays(days);
        }

        if (arguments.Number("unfinished-files-hours") is { } hours)
        {
            retention.UnfinishedFiles = TimeSpan.FromHours(hours);
        }

        var result = await host.Database.PurgeRetentionAsync(connection, arguments.Value("management-connection"), arguments.Has("allow-insecure-transport"), retention, tenant,
            host.Time, ct);
        var json = new JsonObject
        {
            ["ran"] = result.Ran,
            ["tenant"] = tenant?.Value,
            ["tenants"] = result.Tenants,
            ["runs"] = result.Runs,
            ["sessions"] = result.Sessions,
            ["files"] = result.Files,
            ["failed"] = new JsonArray([.. result.Failed.Select(t => JsonValue.Create(t.Value))]),
        };
        if (!result.Ran)
        {
            return new CliResult(PrismAgentsCli.Failure, json, ["Another process is running retention; nothing was purged. Try again when it has finished."]);
        }

        var lines = new List<string>
        {
            string.Create(CultureInfo.InvariantCulture, $"Purged {result.Tenants} tenant(s): {result.Runs} run(s), {result.Sessions} session(s) and {result.Files} file(s) deleted."),
        };
        if (result.Failed.Count > 0)
        {
            lines.Add($"The purge failed for {result.Failed.Count} tenant(s), which the next purge tries again: {string.Join(", ", result.Failed.Select(t => t.Value))}.");
        }

        return new CliResult(result.Failed.Count == 0 ? PrismAgentsCli.Success : PrismAgentsCli.Failure, json, lines);
    }
}
